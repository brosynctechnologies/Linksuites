using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Billing;

/// <summary>
/// A pay-as-you-go plan payment: what it buys is frozen into the payment's Metadata when it is started (never recomputed), and applied
/// once by <see cref="BillingService"/>'s claim-once confirmation, inside its transaction and plan lock. Purpose stays "subscription", so
/// the provider callback, the return check, the re-check job, bank-transfer claims and admin confirmation all work unchanged.
/// </summary>
public static class PaygPayment
{
    public const string Kind = "payg";
    public const string Start = "start";
    public const string TopUp = "topup";
    public const string PeriodStartKey = "periodStart";
    public const string PeriodEndKey = "periodEnd";
    public const string OverageSubsKey = "overageSubs";
    public const string SubscriptionKey = "subscriptionId";
    /// <summary>Set on a period that ends with the school term (not a fixed length): a late confirmation keeps the term's end.</summary>
    public const string TermBoundKey = "termBound";
    /// <summary>Set on a top-up confirmed when the business had no pay-as-you-go period left to add the places to.</summary>
    public const string UnappliedKey = "unapplied";

    public static string PlacesKey(string unit) => $"places.{unit}";
    public static string UnitKey(string unit) => $"unit.{unit}";

    public static string? KindOf(Payment payment) => payment.Metadata.GetValueOrDefault(Kind) is Start or TopUp ? payment.Metadata[Kind] : null;

    /// <summary>The places a payment buys, per unit (for a top-up, the extra places).</summary>
    public static Dictionary<string, long> PlacesOf(Payment payment) => payment.Metadata
        .Where(m => m.Key.StartsWith("places.", StringComparison.Ordinal))
        .ToDictionary(m => m.Key["places.".Length..], m => long.Parse(m.Value, CultureInfo.InvariantCulture));

    public static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTime(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    /// <summary>
    /// Staff places are stored in the team-seat limit, which counts the owner too: the owner's own seat is free, so the limit is places + 1.
    /// </summary>
    public static long StaffSeatLimit(long staffPlaces) => staffPlaces + 1;
    public static long StaffPlaces(long seatLimit) => Math.Max(0, seatLimit - 1);

    /// <summary>Applies a confirmed pay-as-you-go payment (the caller holds the business's plan lock and saves).</summary>
    public static async Task ApplyAsync(IAppDbContext db, Payment payment, string kind, DateTimeOffset now, CancellationToken ct)
    {
        var places = PlacesOf(payment);
        if (kind == TopUp)
        {
            if (!Guid.TryParse(payment.Metadata.GetValueOrDefault(SubscriptionKey), out var subId)) return;
            var sub = await db.Subscriptions.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == subId && s.TenantId == payment.TenantId, ct);
            if (sub is null) return;
            if (sub.Status != SubscriptionStatus.Active || sub.CurrentPeriodEnd is not { } subEnd || subEnd <= now)
            {
                // Confirmed after the period it was bought for ended (or was replaced): the places go to the business's running
                // pay-as-you-go period, or else the next one paid ahead. With neither, the payment is marked for finance to refund.
                var product = await db.Plans.Where(p => p.Id == sub.PlanId).Select(p => p.Product).FirstAsync(ct);
                var target = await db.Subscriptions.IgnoreQueryFilters()
                    .Where(s => s.TenantId == payment.TenantId && s.Plan!.Product == product && s.Plan.Code == PaygUnits.PlanCode
                        && s.Status == SubscriptionStatus.Active && s.CurrentPeriodEnd > now)
                    .OrderBy(s => s.CurrentPeriodStart).FirstOrDefaultAsync(ct);
                if (target is null)
                {
                    payment.Metadata = new Dictionary<string, string>(payment.Metadata) { [UnappliedKey] = "true" };
                    return;
                }
                sub = target;
            }
            var limits = new Dictionary<string, long>(sub.Limits ?? []);
            foreach (var (unit, extra) in places) limits[unit] = limits.GetValueOrDefault(unit) + extra;
            sub.Limits = limits;
            return;
        }

        var planId = Guid.Parse(payment.Metadata["planId"]);
        var plan = await db.Plans.FirstAsync(p => p.Id == planId, ct);
        var quotedStart = ParseTime(payment.Metadata[PeriodStartKey]);
        var quotedEnd = ParseTime(payment.Metadata[PeriodEndKey]);
        var length = quotedEnd - quotedStart;

        // The period starts as quoted (now, or when the running period ends), never in the past; and never overlapping a period already
        // running (two purchases started before either was confirmed): then it follows it, for the same length.
        // A month (or a fallback period of months) confirmed late still runs its full length; a term still ends with the term.
        var termBound = payment.Metadata.GetValueOrDefault(TermBoundKey) == "true";
        var start = quotedStart < now ? now : quotedStart;
        var end = termBound && quotedEnd > start ? quotedEnd : start + length;
        var running = await db.Subscriptions.IgnoreQueryFilters()
            .Where(s => s.TenantId == payment.TenantId && s.Plan!.Product == plan.Product && s.Plan.Code == PaygUnits.PlanCode && s.Status == SubscriptionStatus.Active
                && s.Provider != CurrentSubscription.CompProvider && s.CurrentPeriodEnd > start)
            .OrderByDescending(s => s.CurrentPeriodEnd).Select(s => s.CurrentPeriodEnd).FirstOrDefaultAsync(ct);
        if (running is { } busyUntil && busyUntil > start)
        {
            start = busyUntil;
            end = start + length;
        }

        // A period starting now replaces the business's other paid plans of the product (as switching plan does); one paid ahead waits.
        if (start <= now)
        {
            var others = await db.Subscriptions.IgnoreQueryFilters()
                .Where(s => s.TenantId == payment.TenantId && s.Plan!.Product == plan.Product && s.Status == SubscriptionStatus.Active && s.Provider != CurrentSubscription.CompProvider)
                .ToListAsync(ct);
            foreach (var s in others) { s.Status = SubscriptionStatus.Cancelled; s.CancelAt = now; }
        }

        var subscription = new Subscription
        {
            TenantId = payment.TenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = start, CurrentPeriodEnd = end,
            Provider = payment.Provider, ProviderRef = payment.ProviderRef,
        };
        subscription.Snapshot(plan, payment.AmountMinor, payment.Currency);
        foreach (var (unit, count) in places) subscription.Limits![unit] = unit == PaygUnits.Staff ? StaffSeatLimit(count) : count;
        subscription.UnitPrices = payment.Metadata.Where(m => m.Key.StartsWith("unit.", StringComparison.Ordinal))
            .ToDictionary(m => m.Key["unit.".Length..], m => long.Parse(m.Value, CultureInfo.InvariantCulture));
        db.Subscriptions.Add(subscription);

        // The patient overage of ended months is in this price: they are settled now, with the payment.
        var settled = (payment.Metadata.GetValueOrDefault(OverageSubsKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Guid.Parse).ToList();
        if (settled.Count > 0)
            foreach (var s in await db.Subscriptions.IgnoreQueryFilters().Where(s => settled.Contains(s.Id) && s.TenantId == payment.TenantId && s.OverageSettledAt == null).ToListAsync(ct))
                s.OverageSettledAt = now;
    }
}
