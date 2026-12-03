using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Billing;

/// <summary>
/// Paid plans don't renew by themselves, so the owner is emailed <see cref="FirstNoticeDays"/> days and <see cref="LastNoticeDays"/>
/// day before the business's paid time runs out. "Runs out" is the end of the last active paid period of that product (paid means a
/// price above zero in the period's snapshot, not the plan's price today, and not a comp): a plan that another paid one takes over from
/// gets no email. A comp running on past that end doesn't hide the reminder; the email names it as the plan the business falls back to. Each reminder is sent once per end date (<see cref="Subscription.EndingNoticeFor"/>), so extending
/// the plan arms them again. One business failing never stops the others.
/// </summary>
public sealed class PlanReminderJobs(IAppDbContext db, NotificationQueue notifications, AppUrls urls, ILogger<PlanReminderJobs> logger)
{
    public const int FirstNoticeDays = 7, LastNoticeDays = 1;
    private static readonly TimeZoneInfo Lagos = TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos");

    private sealed record Ending(Guid TenantId, string Product, Guid SubscriptionId, string PlanName, DateTimeOffset End, string? Fallback);

    /// <summary>Returns how many reminders were queued.</summary>
    public async Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken ct)
    {
        var horizon = now.AddDays(FirstNoticeDays);
        // Every active, running subscription of every business, with its plan's product; grouped per business below.
        var running = await db.Subscriptions.IgnoreQueryFilters()
            .Where(s => s.Status == SubscriptionStatus.Active && (s.CurrentPeriodEnd == null || s.CurrentPeriodEnd > now)
                && !db.Tenants.Any(t => t.Id == s.TenantId && t.IsDemo)) // a demo business is never billed or reminded
            .Select(s => new
            {
                s.Id, s.TenantId, s.CurrentPeriodEnd, PlanName = s.Plan!.Name, s.Plan.Product, s.Plan.SortOrder,
                // What this period cost, frozen when it was bought (the plan's price may have changed since); older rows fall back on the plan.
                Price = s.PriceMinor ?? s.Plan.PriceMinor,
                Comp = s.Provider == CurrentSubscription.CompProvider,
            })
            .ToListAsync(ct);

        var sent = 0;
        foreach (var business in running.GroupBy(s => (s.TenantId, s.Product)))
        {
            // Only paid time is reminded about: comps (whatever list value their snapshot carries) and free periods aren't.
            var paid = business.Where(s => !s.Comp && s.Price > 0).ToList();
            // Paid time runs out at the latest paid end; an open-ended paid plan never runs out.
            if (paid.Count == 0 || paid.Any(s => s.CurrentPeriodEnd is null)) continue;
            var last = paid.OrderByDescending(s => s.CurrentPeriodEnd).First();
            var end = last.CurrentPeriodEnd!.Value;
            if (end > horizon) continue;
            // A comp (or free period) that runs on past the paid end is what the business falls back to, and the email says so.
            var fallback = business.Where(s => !paid.Contains(s) && (s.CurrentPeriodEnd is null || s.CurrentPeriodEnd > end))
                .OrderByDescending(s => s.SortOrder).ThenByDescending(s => s.Price).Select(s => s.PlanName).FirstOrDefault();
            try
            {
                if (await RemindAsync(new Ending(last.TenantId, last.Product, last.Id, last.PlanName, end, fallback), now, ct)) sent++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Plan ending reminder for business {TenantId} failed", last.TenantId);
                db.ChangeTracker.Clear();
            }
        }
        return sent;
    }

    private async Task<bool> RemindAsync(Ending e, DateTimeOffset now, CancellationToken ct)
    {
        var stage = e.End - now <= TimeSpan.FromDays(LastNoticeDays) ? LastNoticeDays : FirstNoticeDays;
        var sub = await db.Subscriptions.IgnoreQueryFilters().FirstAsync(s => s.Id == e.SubscriptionId, ct);
        if (sub.EndingNoticeFor == e.End && sub.EndingNoticeDays <= stage) return false; // this reminder (or a later one) already went

        var owner = await (from m in db.Memberships.IgnoreQueryFilters()
                           join u in db.Users on m.UserId equals u.Id
                           where m.TenantId == e.TenantId && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active && u.Email != null
                           select new { u.Id, u.Email, u.FullName }).FirstOrDefaultAsync(ct);
        var sent = false;
        if (owner is null)
        {
            logger.LogWarning("Plan ending for business {TenantId}, but it has no active owner to email", e.TenantId);
        }
        else
        {
            var tenantName = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == e.TenantId).Select(t => t.Name).FirstAsync(ct);
            // The email says how many days are really left: a plan bought with 3 days to go doesn't say "7 days".
            var daysLeft = Math.Max(1, (int)Math.Ceiling((e.End - now).TotalDays));
            notifications.Email(owner.Email!, "plan.ending", new Dictionary<string, string>
            {
                ["name"] = owner.FullName,
                ["business"] = tenantName,
                ["plan"] = e.PlanName,
                ["days"] = daysLeft.ToString(),
                ["date"] = TimeZoneInfo.ConvertTime(e.End, Lagos).ToString("d MMMM yyyy"),
                ["productName"] = Products.Brand(e.Product),
                ["link"] = $"{urls.Web(e.Product)}{BillingService.BillingPath(e.Product)}",
                ["fallback"] = e.Fallback ?? "",
            }, e.TenantId, owner.Id);
            sent = true;
        }
        sub.EndingNoticeFor = e.End;
        sub.EndingNoticeDays = stage;
        await db.SaveChangesAsync(ct);
        return sent;
    }
}
