using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

public sealed record PaygRateDto(Guid TenantId, string BusinessName, Dictionary<string, long> UnitPrices, long MinimumMinor, string? Note,
    string? SetByName, DateTimeOffset At);

public sealed record PaygBusinessDto(Guid TenantId, string Name, DateTimeOffset PeriodEnd, Dictionary<string, long> Paid, Headcount Used, int PatientsOver,
    long OverageOwedMinor, DateTimeOffset? LastPaidAt, bool Complimentary);

public sealed record PaygSettingsDto(string Product, bool Enabled, IReadOnlyList<string> Units, Dictionary<string, long> UnitPrices, long MinimumMinor,
    Guid PlanId, IReadOnlyList<PaygRateDto> Rates, IReadOnlyList<PaygBusinessDto> Businesses);

public sealed record SavePaygSettingsRequest(bool Enabled, Dictionary<string, long>? UnitPrices, long MinimumMinor);
public sealed record SavePaygRateRequest(Dictionary<string, long>? UnitPrices, long MinimumMinor, string? Note);

/// <summary>
/// Pay as you go in the admin console (finance and super admins): switching it on or off for SchoolLink or CareLink, its prices and minimum,
/// special rates for named businesses, and the businesses on it. Price changes apply from each business's next payment (running periods keep
/// their snapshot); turning it off hides the plan and never ends a running period. Every change is audited.
/// </summary>
public sealed class PlatformPaygService(IAppDbContext db, ICurrentUser user, PlatformAudit audit, PaygService payg, HeadcountService headcount,
    FeatureControlCache features, TimeProvider clock)
{
    private async Task<Plan> PlanAsync(string product, CancellationToken ct)
    {
        if (!PaygService.Supports(product)) throw new NotFoundException("Pay-as-you-go plan");
        return await db.Plans.FirstOrDefaultAsync(p => p.Product == product && p.Code == PaygUnits.PlanCode, ct)
            ?? throw new NotFoundException("Pay-as-you-go plan");
    }

    public async Task<PaygSettingsDto> GetAsync(string product, CancellationToken ct)
    {
        var plan = await PlanAsync(product, ct);
        var now = clock.GetUtcNow();
        var rates = await (from r in db.PaygRates.IgnoreQueryFilters().AsNoTracking()
                           join t in db.Tenants on r.TenantId equals t.Id
                           where r.Product == product
                           orderby t.Name
                           select new { r, t.Name, By = db.Users.Where(u => u.Id == r.SetByUserId).Select(u => u.FullName).FirstOrDefault() })
            .ToListAsync(ct);

        var running = await db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Include(s => s.Plan)
            .Where(s => s.PlanId == plan.Id && s.Status == SubscriptionStatus.Active && s.CurrentPeriodStart <= now && s.CurrentPeriodEnd > now)
            .OrderBy(s => s.CurrentPeriodEnd).ToListAsync(ct);
        var names = await db.Tenants.Where(t => running.Select(s => s.TenantId).Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var businesses = new List<PaygBusinessDto>();
        foreach (var s in running.GroupBy(s => s.TenantId).Select(g => g.First()))
        {
            var limits = s.Limits ?? [];
            var paid = PaygUnits.For(product).ToDictionary(u => u, u => u == PaygUnits.Staff ? PaygPayment.StaffPlaces(limits.GetValueOrDefault(u)) : limits.GetValueOrDefault(u));
            var used = await headcount.CountAsync(s.TenantId, product, s.CurrentPeriodStart, now, ct);
            var over = paid.TryGetValue(PaygUnits.Patients, out var allowance) ? (int)Math.Max(0, used.PatientsSeen - allowance) : 0;
            var owed = product == Products.Care ? (await payg.OverageAsync(s.TenantId, now, ct)).Minor : 0;
            // Metadata is json held as text: the few plan payments of the business are read and checked here.
            var lastPaid = (await db.Payments.IgnoreQueryFilters().AsNoTracking()
                    .Where(p => p.TenantId == s.TenantId && p.Status == PaymentStatus.Succeeded && p.Purpose == "subscription")
                    .Select(p => new { p.PaidAt, p.Metadata }).ToListAsync(ct))
                .Where(p => p.Metadata.ContainsKey(PaygPayment.Kind)).Max(p => p.PaidAt);
            businesses.Add(new PaygBusinessDto(s.TenantId, names.GetValueOrDefault(s.TenantId) ?? "", s.CurrentPeriodEnd!.Value, paid, used, over, owed, lastPaid,
                s.Provider == CurrentSubscription.CompProvider));
        }

        return new PaygSettingsDto(product, !plan.IsHidden, PaygUnits.For(product), new Dictionary<string, long>(plan.UnitPrices), plan.MinimumMinor, plan.Id,
            rates.Select(x => new PaygRateDto(x.r.TenantId, x.Name, x.r.UnitPrices, x.r.MinimumMinor, x.r.Note, x.By, x.r.UpdatedAt ?? x.r.CreatedAt)).ToList(),
            businesses);
    }

    /// <summary>Every unit the product charges for, each priced above zero, and nothing else; a minimum of zero or more.</summary>
    private static Dictionary<string, long> ValidPrices(string product, Dictionary<string, long>? prices, bool allUnits)
    {
        var units = PaygUnits.For(product);
        prices ??= [];
        foreach (var key in prices.Keys)
            if (!units.Contains(key)) throw BadRequestException.Field($"unitPrices.{key}", "This product doesn't charge for that.");
        foreach (var (key, value) in prices)
            if (value <= 0) throw BadRequestException.Field($"unitPrices.{key}", "Enter a price above zero.");
        if (allUnits && units.Any(u => !prices.ContainsKey(u))) throw BadRequestException.Field("unitPrices", "Enter a price for every kind of place.");
        if (prices.Count == 0) throw BadRequestException.Field("unitPrices", "Enter at least one price.");
        return new Dictionary<string, long>(prices);
    }

    public async Task<PaygSettingsDto> SaveAsync(string product, SavePaygSettingsRequest r, CancellationToken ct)
    {
        var plan = await PlanAsync(product, ct);
        var prices = ValidPrices(product, r.UnitPrices, allUnits: true);
        if (r.MinimumMinor < 0) throw BadRequestException.Field("minimumMinor", "The minimum can't be negative.");
        var before = new { enabled = !plan.IsHidden, unitPrices = plan.UnitPrices, minimumMinor = plan.MinimumMinor };
        plan.IsHidden = !r.Enabled;
        plan.UnitPrices = prices;
        plan.MinimumMinor = r.MinimumMinor;
        audit.Log("payg.settings", nameof(Plan), product, before: before, after: new { enabled = r.Enabled, unitPrices = prices, minimumMinor = r.MinimumMinor });
        await db.SaveChangesAsync(ct);
        features.Invalidate();
        return await GetAsync(product, ct);
    }

    public async Task<PaygSettingsDto> SaveRateAsync(string product, Guid tenantId, SavePaygRateRequest r, CancellationToken ct)
    {
        await PlanAsync(product, ct);
        var business = await db.Tenants.Where(t => t.Id == tenantId).Select(t => new { t.Product }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Business");
        if (business.Product != product) throw new BadRequestException("That business isn't on this product.");
        var prices = ValidPrices(product, r.UnitPrices, allUnits: false);
        if (r.MinimumMinor < 0) throw BadRequestException.Field("minimumMinor", "The minimum can't be negative.");
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        if (note is { Length: > 300 }) throw BadRequestException.Field("note", "The note can have at most 300 characters.");
        var actor = user.UserId ?? throw new ForbiddenException();

        var rate = await db.PaygRates.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Product == product, ct);
        var before = rate is null ? null : new { unitPrices = rate.UnitPrices, minimumMinor = rate.MinimumMinor, note = rate.Note };
        if (rate is null)
        {
            rate = new PaygRate { TenantId = tenantId, Product = product, SetByUserId = actor };
            db.PaygRates.Add(rate);
        }
        rate.UnitPrices = prices;
        rate.MinimumMinor = r.MinimumMinor;
        rate.Note = note;
        rate.SetByUserId = actor;
        audit.Log("payg.rate_set", nameof(PaygRate), tenantId.ToString(), tenantId, before, new { product, unitPrices = prices, minimumMinor = r.MinimumMinor, note });
        await db.SaveChangesAsync(ct);
        return await GetAsync(product, ct);
    }

    public async Task RemoveRateAsync(string product, Guid tenantId, CancellationToken ct)
    {
        var rate = await db.PaygRates.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Product == product, ct)
            ?? throw new NotFoundException("Special rate");
        db.PaygRates.Remove(rate);
        audit.Log("payg.rate_removed", nameof(PaygRate), tenantId.ToString(), tenantId, new { product, unitPrices = rate.UnitPrices, minimumMinor = rate.MinimumMinor, note = rate.Note });
        await db.SaveChangesAsync(ct);
    }
}
