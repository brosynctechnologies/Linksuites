using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

/// <summary>
/// A plan refund from the admin console. <see cref="AmountMinor"/> null refunds the whole payment. <see cref="Plan"/>: <c>end</c> ends the
/// plan now; <c>prorate</c> keeps it until its end, shortened by the refunded share of the period this payment bought. <see cref="Note"/> is
/// required for a bank-transfer payment (the money goes back by hand: how and when).
/// </summary>
public sealed record PlanRefundRequest(long? AmountMinor, string? Reason, string? Plan, string? Note);

/// <summary><see cref="PlanOutcome"/>: <c>ended</c>, <c>shortened</c> or <c>unchanged</c> (the plan this payment bought had already ended or changed).</summary>
public sealed record PlanRefundDto(Guid PaymentId, string Status, long AmountMinor, long RefundedMinor, string Currency, bool RefundPending,
    string PlanOutcome, DateTimeOffset? PlanEndsAt);

/// <summary>
/// Finance refunds a plan payment, in full or in part, once. Paystack and OPay payments go back through the provider that took them
/// (<see cref="SalesGateways.RefundAsync"/>); a bank-transfer payment is recorded as refunded by hand, with a note, and no provider is
/// called. The payment is claimed first with a conditional update (Succeeded to Refunded), so two clicks refund once. Only a definite
/// refusal from the provider puts it back; no clear answer keeps it refunded and pending until the sales re-check confirms it. The plan
/// then ends now or is shortened pro-rata, under the business's plan lock; the owner is emailed and the refund is audited.
/// </summary>
public sealed class PlatformRefundsService(IAppDbContext db, SalesGateways gateways, PlatformAudit audit, NotificationQueue notifications, AppUrls urls,
    TimeProvider clock)
{
    public const string End = "end";
    public const string Prorate = "prorate";

    public async Task<PlanRefundDto> RefundAsync(Guid paymentId, PlanRefundRequest r, CancellationToken ct)
    {
        var reason = Reasons.Require(r.Reason);
        var mode = r.Plan?.Trim().ToLowerInvariant();
        if (mode is not (End or Prorate)) throw BadRequestException.Field("plan", "Choose whether the plan ends now or is shortened to match the refund.");
        var row = await db.Payments.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId && p.Purpose == "subscription", ct)
            ?? throw new NotFoundException("Payment");
        if (row.Status == PaymentStatus.Refunded) throw new ConflictException("This payment has already been refunded.");
        if (row.Status != PaymentStatus.Succeeded) throw new ConflictException("Only paid plan payments can be refunded.");
        var amount = r.AmountMinor ?? row.AmountMinor;
        if (amount <= 0 || amount > row.AmountMinor)
            throw BadRequestException.Field("amountMinor", $"Refund between {Money.Format(1, row.Currency)} and {Money.Format(row.AmountMinor, row.Currency)}.");
        var manual = row.Provider == BillingService.Transfer;
        string? note = null;
        if (manual)
        {
            note = r.Note?.Trim() ?? "";
            if (note.Length is < 10 or > 300)
                throw BadRequestException.Field("note", "This plan was paid by bank transfer, so send the money back by hand. Write a note of 10 to 300 characters: how and when it went back.");
        }

        var now = clock.GetUtcNow();
        var attempts = row.RefundAttempts;
        var attempt = attempts + 1;
        var claimed = await db.Payments.IgnoreQueryFilters()
            .Where(p => p.Id == paymentId && p.Status == PaymentStatus.Succeeded && p.RefundAttempts == attempts)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PaymentStatus.Refunded).SetProperty(p => p.RefundedMinor, amount)
                .SetProperty(p => p.RefundedAt, (DateTimeOffset?)now).SetProperty(p => p.RefundAttempts, attempt)
                .SetProperty(p => p.RefundReason, reason).SetProperty(p => p.RefundNote, note)
                .SetProperty(p => p.RefundedByUserId, audit.ActorId).SetProperty(p => p.UpdatedAt, now), ct);
        if (claimed == 0) throw new ConflictException("This payment has already been refunded.");

        var sent = true;
        if (!manual)
        {
            try
            {
                sent = await gateways.RefundAsync(row.Provider, row.ProviderRef, amount, attempt, ct);
            }
            catch (RefundRefusedException)
            {
                // Definitely not refunded: the payment is Succeeded again. The attempt stays counted, so a retry is a new refund.
                await db.Payments.IgnoreQueryFilters().Where(p => p.Id == paymentId).ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Status, PaymentStatus.Succeeded).SetProperty(p => p.RefundedMinor, 0L)
                    .SetProperty(p => p.RefundedAt, (DateTimeOffset?)null).SetProperty(p => p.RefundReason, (string?)null)
                    .SetProperty(p => p.RefundedByUserId, (Guid?)null), CancellationToken.None);
                throw;
            }
        }
        // From here the refund stands (sent, or maybe sent): nothing below may be skipped because the caller went away.
        ct = CancellationToken.None;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(BillingService.PlanLockKey(row.TenantId), ct);
        var payment = await db.Payments.IgnoreQueryFilters().FirstAsync(p => p.Id == paymentId, ct);
        if (!sent) payment.RefundPendingSince = now;
        var (outcome, endsAt, before) = await AdjustPlanAsync(payment, amount, mode, now, ct);
        audit.Log("plan.refund", nameof(Payment), payment.Id.ToString(), payment.TenantId,
            before: new { status = nameof(PaymentStatus.Succeeded), periodEnd = before },
            after: new
            {
                status = nameof(PaymentStatus.Refunded), refundedMinor = amount, amountMinor = payment.AmountMinor, payment.Currency, payment.Provider,
                reference = payment.ProviderRef, reason, note, plan = mode, outcome, periodEnd = endsAt, pending = !sent,
            });
        await EmailOwnerAsync(payment, amount, reason, outcome, endsAt, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new PlanRefundDto(payment.Id, payment.Status.ToString(), payment.AmountMinor, amount, payment.Currency, !sent, outcome, endsAt);
    }

    /// <summary>
    /// Ends or shortens the paid subscription this payment bought (the business's active, non-comp subscription of the payment's plan).
    /// Shortening takes the refunded share of one billing interval off the end; a period that would end in the past ends now.
    /// </summary>
    private async Task<(string Outcome, DateTimeOffset? EndsAt, DateTimeOffset? Before)> AdjustPlanAsync(Payment payment, long amount, string mode,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!Guid.TryParse(payment.Metadata.GetValueOrDefault("planId"), out var planId)) return ("unchanged", null, null);
        var sub = await db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan)
            .Where(s => s.TenantId == payment.TenantId && s.PlanId == planId && s.Status == SubscriptionStatus.Active
                        && s.Provider != CurrentSubscription.CompProvider && (s.CurrentPeriodEnd == null || s.CurrentPeriodEnd > now))
            .OrderByDescending(s => s.CurrentPeriodEnd).FirstOrDefaultAsync(ct);
        if (sub is null) return ("unchanged", null, null);
        var before = sub.CurrentPeriodEnd;
        DateTimeOffset? newEnd = null;
        if (mode == Prorate)
        {
            if (sub.CurrentPeriodEnd is not { } end) return ("unchanged", null, null);

            var paidAt = payment.PaidAt ?? payment.CreatedAt;
            var bought = BillingService.AddInterval(paidAt, sub.Plan!.Interval) - paidAt;
            var cut = TimeSpan.FromTicks((long)((decimal)bought.Ticks * amount / payment.AmountMinor));
            newEnd = end - cut;
        }
        if (newEnd is null || newEnd <= now)
        {
            sub.Status = SubscriptionStatus.Cancelled;
            sub.CancelAt = now;
            sub.CurrentPeriodEnd = now;
            return ("ended", null, before);
        }
        sub.CurrentPeriodEnd = newEnd;
        sub.EndingNoticeFor = null; // the "ends soon" emails follow the new date
        sub.EndingNoticeDays = null;
        // The snapshot records what this period was paid: less the refund when this payment paid it.
        if (sub.ProviderRef == payment.ProviderRef && sub.PriceMinor is { } price) sub.PriceMinor = Math.Max(0, price - amount);
        return ("shortened", newEnd, before);
    }

    /// <summary>Queues the refund email to the business's (active) owner, branded as the business's product.</summary>
    private async Task EmailOwnerAsync(Payment payment, long amount, string reason, string outcome, DateTimeOffset? endsAt, CancellationToken ct)
    {
        var business = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == payment.TenantId).Select(t => new { t.Name, t.Product }).FirstAsync(ct);
        var to = await (from m in db.Memberships.IgnoreQueryFilters() join u in db.Users on m.UserId equals u.Id
                        where m.TenantId == payment.TenantId && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active
                        orderby m.CreatedAt
                        select new { u.Id, u.FullName, u.Email }).FirstOrDefaultAsync(ct);
        if (to?.Email is null) return;
        var payload = new Dictionary<string, string>
        {
            ["name"] = to.FullName, ["business"] = business.Name, ["plan"] = payment.Metadata.GetValueOrDefault("planName") ?? "",
            ["amount"] = Money.Format(amount, payment.Currency), ["paid"] = Money.Format(payment.AmountMinor, payment.Currency),
            ["reference"] = payment.ProviderRef, ["reason"] = reason, ["ended"] = outcome == "ended" ? "true" : "false",
            ["manual"] = payment.Provider == BillingService.Transfer ? "true" : "false",
            ["link"] = $"{urls.Web(business.Product)}{BillingService.BillingPath(business.Product)}",
        };
        if (endsAt is { } until) payload["until"] = until.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        notifications.Email(to.Email, "plan.refunded", payload, payment.TenantId, to.Id);
    }
}
