using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Billing;

/// <summary>Places a business asks to pay for (null: the current count). Never fewer than it has now.</summary>
public sealed record PaygPlaces(int? Students, int? Staff, int? Patients);

public sealed record PaygLine(string Unit, int Places, long UnitPriceMinor, long AmountMinor);

/// <summary>
/// What a pay-as-you-go period costs and how long it runs. <see cref="FallbackPeriod"/>: SchoolLink had no usable current term, so the
/// period is 4 months. <see cref="OverageFromSubscriptionIds"/>: ended CareLink months whose patients over the allowance are in this price.
/// </summary>
public sealed record PaygQuote(string Product, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, bool FallbackPeriod, IReadOnlyList<PaygLine> Lines,
    long OverageMinor, int OveragePatients, long MinimumMinor, long TotalMinor, Dictionary<string, long> UnitPrices, IReadOnlyList<Guid> OverageFromSubscriptionIds);

/// <summary>
/// Pay as you go for SchoolLink (students and staff, per term) and CareLink (staff and a patient allowance, per month): prices, periods
/// and patient overage. Every amount is computed here, on the server.
/// </summary>
public sealed class PaygService(IAppDbContext db, HeadcountService headcount)
{
    public static readonly TimeSpan LagosOffset = TimeSpan.FromHours(1);
    /// <summary>A term ending sooner than this is too short to pay for: the period is <see cref="FallbackMonths"/> instead.</summary>
    public const int ShortTermDays = 14;
    public const int FallbackMonths = 4;

    public static bool Supports(string product) => product is Products.School or Products.Care;

    public Task<Plan?> PlanAsync(string product, CancellationToken ct) =>
        db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Product == product && p.Code == PaygUnits.PlanCode, ct);

    /// <summary>The business's prices: its special rate when admin set one, otherwise the product's.</summary>
    public async Task<(Dictionary<string, long> UnitPrices, long MinimumMinor)> RatesForAsync(Guid tenantId, string product, CancellationToken ct)
    {
        var special = await db.PaygRates.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Product == product, ct);
        var plan = await PlanAsync(product, ct) ?? throw new NotFoundException("Pay-as-you-go plan");
        if (special is null) return (new Dictionary<string, long>(plan.UnitPrices), plan.MinimumMinor);
        // A special rate names the units it changes; any it leaves out keep the product's price.
        var prices = new Dictionary<string, long>(plan.UnitPrices);
        foreach (var (unit, price) in special.UnitPrices) if (prices.ContainsKey(unit)) prices[unit] = price;
        return (prices, special.MinimumMinor);
    }

    /// <summary>
    /// When a period starting at <paramref name="start"/> ends. SchoolLink: the current term's last day, 23:59:59 Lagos time, unless there
    /// is no current term or it ends within <see cref="ShortTermDays"/> days (then <see cref="FallbackMonths"/> months). CareLink: a month.
    /// </summary>
    public async Task<(DateTimeOffset End, bool Fallback)> PeriodEndAsync(Guid tenantId, string product, DateTimeOffset start, CancellationToken ct)
    {
        if (product != Products.School) return (start.AddMonths(1), false);
        var termEnd = await db.Terms.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.IsCurrent).Select(t => (DateOnly?)t.EndDate).FirstOrDefaultAsync(ct);
        if (termEnd is { } day)
        {
            var end = new DateTimeOffset(day.ToDateTime(new TimeOnly(23, 59, 59)), LagosOffset).ToUniversalTime();
            if (end >= start.AddDays(ShortTermDays)) return (end, false);
        }
        return (start.AddMonths(FallbackMonths), true);
    }

    /// <summary>The running pay-as-you-go subscription of the business (period not yet ended), if any.</summary>
    public Task<Subscription?> RunningAsync(Guid tenantId, string product, DateTimeOffset now, CancellationToken ct) =>
        db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Include(s => s.Plan)
            .Where(s => s.TenantId == tenantId && s.Plan!.Product == product && s.Plan.Code == PaygUnits.PlanCode && s.Status == SubscriptionStatus.Active
                && s.CurrentPeriodStart <= now && s.CurrentPeriodEnd > now)
            .OrderByDescending(s => s.CurrentPeriodEnd).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The price of the next period: places (never fewer than the current count) x the business's prices, plus CareLink patient overage
    /// owed from ended months, at least the minimum. A period bought while one runs starts when the running one ends.
    /// </summary>
    public async Task<PaygQuote> QuoteAsync(Guid tenantId, string product, PaygPlaces? wanted, DateTimeOffset now, CancellationToken ct)
    {
        if (!Supports(product)) throw new BadRequestException("Pay as you go is for SchoolLink and CareLink.");
        var (prices, minimum) = await RatesForAsync(tenantId, product, ct);
        var running = await RunningAsync(tenantId, product, now, ct);
        var start = running?.CurrentPeriodEnd ?? now;
        var (end, fallback) = await PeriodEndAsync(tenantId, product, start, ct);
        var counts = await headcount.CountAsync(tenantId, product, now.AddMonths(-1), now, ct);

        var lines = new List<PaygLine>();
        foreach (var unit in PaygUnits.For(product))
        {
            int places;
            if (unit == PaygUnits.Patients)
                places = wanted?.Patients is { } chosen && chosen > 0 ? chosen : Math.Max(1, await PatientsLastMonthAsync(tenantId, now, ct));
            else
            {
                var have = unit == PaygUnits.Students ? counts.Students : counts.Staff;
                var asked = unit == PaygUnits.Students ? wanted?.Students : wanted?.Staff;
                places = Math.Max(have, asked ?? 0);
            }
            var price = prices.GetValueOrDefault(unit);
            lines.Add(new PaygLine(unit, places, price, places * price));
        }

        var (overagePatients, overageMinor, overageFrom) = product == Products.Care ? await OverageAsync(tenantId, now, ct) : (0, 0L, []);
        var total = Math.Max(lines.Sum(l => l.AmountMinor) + overageMinor, minimum);
        return new PaygQuote(product, start, end, fallback, lines, overageMinor, overagePatients, minimum, total, prices, overageFrom);
    }

    /// <summary>Distinct patients seen in the previous calendar month (Lagos time).</summary>
    private async Task<int> PatientsLastMonthAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var local = now.ToOffset(LagosOffset);
        var thisMonth = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, LagosOffset).ToUniversalTime();
        return (await headcount.CountAsync(tenantId, Products.Care, thisMonth.AddMonths(-1), thisMonth, ct)).PatientsSeen;
    }

    /// <summary>
    /// CareLink patients seen over the allowance in ended pay-as-you-go months not yet settled by a payment, at each month's own patient price.
    /// </summary>
    public async Task<(int Patients, long Minor, IReadOnlyList<Guid> From)> OverageAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var ended = await db.Subscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Plan!.Product == Products.Care && s.Plan.Code == PaygUnits.PlanCode
                && s.Provider != CurrentSubscription.CompProvider && s.OverageSettledAt == null && s.CurrentPeriodEnd != null && s.CurrentPeriodEnd <= now)
            .OrderBy(s => s.CurrentPeriodStart).ToListAsync(ct);
        int patients = 0;
        long minor = 0;
        var from = new List<Guid>();
        foreach (var s in ended)
        {
            // Every ended month is listed (settled by the next payment), even with nothing over, so it is checked once.
            var over = await PatientsOverAsync(s, ct);
            patients += over;
            minor += over * (s.UnitPrices?.GetValueOrDefault(PaygUnits.Patients) ?? 0);
            from.Add(s.Id);
        }
        return (patients, minor, from);
    }

    /// <summary>Patients seen in the subscription's period beyond its allowance (0 for a SchoolLink period).</summary>
    public async Task<int> PatientsOverAsync(Subscription s, CancellationToken ct)
    {
        if (s.Limits is null || !s.Limits.TryGetValue(PaygUnits.Patients, out var allowance) || s.CurrentPeriodEnd is not { } end) return 0;
        var seen = (await headcount.CountAsync(s.TenantId, Products.Care, s.CurrentPeriodStart, end, ct)).PatientsSeen;
        return (int)Math.Max(0, seen - allowance);
    }
}
