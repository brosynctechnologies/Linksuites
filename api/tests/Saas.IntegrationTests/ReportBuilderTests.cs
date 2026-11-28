using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Wave 4, admin console 4e.4: the report builder (fixed measures, numbers on seeded data, bounds, saved reports, CSV safety).</summary>
[Collection(nameof(ApiCollection))]
public sealed class ReportBuilderTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    private static DateTimeOffset At(int year, int month, int day, int hour = 10) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static readonly string[] AllMeasures =
        ["signups", "active_businesses", "payments_count", "payments_amount", "plan_revenue", "refunds", "sms_credit_sold"];

    private static object Definition(string period, string from, string to, bool byProduct = false, string[]? products = null, string[]? measures = null) =>
        new { measures = measures ?? AllMeasures, products = products ?? [], period, from, to, byProduct };

    private Task<Guid> TenantAsync(string product, DateTimeOffset createdAt, TenantStatus status = TenantStatus.Active, string? name = null) =>
        api.WithDbAsync(async db =>
        {
            var slug = "rb-" + Guid.NewGuid().ToString("N")[..12];
            var t = new Tenant { Name = name ?? slug, Slug = slug, Product = product, Status = status, CreatedAt = createdAt };
            db.Tenants.Add(t);
            await db.SaveChangesAsync(Ct);
            return t.Id;
        });

    // A Refunded payment is refunded in full unless refunded says how much went back.
    private Task PaymentAsync(Guid tenantId, long amount, PaymentStatus status, DateTimeOffset createdAt, string currency = "NGN", long? refunded = null) =>
        api.WithDbAsync(async db =>
    {
        db.Payments.Add(new Payment
        {
            TenantId = tenantId, AmountMinor = amount, Currency = currency, Provider = "paystack", ProviderRef = "rb_" + Guid.NewGuid().ToString("N"),
            Status = status, RefundedMinor = refunded ?? (status == PaymentStatus.Refunded ? amount : 0), Purpose = "subscription", CreatedAt = createdAt, PaidAt = status is PaymentStatus.Succeeded or PaymentStatus.Refunded ? createdAt : null,
        });
        return await db.SaveChangesAsync(Ct);
    });

    private Task SmsAsync(Guid tenantId, long amount, SmsPurchaseStatus status, DateTimeOffset paidAt) => api.WithDbAsync(async db =>
    {
        db.SmsPurchases.Add(new SmsPurchase
        {
            TenantId = tenantId, AmountMinor = amount, Reference = "sms_" + Guid.NewGuid().ToString("N"), Provider = "paystack", Status = status,
            PaidAt = status == SmsPurchaseStatus.Paid ? paidAt : null, CreatedAt = paidAt,
        });
        return await db.SaveChangesAsync(Ct);
    });

    private static long V(JsonElement row, string measure) => row.GetProperty("values").GetProperty(measure).GetInt64();

    [Fact]
    public async Task Report_numbers_are_right_on_seeded_data()
    {
        // March 2019: a month no other test writes to.
        await TenantAsync("invoices", At(2019, 2, 10)); // before the range: active all along
        var inv = await TenantAsync("invoices", At(2019, 3, 4));
        await TenantAsync("invoices", At(2019, 3, 5));
        await TenantAsync("invoices", At(2019, 3, 6), TenantStatus.Suspended); // a sign-up, but not active
        await TenantAsync("invoices", At(2019, 3, 20));
        var school = await TenantAsync("school", At(2019, 3, 20));
        await PaymentAsync(inv, 500_000, PaymentStatus.Succeeded, At(2019, 3, 5));
        await PaymentAsync(inv, 200_000, PaymentStatus.Refunded, At(2019, 3, 21));
        await PaymentAsync(inv, 999, PaymentStatus.Pending, At(2019, 3, 6)); // never received
        await PaymentAsync(inv, 700, PaymentStatus.Succeeded, At(2019, 3, 6), "USD"); // not the reporting currency
        await SmsAsync(school, 100_000, SmsPurchaseStatus.Paid, At(2019, 3, 12));
        await SmsAsync(school, 50_000, SmsPurchaseStatus.Pending, At(2019, 3, 13));
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);

        var weekly = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run", Definition("week", "2019-03-01", "2019-03-31"), Ct));
        var rows = weekly.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["2019-02-25", "2019-03-04", "2019-03-11", "2019-03-18", "2019-03-25"], rows.Select(r => r.GetProperty("period").GetString()));
        Assert.Equal([0L, 3, 0, 2, 0], rows.Select(r => V(r, "signups")));
        Assert.Equal([1L, 3, 3, 5, 5], rows.Select(r => V(r, "active_businesses")));
        Assert.Equal([0L, 1, 0, 1, 0], rows.Select(r => V(r, "payments_count")));
        Assert.Equal([0L, 500_000, 0, 0, 0], rows.Select(r => V(r, "payments_amount")));
        Assert.Equal([0L, 500_000, 0, 0, 0], rows.Select(r => V(r, "plan_revenue")));
        Assert.Equal([0L, 0, 0, 200_000, 0], rows.Select(r => V(r, "refunds")));
        Assert.Equal([0L, 0, 100_000, 0, 0], rows.Select(r => V(r, "sms_credit_sold")));
        var totals = weekly.GetProperty("totals");
        Assert.Equal((5, 5, 2, 500_000, 200_000, 100_000), (totals.GetProperty("signups").GetInt64(), totals.GetProperty("active_businesses").GetInt64(),
            totals.GetProperty("payments_count").GetInt64(), totals.GetProperty("payments_amount").GetInt64(), totals.GetProperty("refunds").GetInt64(),
            totals.GetProperty("sms_credit_sold").GetInt64()));

        var monthly = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run", Definition("month", "2019-03-01", "2019-03-31"), Ct));
        var march = Assert.Single(monthly.GetProperty("rows").EnumerateArray().ToList());
        Assert.Equal(("2019-03", 5L, 5L), (march.GetProperty("period").GetString(), V(march, "signups"), V(march, "active_businesses")));

        // By product, invoices only.
        var byProduct = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run",
            Definition("month", "2019-03-01", "2019-03-31", byProduct: true, products: ["invoices"]), Ct));
        var invoices = Assert.Single(byProduct.GetProperty("rows").EnumerateArray().ToList());
        Assert.Equal(("invoices", 4L, 4L, 500_000L, 0L), (invoices.GetProperty("product").GetString(), V(invoices, "signups"),
            V(invoices, "active_businesses"), V(invoices, "plan_revenue"), V(invoices, "sms_credit_sold")));
        var all = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run", Definition("month", "2019-03-01", "2019-03-31", byProduct: true), Ct));
        var schoolRow = all.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("product").GetString() == "school");
        Assert.Equal((1L, 100_000L), (V(schoolRow, "signups"), V(schoolRow, "sms_credit_sold")));

        // Daily, a partial week at both ends.
        var daily = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run",
            Definition("day", "2019-03-04", "2019-03-06", measures: ["signups"]), Ct));
        Assert.Equal([1L, 1, 1], daily.GetProperty("rows").EnumerateArray().Select(r => V(r, "signups")));
    }

    [Fact]
    public async Task A_partial_plan_refund_counts_like_the_payments_page()
    {
        // April 2019: a month no other test writes to. 300,000 paid, 100,000 of it refunded: 200,000 collected, 100,000 refunded.
        var inv = await TenantAsync("invoices", At(2019, 4, 2), TenantStatus.Closed);
        await PaymentAsync(inv, 300_000, PaymentStatus.Refunded, At(2019, 4, 3), refunded: 100_000);
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);

        var report = await Json(await finance.PostAsJsonAsync("/api/platform/reports/run",
            Definition("month", "2019-04-01", "2019-04-30", measures: ["payments_count", "payments_amount", "plan_revenue", "refunds"]), Ct));
        var april = Assert.Single(report.GetProperty("rows").EnumerateArray().ToList());
        Assert.Equal((1L, 200_000L, 200_000L, 100_000L),
            (V(april, "payments_count"), V(april, "payments_amount"), V(april, "plan_revenue"), V(april, "refunds")));

        // The Payments page says the same for this payment.
        var page = await Json(await finance.GetAsync("/api/platform/payments?from=2019-04-01T00:00:00Z&to=2019-04-30T23:59:59Z&pageSize=100", Ct));
        var row = Assert.Single(page.GetProperty("items").EnumerateArray().Where(r => r.GetProperty("businessId").GetGuid() == inv).ToList());
        Assert.Equal((200_000L, 100_000L), (row.GetProperty("collectedMinor").GetInt64(), row.GetProperty("refundedMinor").GetInt64()));
    }

    [Fact]
    public async Task Definitions_are_checked_and_ranges_bounded()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var (moderator, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Moderator);
        async Task<HttpStatusCode> Run(object d) => (await finance.PostAsJsonAsync("/api/platform/reports/run", d, Ct)).StatusCode;

        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("day", "2026-01-01", "2026-06-30"))); // more than 92 days
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("week", "2024-01-01", "2026-01-01")));
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("month", "2019-01-01", "2026-01-01")));
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("month", "2026-02-01", "2026-01-01"))); // backwards
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("hour", "2026-01-01", "2026-01-02")));
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("day", "2026-01-01", "2026-01-02", measures: ["signups; DROP TABLE tenants"])));
        Assert.Equal(HttpStatusCode.BadRequest, await Run(Definition("day", "2026-01-01", "2026-01-02", products: ["nope"])));
        Assert.Equal(HttpStatusCode.BadRequest, await Run(new { }));
        Assert.Equal(HttpStatusCode.OK, await Run(Definition("day", "2026-01-01", "2026-04-01"))); // exactly 91 days
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.PostAsJsonAsync("/api/platform/reports/run", Definition("day", "2026-01-01", "2026-01-02"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Saved_reports_and_a_formula_safe_csv()
    {
        // A product value a spreadsheet would run as a formula, in a month no other test writes to.
        var odd = await TenantAsync("=HYPERLINK(\"http://evil.test\",\"x\")", At(2018, 6, 4), TenantStatus.Closed);
        var inv = await TenantAsync("invoices", At(2018, 6, 5), TenantStatus.Closed); // closed: not active in the other test's months
        await PaymentAsync(inv, 123_456, PaymentStatus.Succeeded, At(2018, 6, 5));
        try
        {
            var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
            var csv = await finance.PostAsJsonAsync("/api/platform/reports/run.csv",
                Definition("month", "2018-06-01", "2018-06-30", byProduct: true, measures: ["signups", "payments_amount"]), Ct);
            Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
            Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
            var lines = (await csv.Content.ReadAsStringAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("period,product,signups,payments_amount", lines[0]);
            Assert.Contains("\"2018-06\",\"invoices\",1,1234.56", lines);
            Assert.Contains("\"2018-06\",\"'=HYPERLINK(\"\"http://evil.test\"\",\"\"x\"\")\",1,0.00", lines);
            Assert.DoesNotContain(lines.Skip(1), l => l.StartsWith('=') || l.Contains(",=") || l.Contains(",\"="));

            var saved = await Json(await finance.PostAsJsonAsync("/api/platform/reports",
                new { name = "  Monthly   money ", definition = Definition("month", "2018-01-01", "2018-12-31", measures: ["refunds", "signups"]) }, Ct));
            Assert.Equal("Monthly money", saved.GetProperty("name").GetString());
            Assert.Equal(["signups", "refunds"], saved.GetProperty("definition").GetProperty("measures").EnumerateArray().Select(m => m.GetString()));
            var id = saved.GetProperty("id").GetGuid();
            var home = await Json(await finance.GetAsync("/api/platform/reports", Ct));
            Assert.Contains(home.GetProperty("saved").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
            Assert.Equal(7, home.GetProperty("measures").GetArrayLength());
            Assert.Equal(HttpStatusCode.BadRequest, (await finance.PostAsJsonAsync("/api/platform/reports",
                new { name = "", definition = Definition("month", "2018-01-01", "2018-12-31") }, Ct)).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await finance.DeleteAsync($"/api/platform/reports/{id}", Ct)).StatusCode);
            Assert.DoesNotContain((await Json(await finance.GetAsync("/api/platform/reports", Ct))).GetProperty("saved").EnumerateArray(),
                r => r.GetProperty("id").GetGuid() == id);
            Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "report.save" && a.EntityId == id.ToString(), Ct)));
            Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "report.delete" && a.EntityId == id.ToString(), Ct)));
        }
        finally
        {
            await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == odd).ExecuteDeleteAsync(Ct));
        }
    }
}
