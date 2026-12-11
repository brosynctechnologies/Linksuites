using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go in the admin console: the switch, prices, special rates, the business list and comps with places.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PaygAdminTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static readonly Dictionary<string, long> SchoolPrices = new() { [PaygUnits.Students] = 50_000, [PaygUnits.Staff] = 200_000 };

    private static Task<HttpResponseMessage> SaveAsync(HttpClient admin, bool enabled, Dictionary<string, long>? prices = null, long minimum = 1_000_000) =>
        admin.PutAsJsonAsync($"/api/platform/payg/{Products.School}", new { enabled, unitPrices = prices ?? SchoolPrices, minimumMinor = minimum }, Ct);

    /// <summary>Runs the body, then puts SchoolLink's pay as you go back as seeded (off, spec prices).</summary>
    private async Task WithSchoolSettingsRestoredAsync(HttpClient admin, Func<Task> body)
    {
        try { await body(); }
        finally { (await SaveAsync(admin, false)).EnsureSuccessStatusCode(); }
    }

    private Task<Guid> RunningAsync(Guid tenantId, long students, long staff) => api.WithDbAsync(async db =>
    {
        var plan = await db.Plans.FirstAsync(p => p.Product == Products.School && p.Code == PaygUnits.PlanCode, Ct);
        var sub = new Subscription
        {
            TenantId = tenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = DateTimeOffset.UtcNow.AddDays(-1),
            CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(60), Provider = "paystack", ProviderRef = $"t_{Guid.NewGuid():N}",
        };
        sub.Snapshot(plan, 1_000_000, "NGN");
        sub.Limits![PaygUnits.Students] = students;
        sub.Limits[PaygUnits.Staff] = PaygPayment.StaffSeatLimit(staff);
        sub.UnitPrices = new Dictionary<string, long>(plan.UnitPrices);
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);
        return sub.Id;
    });

    [Fact]
    public async Task Turning_payg_on_shows_the_plan_and_off_hides_it_without_ending_running_periods()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var school = await new SchoolKit(api).SchoolAsync("Admin Switch Academy");
        await WithSchoolSettingsRestoredAsync(finance, async () =>
        {
            var on = await Json(await SaveAsync(finance, true));
            Assert.True(on.GetProperty("enabled").GetBoolean());
            var plans = (await Json(await school.Owner.GetAsync("/api/billing", Ct))).GetProperty("plans").EnumerateArray().Select(p => p.GetProperty("code").GetString());
            Assert.Contains(PaygUnits.PlanCode, plans);

            var subId = await RunningAsync(school.TenantId, 20, 2);
            var off = await Json(await SaveAsync(finance, false));
            Assert.False(off.GetProperty("enabled").GetBoolean());
            var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == subId, Ct));
            Assert.Equal(SubscriptionStatus.Active, sub.Status);
            var billing = await Json(await school.Owner.GetAsync("/api/billing", Ct));
            Assert.Equal(PaygUnits.PlanCode, billing.GetProperty("currentPlan").GetProperty("code").GetString());
            Assert.False((await Json(await school.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("enabled").GetBoolean());
        });
    }

    [Fact]
    public async Task Price_change_does_not_touch_running_periods()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var school = await new SchoolKit(api).SchoolAsync("Admin Price Academy");
        var subId = await RunningAsync(school.TenantId, 20, 2);
        await WithSchoolSettingsRestoredAsync(finance, async () =>
        {
            await Json(await SaveAsync(finance, true, new() { [PaygUnits.Students] = 70_000, [PaygUnits.Staff] = 250_000 }, 500_000));
            var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == subId, Ct));
            Assert.Equal(50_000, sub.UnitPrices![PaygUnits.Students]);

            var quote = (await Json(await school.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("quote");
            Assert.Equal(70_000, quote.GetProperty("unitPrices").GetProperty(PaygUnits.Students).GetInt64());
            Assert.Equal(500_000, quote.GetProperty("minimumMinor").GetInt64());

            var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Where(a => a.Action == "payg.settings").OrderByDescending(a => a.CreatedAt).FirstAsync(Ct));
            Assert.Equal(Products.School, audit.EntityId);
        });
    }

    [Fact]
    public async Task Special_rate_crud_and_audit()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var school = await new SchoolKit(api).SchoolAsync("Admin Rate Academy");
        var path = $"/api/platform/payg/{Products.School}/rates/{school.TenantId}";

        await Json(await finance.PutAsJsonAsync(path, new { unitPrices = new Dictionary<string, long> { [PaygUnits.Students] = 30_000 }, minimumMinor = 0, note = "Mission school" }, Ct));
        var settings = await Json(await finance.GetAsync($"/api/platform/payg/{Products.School}", Ct));
        var rate = settings.GetProperty("rates").EnumerateArray().Single(r => r.GetProperty("tenantId").GetGuid() == school.TenantId);
        Assert.Equal("Mission school", rate.GetProperty("note").GetString());
        Assert.Equal("Admin Rate Academy", rate.GetProperty("businessName").GetString());
        var quote = (await Json(await school.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("quote");
        Assert.Equal(30_000, quote.GetProperty("unitPrices").GetProperty(PaygUnits.Students).GetInt64());

        await Json(await finance.PutAsJsonAsync(path, new { unitPrices = new Dictionary<string, long> { [PaygUnits.Students] = 40_000 }, minimumMinor = 0, note = "Raised" }, Ct));
        Assert.Equal(1, await api.WithDbAsync(db => db.PaygRates.IgnoreQueryFilters().CountAsync(r => r.TenantId == school.TenantId, Ct)));

        Assert.Equal(HttpStatusCode.NoContent, (await finance.DeleteAsync(path, Ct)).StatusCode);
        Assert.Equal(0, await api.WithDbAsync(db => db.PaygRates.IgnoreQueryFilters().CountAsync(r => r.TenantId == school.TenantId, Ct)));

        var actions = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EntityId == school.TenantId.ToString() && a.Action.StartsWith("payg.")).OrderBy(a => a.CreatedAt).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["payg.rate_set", "payg.rate_set", "payg.rate_removed"], actions);

        // A business of another product can't get a SchoolLink rate.
        var clinic = await new CareKit(api).ClinicAsync("Admin Rate Clinic");
        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PutAsJsonAsync($"/api/platform/payg/{Products.School}/rates/{clinic.TenantId}",
            new { unitPrices = new Dictionary<string, long> { [PaygUnits.Students] = 30_000 }, minimumMinor = 0 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Business_list_shows_paid_vs_used()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Admin List Academy");
        var classId = await kit.ClassAsync(school);
        await kit.StudentAsync(school, classId, "Ada");
        await RunningAsync(school.TenantId, 20, 2);

        var settings = await Json(await finance.GetAsync($"/api/platform/payg/{Products.School}", Ct));
        var row = settings.GetProperty("businesses").EnumerateArray().Single(b => b.GetProperty("tenantId").GetGuid() == school.TenantId);
        Assert.Equal("Admin List Academy", row.GetProperty("name").GetString());
        Assert.Equal(20, row.GetProperty("paid").GetProperty(PaygUnits.Students).GetInt64());
        Assert.Equal(2, row.GetProperty("paid").GetProperty(PaygUnits.Staff).GetInt64());
        Assert.Equal(1, row.GetProperty("used").GetProperty("students").GetInt32());
    }

    [Fact]
    public async Task Validation_rejects_unknown_units_and_zero_prices()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        await WithSchoolSettingsRestoredAsync(finance, async () =>
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(finance, true, new() { [PaygUnits.Students] = 50_000, [PaygUnits.Staff] = 200_000, ["patients"] = 100 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(finance, true, new() { [PaygUnits.Students] = 0, [PaygUnits.Staff] = 200_000 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(finance, true, new() { [PaygUnits.Students] = 50_000 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(finance, true, null, -1)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await finance.GetAsync($"/api/platform/payg/{Products.Invoices}", Ct)).StatusCode);
        });
    }

    [Fact]
    public async Task A_comp_with_places_sets_the_limits()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var school = await new SchoolKit(api).SchoolAsync("Admin Comp Academy");
        var response = await finance.PostAsJsonAsync($"/api/platform/businesses/{school.TenantId}/comp", new
        {
            planCode = PaygUnits.PlanCode, until = DateTimeOffset.UtcNow.AddMonths(2), reason = "Pilot school", places = new { students = 40, staff = 3 },
        }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.TenantId == school.TenantId && s.Provider == "comp", Ct));
        Assert.Equal(40, sub.Limits![PaygUnits.Students]);
        Assert.Equal(4, sub.Limits[PaygUnits.Staff]);

        var noPlaces = await finance.PostAsJsonAsync($"/api/platform/businesses/{school.TenantId}/comp", new
        {
            planCode = PaygUnits.PlanCode, until = DateTimeOffset.UtcNow.AddMonths(2), reason = "Pilot school",
        }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noPlaces.StatusCode);
    }

    [Fact]
    public async Task Applying_the_payg_plan_to_subscribers_keeps_their_places()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var school = await new SchoolKit(api).SchoolAsync("Apply Keeps Places Academy");
        var subId = await RunningAsync(school.TenantId, students: 120, staff: 7);
        var planId = await api.WithDbAsync(db => db.Plans.Where(p => p.Product == Products.School && p.Code == PaygUnits.PlanCode).Select(p => p.Id).FirstAsync(Ct));

        await Json(await finance.PostAsJsonAsync($"/api/platform/plans/{planId}/apply-to-subscribers", new { reason = "New feature lines for everyone." }, Ct));

        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == subId, Ct));
        Assert.Equal(120, sub.Limits![PaygUnits.Students]);
        Assert.Equal(PaygPayment.StaffSeatLimit(7), sub.Limits[PaygUnits.Staff]);
    }

    [Fact]
    public async Task Support_role_cannot_change_prices()
    {
        var (support, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(support, true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"/api/platform/payg/{Products.School}", Ct)).StatusCode);
    }

    private Task<Guid> PeriodAsync(Guid tenantId, string product, DateTimeOffset start, DateTimeOffset end, long price) => api.WithDbAsync(async db =>
    {
        var plan = await db.Plans.FirstAsync(p => p.Product == product && p.Code == PaygUnits.PlanCode, Ct);
        var sub = new Subscription
        {
            TenantId = tenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = start, CurrentPeriodEnd = end,
            Provider = "paystack", ProviderRef = $"t_{Guid.NewGuid():N}",
        };
        sub.Snapshot(plan, price, "NGN");
        sub.UnitPrices = new Dictionary<string, long>(plan.UnitPrices);
        db.Subscriptions.Add(sub);
        await db.SaveChangesAsync(Ct);
        return sub.Id;
    });

    private static async Task<long> MrrAsync(HttpClient finance) =>
        (await Json(await finance.GetAsync("/api/platform/overview", Ct))).GetProperty("mrrMinor").GetInt64();

    [Fact]
    public async Task Mrr_counts_a_payg_period_spread_per_month()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var now = DateTimeOffset.UtcNow;
        var before = await MrrAsync(finance);

        var school = await new SchoolKit(api).SchoolAsync("Mrr Payg Academy");
        var schoolSub = await PeriodAsync(school.TenantId, Products.School, now.AddDays(-1), now.AddDays(-1).AddMonths(4), 20_000_000);
        await PeriodAsync(school.TenantId, Products.School, now.AddDays(-1).AddMonths(4), now.AddMonths(8), 9_000_000); // paid ahead: not yet
        await api.WithDbAsync(async db =>
        {
            db.Payments.Add(new Payment
            {
                TenantId = school.TenantId, AmountMinor = 400_000, Currency = "NGN", Provider = "paystack", ProviderRef = $"t_{Guid.NewGuid():N}",
                Purpose = "subscription", Status = PaymentStatus.Succeeded, PaidAt = now,
                Metadata = new() { [PaygPayment.Kind] = PaygPayment.TopUp, [PaygPayment.SubscriptionKey] = schoolSub.ToString(), [PaygPayment.PlacesKey(PaygUnits.Students)] = "8" },
            });
            return await db.SaveChangesAsync(Ct);
        });
        var shortTerm = await new SchoolKit(api).SchoolAsync("Mrr Short Term Academy");
        await PeriodAsync(shortTerm.TenantId, Products.School, now.AddDays(-1), now.AddDays(59), 6_000_000);
        var clinic = await new CareKit(api).ClinicAsync("Mrr Payg Clinic");
        await PeriodAsync(clinic.TenantId, Products.Care, now.AddDays(-1), now.AddDays(-1).AddMonths(1), 1_200_000);
        var demo = await new SchoolKit(api).SchoolAsync("Mrr Demo Academy");
        await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == demo.TenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, true), Ct));
        await PeriodAsync(demo.TenantId, Products.School, now.AddDays(-1), now.AddDays(-1).AddMonths(4), 50_000_000);

        Assert.Equal(before + 5_000_000 + 100_000 + 3_000_000 + 1_200_000, await MrrAsync(finance));
    }
}
