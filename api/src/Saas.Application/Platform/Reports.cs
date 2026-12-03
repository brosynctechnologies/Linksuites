using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

// Wave 4, admin console 4e.4: the report builder. Measures come from a fixed set, each a fixed, parameterised query: nothing the admin
// types reaches SQL except dates (as parameters), and products only filter the grouped rows.

public sealed record ReportMeasureDto(string Key, string Label, bool Money);

public static class ReportMeasures
{
    public const string Signups = "signups";
    public const string ActiveBusinesses = "active_businesses";
    public const string PaymentsCount = "payments_count";
    public const string PaymentsAmount = "payments_amount";
    public const string PlanRevenue = "plan_revenue";
    public const string Refunds = "refunds";
    public const string SmsCreditSold = "sms_credit_sold";

    /// <summary>Amounts are NGN (the platform's reporting currency) in kobo. Payments are dated by when they were made (as the Payments page).</summary>
    public static readonly IReadOnlyList<ReportMeasureDto> All =
    [
        new(Signups, "Sign-ups (new businesses)", false),
        new(ActiveBusinesses, "Active businesses (at the end of each period)", false),
        new(PaymentsCount, "Payments received (count)", false),
        new(PaymentsAmount, "Payments collected (less refunds)", true),
        new(PlanRevenue, "Plan revenue (collected)", true),
        new(Refunds, "Refunds", true),
        new(SmsCreditSold, "SMS credit sold", true),
    ];

    public static bool IsMoney(string key) => All.Any(m => m.Key == key && m.Money);
}

public static class ReportPeriods
{
    public const string Day = "day", Week = "week", Month = "month";

    /// <summary>The longest range each period may cover, so a report stays a few hundred rows.</summary>
    public static int MaxDays(string period) => period switch { Day => 92, Week => 371, _ => 1096 };

    /// <summary>A day's period: itself, the Monday of its week, or the first of its month.</summary>
    public static DateOnly Start(DateOnly d, string period) => period switch
    {
        Week => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)),
        Month => new DateOnly(d.Year, d.Month, 1),
        _ => d,
    };

    public static DateOnly Next(DateOnly start, string period) => period switch { Week => start.AddDays(7), Month => start.AddMonths(1), _ => start.AddDays(1) };

    public static string Label(DateOnly start, string period) =>
        start.ToString(period == Month ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <param name="From">First day, inclusive (UTC days).</param>
/// <param name="To">Last day, inclusive.</param>
/// <param name="ByProduct">One row per product in each period, instead of one row for all.</param>
public sealed record ReportDefinition(List<string>? Measures, List<string>? Products, string? Period, DateOnly? From, DateOnly? To, bool ByProduct);
public sealed record ReportRowDto(string Period, DateOnly Start, string? Product, IReadOnlyDictionary<string, long> Values);
public sealed record ReportResultDto(ReportDefinition Definition, IReadOnlyList<ReportMeasureDto> Measures, IReadOnlyList<ReportRowDto> Rows,
    IReadOnlyDictionary<string, long> Totals);
public sealed record SaveReportRequest(string? Name, ReportDefinition? Definition);
public sealed record SavedReportDto(Guid Id, string Name, ReportDefinition Definition, DateTimeOffset CreatedAt, string? CreatedByName);
public sealed record ReportsHomeDto(IReadOnlyList<ReportMeasureDto> Measures, IReadOnlyList<SavedReportDto> Saved);

/// <summary>Runs, exports and saves report-builder reports (Finance and super admins).</summary>
public sealed class PlatformReportService(IAppDbContext db, PlatformAudit audit)
{
    private sealed record DayValue(DateOnly Day, string Product, long Value);
    private sealed record PaymentDay(DateOnly Day, string Product, long Count, long Collected, long Refunded, long Plan);

    public async Task<ReportsHomeDto> HomeAsync(CancellationToken ct)
    {
        var rows = await db.SavedReports.AsNoTracking().OrderBy(r => r.Name).Take(200).ToListAsync(ct);
        var creators = rows.Select(r => r.CreatedBy).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => creators.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return new ReportsHomeDto(ReportMeasures.All, rows.Select(r => new SavedReportDto(r.Id, r.Name,
            new ReportDefinition(r.Measures, r.Products, r.Period, r.From, r.To, r.ByProduct), r.CreatedAt, names.GetValueOrDefault(r.CreatedBy))).ToList());
    }

    public async Task<SavedReportDto> SaveAsync(SaveReportRequest r, CancellationToken ct)
    {
        var name = string.Join(' ', (r.Name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length is 0 or > 80) throw BadRequestException.Field("name", "Name the report (up to 80 characters).");
        var d = Validate(r.Definition);
        var report = new SavedReport
        {
            Name = name, Measures = d.Measures!, Products = d.Products!, Period = d.Period!, From = d.From!.Value, To = d.To!.Value, ByProduct = d.ByProduct,
            CreatedBy = audit.ActorId,
        };
        db.SavedReports.Add(report);
        audit.Log("report.save", nameof(SavedReport), report.Id.ToString(), after: new { name, d.Measures, d.Products, d.Period, d.From, d.To, d.ByProduct });
        await db.SaveChangesAsync(ct);
        return (await HomeAsync(ct)).Saved.First(s => s.Id == report.Id);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var report = await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Report");
        db.SavedReports.Remove(report);
        audit.Log("report.delete", nameof(SavedReport), id.ToString(), before: new { report.Name });
        await db.SaveChangesAsync(ct);
    }

    public async Task<ReportResultDto> RunAsync(ReportDefinition? definition, CancellationToken ct)
    {
        var d = Validate(definition);
        var (period, from, to) = (d.Period!, d.From!.Value, d.To!.Value);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        // Each measure as (day, product, value) rows; active businesses as the running count of today's active businesses by the day they joined.
        var daily = new Dictionary<string, List<DayValue>>();
        List<DayValue>? joinedActive = null;
        foreach (var m in d.Measures!)
        {
            switch (m)
            {
                case ReportMeasures.Signups:
                    daily[m] = await db.SqlQuery<DayValue>($"""
                        SELECT (t.created_at AT TIME ZONE 'UTC')::date AS day, t.product AS product, count(*)::bigint AS value
                        FROM tenants t WHERE NOT t.is_demo AND t.created_at >= {start} AND t.created_at < {end} GROUP BY 1, 2
                        """).AsNoTracking().ToListAsync(ct);
                    break;
                case ReportMeasures.ActiveBusinesses:
                    // No status history is kept: a business counts from the day it joined while it is active today (not suspended or closed).
                    joinedActive = await db.SqlQuery<DayValue>($"""
                        SELECT (t.created_at AT TIME ZONE 'UTC')::date AS day, t.product AS product, count(*)::bigint AS value
                        FROM tenants t WHERE NOT t.is_demo AND t.status = 'Active' AND t.created_at < {end} GROUP BY 1, 2
                        """).AsNoTracking().ToListAsync(ct);
                    break;
                case ReportMeasures.SmsCreditSold:
                    daily[m] = await db.SqlQuery<DayValue>($"""
                        SELECT (p.paid_at AT TIME ZONE 'UTC')::date AS day, COALESCE(t.product, '') AS product, sum(p.amount_minor)::bigint AS value
                        FROM sms_purchases p LEFT JOIN tenants t ON t.id = p.tenant_id
                        WHERE NOT COALESCE(t.is_demo, FALSE) AND p.status = 'Paid' AND p.currency = 'NGN' AND p.paid_at >= {start} AND p.paid_at < {end} GROUP BY 1, 2
                        """).AsNoTracking().ToListAsync(ct);
                    break;
            }
        }
        if (d.Measures!.Any(m => m is ReportMeasures.PaymentsCount or ReportMeasures.PaymentsAmount or ReportMeasures.PlanRevenue or ReportMeasures.Refunds))
        {
            var payments = await PaymentDaysAsync(start, end, ct);
            daily[ReportMeasures.PaymentsCount] = payments.Select(p => new DayValue(p.Day, p.Product, p.Count)).ToList();
            daily[ReportMeasures.PaymentsAmount] = payments.Select(p => new DayValue(p.Day, p.Product, p.Collected)).ToList();
            daily[ReportMeasures.PlanRevenue] = payments.Select(p => new DayValue(p.Day, p.Product, p.Plan)).ToList();
            daily[ReportMeasures.Refunds] = payments.Select(p => new DayValue(p.Day, p.Product, p.Refunded)).ToList();
        }

        // Products: the chosen ones, else every product (and any other value found in the data, so nothing is silently left out).
        var seen = daily.Values.SelectMany(v => v).Concat(joinedActive ?? []).Select(v => v.Product).Distinct();
        var products = d.Products!.Count > 0 ? d.Products : Products.All.Order().Concat(seen.Where(p => !Products.All.Contains(p)).Order()).ToList();
        bool InScope(string product) => d.Products!.Count == 0 || d.Products.Contains(product);

        var rows = new List<ReportRowDto>();
        for (var bucket = ReportPeriods.Start(from, period); bucket <= to; bucket = ReportPeriods.Next(bucket, period))
        {
            var first = bucket < from ? from : bucket;
            var lastDay = ReportPeriods.Next(bucket, period).AddDays(-1);
            var last = lastDay > to ? to : lastDay;
            foreach (var product in d.ByProduct ? products.Cast<string?>() : [null])
            {
                bool Match(DayValue v) => (product is null ? InScope(v.Product) : v.Product == product);
                var values = new Dictionary<string, long>();
                foreach (var m in d.Measures!)
                    values[m] = m == ReportMeasures.ActiveBusinesses
                        ? joinedActive!.Where(v => v.Day <= last && Match(v)).Sum(v => v.Value)
                        : daily[m].Where(v => v.Day >= first && v.Day <= last && Match(v)).Sum(v => v.Value);
                rows.Add(new ReportRowDto(ReportPeriods.Label(bucket, period), bucket, product, values));
            }
        }
        // Totals: flows add up over the range; active businesses is a level, so its total is the level at the end of the range.
        var totals = d.Measures!.ToDictionary(m => m, m => m == ReportMeasures.ActiveBusinesses
            ? rows.Where(r => r.Start == rows[^1].Start).Sum(r => r.Values[m])
            : rows.Sum(r => r.Values[m]));
        return new ReportResultDto(d, ReportMeasures.All.Where(m => d.Measures!.Contains(m.Key)).ToList(), rows, totals);
    }

    /// <summary>The report as CSV: one row per period (and product), amounts in naira. Text cells are quoted and can't start a formula.</summary>
    public async Task<string> CsvAsync(ReportDefinition? definition, CancellationToken ct)
    {
        var result = await RunAsync(definition, ct);
        var measures = result.Definition.Measures!;
        var sb = new StringBuilder("period,product");
        foreach (var m in measures) sb.Append(',').Append(m);
        sb.Append('\n');
        foreach (var row in result.Rows)
        {
            sb.Append(Csv.Cell(row.Period)).Append(',').Append(Csv.Cell(row.Product ?? "all"));
            foreach (var m in measures)
            {
                sb.Append(',');
                var v = row.Values[m];
                sb.Append(ReportMeasures.IsMoney(m) ? (v / 100m).ToString("0.00", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Platform payments per day and product, NGN only, the same sources and "collected" rule as the Payments page (PlatformMoneyService):
    /// course sales, short-let stays, boosts and plan payments. Counted: payments that received money (later refunds included).
    /// A plan payment refunded in part keeps what wasn't sent back as collected (and plan revenue); only refunded_minor counts as refunded.
    /// Demo businesses are left out, here and in every other measure.
    /// </summary>
    private Task<List<PaymentDay>> PaymentDaysAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken ct) =>
        db.SqlQuery<PaymentDay>($"""
            SELECT (x.created_at AT TIME ZONE 'UTC')::date AS day, x.product AS product, count(*)::bigint AS count,
                   sum(x.collected)::bigint AS collected, sum(x.refunded)::bigint AS refunded, sum(x.plan)::bigint AS plan
            FROM (
                SELECT o.created_at, 'courses' AS product,
                       CASE WHEN o.status = 'Paid' THEN o.total_minor ELSE 0 END::bigint AS collected,
                       CASE WHEN o.status = 'Refunded' THEN o.total_minor ELSE 0 END::bigint AS refunded, 0::bigint AS plan
                FROM course_orders o LEFT JOIN tenants t ON t.id = o.tenant_id
                WHERE NOT COALESCE(t.is_demo, FALSE) AND o.total_minor > 0 AND o.status IN ('Paid', 'Refunded') AND o.currency = 'NGN' AND o.created_at >= {start} AND o.created_at < {end}
                UNION ALL
                SELECT s.created_at, 'property', GREATEST(s.total_minor - s.refund_minor, 0)::bigint, s.refund_minor::bigint, 0::bigint
                FROM stays s LEFT JOIN tenants t ON t.id = s.tenant_id
                WHERE NOT COALESCE(t.is_demo, FALSE) AND (s.paid_at IS NOT NULL OR s.refund_minor > 0) AND s.currency = 'NGN' AND s.created_at >= {start} AND s.created_at < {end}
                UNION ALL
                SELECT b.created_at, 'property', b.amount_minor::bigint, 0::bigint, 0::bigint
                FROM boosts b LEFT JOIN tenants t ON t.id = b.tenant_id
                WHERE NOT COALESCE(t.is_demo, FALSE) AND b.paid_at IS NOT NULL AND b.currency = 'NGN' AND b.created_at >= {start} AND b.created_at < {end}
                UNION ALL
                SELECT p.created_at, COALESCE(t.product, ''),
                       CASE WHEN p.status IN ('Succeeded', 'Refunded') THEN GREATEST(p.amount_minor - p.refunded_minor, 0) ELSE 0 END::bigint,
                       CASE WHEN p.status = 'Refunded' THEN p.refunded_minor ELSE 0 END::bigint,
                       CASE WHEN p.status IN ('Succeeded', 'Refunded') THEN GREATEST(p.amount_minor - p.refunded_minor, 0) ELSE 0 END::bigint
                FROM payments p LEFT JOIN tenants t ON t.id = p.tenant_id
                WHERE NOT COALESCE(t.is_demo, FALSE) AND p.status IN ('Succeeded', 'Refunded') AND p.currency = 'NGN' AND p.created_at >= {start} AND p.created_at < {end}
            ) x
            GROUP BY 1, 2
            """).AsNoTracking().ToListAsync(ct);

    private static ReportDefinition Validate(ReportDefinition? d)
    {
        if (d is null) throw BadRequestException.Field("measures", "Choose at least one measure.");
        var measures = (d.Measures ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim().ToLowerInvariant()).Distinct().ToList();
        if (measures.Count == 0) throw BadRequestException.Field("measures", "Choose at least one measure.");
        if (measures.Any(m => ReportMeasures.All.All(x => x.Key != m))) throw BadRequestException.Field("measures", "Choose measures from the list.");
        // Kept in the order of the fixed list, so columns read the same way every time.
        measures = ReportMeasures.All.Select(x => x.Key).Where(measures.Contains).ToList();
        var products = (d.Products ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim().ToLowerInvariant()).Distinct().Order().ToList();
        if (products.Any(p => !Products.All.Contains(p))) throw BadRequestException.Field("products", "Choose products from the list.");
        var period = (d.Period ?? ReportPeriods.Month).Trim().ToLowerInvariant();
        if (period is not (ReportPeriods.Day or ReportPeriods.Week or ReportPeriods.Month))
            throw BadRequestException.Field("period", "Choose day, week or month.");
        if (d.From is not { } from || d.To is not { } to) throw BadRequestException.Field("from", "Choose the dates the report covers.");
        if (to < from) throw BadRequestException.Field("to", "The end date must be on or after the start date.");
        if (from < new DateOnly(2000, 1, 1) || to > new DateOnly(2100, 1, 1)) throw BadRequestException.Field("from", "Choose dates between 2000 and 2100.");
        var max = ReportPeriods.MaxDays(period);
        if (to.DayNumber - from.DayNumber + 1 > max)
            throw BadRequestException.Field("to", $"A {period}ly report covers up to {max} days. Choose a shorter range or a longer period.");
        return new ReportDefinition(measures, products, period, from, to, d.ByProduct);
    }
}
