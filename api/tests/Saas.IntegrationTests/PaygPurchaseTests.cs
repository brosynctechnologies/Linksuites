using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go: buying a period, topping up places, and the claim-once confirmation behind both.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PaygPurchaseTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Lagos = TimeSpan.FromHours(1);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    /// <summary>Shows the product's pay-as-you-go plan for the body, then hides it again (the plans table is shared by every test).</summary>
    internal static async Task WithPaygOnAsync(ApiFixture api, string product, Func<Task> body)
    {
        await SetHiddenAsync(api, product, false);
        try { await body(); }
        finally { await SetHiddenAsync(api, product, true); }
    }

    private static Task SetHiddenAsync(ApiFixture api, string product, bool hidden) => api.WithDbAsync(db => db.Plans
        .Where(p => p.Product == product && p.Code == PaygUnits.PlanCode).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsHidden, hidden), Ct));

    private Task SetStudentPriceAsync(long price) => api.WithDbAsync(async db =>
    {
        var plan = await db.Plans.FirstAsync(p => p.Product == Products.School && p.Code == PaygUnits.PlanCode, Ct);
        plan.UnitPrices = new Dictionary<string, long>(plan.UnitPrices) { [PaygUnits.Students] = price };
        return await db.SaveChangesAsync(Ct);
    });

    private Task SetTermEndAsync(Guid tenantId, DateOnly end) => api.WithDbAsync(async db =>
    {
        var term = await db.Terms.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.TenantId == tenantId && t.IsCurrent, Ct);
        if (term is null)
        {
            var session = new Saas.Domain.School.AcademicSession { TenantId = tenantId, Name = $"S-{Guid.NewGuid():N}"[..12], StartDate = end.AddMonths(-8), EndDate = end.AddMonths(4) };
            db.AcademicSessions.Add(session);
            db.Terms.Add(new Saas.Domain.School.Term { TenantId = tenantId, SessionId = session.Id, Number = 1, Name = "First term", StartDate = end.AddMonths(-3), EndDate = end, IsCurrent = true });
        }
        else
        {
            term.EndDate = end;
            term.StartDate = end.AddMonths(-3);
        }
        return await db.SaveChangesAsync(Ct);
    });

    private static DateOnly LagosToday() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Lagos).DateTime);

    private static object Places(int? students = null, int? staff = null, int? patients = null) => new { students, staff, patients };

    /// <summary>Starts an online checkout and returns its reference and amount.</summary>
    private async Task<(string Reference, long Amount)> CheckoutAsync(HttpClient owner, string path, object body)
    {
        var checkout = await Json(await owner.PostAsJsonAsync(path, body, Ct));
        var url = checkout.GetProperty("authorizationUrl").GetString()!;
        var init = api.Gateway.Initialized.Last(i => url.EndsWith(i.Reference));
        return (init.Reference, init.AmountMinor);
    }

    private async Task ConfirmAsync(string reference, long amount)
    {
        using var scope = api.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BillingService>().ConfirmPaymentAsync(reference, amount, "NGN", Ct);
    }

    private Task<List<Subscription>> PaygSubsAsync(Guid tenantId) => api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking()
        .Where(s => s.TenantId == tenantId && s.Plan!.Code == PaygUnits.PlanCode).OrderBy(s => s.CurrentPeriodStart).ToListAsync(Ct));

    private async Task<SchoolKit.School> PaidSchoolAsync(string name, int students = 300, int staff = 25)
    {
        var school = await new SchoolKit(api).SchoolAsync(name);
        await SetTermEndAsync(school.TenantId, LagosToday().AddDays(60));
        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/checkout", Places(students, staff));
        await ConfirmAsync(reference, amount);
        return school;
    }

    [Fact]
    public async Task Paying_creates_a_subscription_whose_limits_are_the_places() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await new SchoolKit(api).SchoolAsync("Payg Buyer Academy");
        var termEnd = LagosToday().AddDays(60);
        await SetTermEndAsync(school.TenantId, termEnd);

        var status = await Json(await school.Owner.GetAsync("/api/billing/payg", Ct));
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("running").ValueKind);

        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/checkout", Places(300, 25));
        Assert.Equal(20_000_000, amount);
        await ConfirmAsync(reference, amount);

        var sub = Assert.Single(await PaygSubsAsync(school.TenantId));
        Assert.Equal(300, sub.Limits![LimitKeys.Students]);
        Assert.Equal(26, sub.Limits[LimitKeys.TeamSeats]); // 25 staff places and the owner's own seat
        Assert.Equal(20_000_000, sub.PriceMinor);
        Assert.Equal(50_000, sub.UnitPrices![PaygUnits.Students]);
        Assert.Equal(new DateTimeOffset(termEnd.ToDateTime(new TimeOnly(23, 59, 59)), Lagos), sub.CurrentPeriodEnd);

        var billing = await Json(await school.Owner.GetAsync("/api/billing", Ct));
        Assert.Equal(PaygUnits.PlanCode, billing.GetProperty("currentPlan").GetProperty("code").GetString());
        var running = (await Json(await school.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("running");
        Assert.Equal(300, running.GetProperty("paid").GetProperty(PaygUnits.Students).GetInt64());
        Assert.Equal(25, running.GetProperty("paid").GetProperty(PaygUnits.Staff).GetInt64());
    });

    [Fact]
    public async Task Webhook_and_verify_both_arriving_raise_places_once() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await PaidSchoolAsync("Payg Once Academy");
        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/topup/checkout", Places(students: 20));
        Assert.Equal(20 * 50_000, amount);

        await Task.WhenAll(ConfirmAsync(reference, amount), ConfirmAsync(reference, amount));
        await ConfirmAsync(reference, amount);

        var sub = Assert.Single(await PaygSubsAsync(school.TenantId));
        Assert.Equal(320, sub.Limits![LimitKeys.Students]);
        var payment = await api.WithDbAsync(db => db.Payments.IgnoreQueryFilters().SingleAsync(p => p.ProviderRef == reference, Ct));
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
    });

    [Fact]
    public async Task Top_up_uses_the_running_periods_prices_and_keeps_its_end() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await PaidSchoolAsync("Payg Topup Academy");
        var before = Assert.Single(await PaygSubsAsync(school.TenantId));
        await SetStudentPriceAsync(80_000);
        try
        {
            var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/topup/checkout", Places(students: 10));
            Assert.Equal(500_000, amount);
            await ConfirmAsync(reference, amount);
        }
        finally { await SetStudentPriceAsync(50_000); }
        var after = Assert.Single(await PaygSubsAsync(school.TenantId));
        Assert.Equal(before.CurrentPeriodEnd, after.CurrentPeriodEnd);
        Assert.Equal(310, after.Limits![LimitKeys.Students]);
    });

    [Fact]
    public async Task Confirmation_uses_the_frozen_amount_and_places() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await new SchoolKit(api).SchoolAsync("Payg Frozen Academy");
        await SetTermEndAsync(school.TenantId, LagosToday().AddDays(60));
        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/checkout", Places(40, 2));
        await SetStudentPriceAsync(80_000);
        try { await ConfirmAsync(reference, amount); }
        finally { await SetStudentPriceAsync(50_000); }

        var sub = Assert.Single(await PaygSubsAsync(school.TenantId));
        Assert.Equal(50_000, sub.UnitPrices![PaygUnits.Students]);
        Assert.Equal(40, sub.Limits![LimitKeys.Students]);
        Assert.Equal(amount, sub.PriceMinor);
    });

    [Fact]
    public async Task Early_renewal_starts_when_the_running_period_ends() => await WithPaygOnAsync(api, Products.Care, async () =>
    {
        var clinic = await new CareKit(api).ClinicAsync("Payg Early Clinic");
        var first = await CheckoutAsync(clinic.Owner, "/api/billing/payg/checkout", Places(staff: 0, patients: 20));
        await ConfirmAsync(first.Reference, first.Amount);
        var second = await CheckoutAsync(clinic.Owner, "/api/billing/payg/checkout", Places(staff: 0, patients: 30));
        await ConfirmAsync(second.Reference, second.Amount);

        var subs = await PaygSubsAsync(clinic.TenantId);
        Assert.Equal(2, subs.Count);
        Assert.Equal(subs[0].CurrentPeriodEnd, subs[1].CurrentPeriodStart);
        Assert.All(subs, s => Assert.Equal(SubscriptionStatus.Active, s.Status));
        // The running period stays in force until it ends.
        var running = (await Json(await clinic.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("running");
        Assert.Equal(subs[0].Id, running.GetProperty("subscriptionId").GetGuid());
        Assert.Equal(20, running.GetProperty("paid").GetProperty(PaygUnits.Patients).GetInt64());
    });

    /// <summary>Moves a started payment's quoted period, as if it had been started that long ago.</summary>
    private Task ShiftQuotedPeriodAsync(string reference, TimeSpan by) => api.WithDbAsync(async db =>
    {
        var payment = await db.Payments.IgnoreQueryFilters().SingleAsync(p => p.ProviderRef == reference, Ct);
        var metadata = new Dictionary<string, string>(payment.Metadata);
        foreach (var key in new[] { PaygPayment.PeriodStartKey, PaygPayment.PeriodEndKey })
            metadata[key] = PaygPayment.Time(DateTimeOffset.Parse(metadata[key], System.Globalization.CultureInfo.InvariantCulture).Add(by));
        payment.Metadata = metadata;
        return await db.SaveChangesAsync(Ct);
    });

    [Fact]
    public async Task A_month_confirmed_late_still_runs_a_full_month() => await WithPaygOnAsync(api, Products.Care, async () =>
    {
        var clinic = await new CareKit(api).ClinicAsync("Payg Late Clinic");
        var (reference, amount) = await CheckoutAsync(clinic.Owner, "/api/billing/payg/checkout", Places(staff: 0, patients: 20));
        // Claimed by bank transfer six days ago; the admin confirms it today.
        await ShiftQuotedPeriodAsync(reference, TimeSpan.FromDays(-6));
        await ConfirmAsync(reference, amount);

        var sub = Assert.Single(await PaygSubsAsync(clinic.TenantId));
        Assert.True(sub.CurrentPeriodStart > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.True(sub.CurrentPeriodEnd - sub.CurrentPeriodStart >= TimeSpan.FromDays(28), $"{sub.CurrentPeriodStart} to {sub.CurrentPeriodEnd}");
    });

    [Fact]
    public async Task A_term_confirmed_late_still_ends_with_the_term() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await new SchoolKit(api).SchoolAsync("Payg Late Term Academy");
        var termEnd = LagosToday().AddDays(60);
        await SetTermEndAsync(school.TenantId, termEnd);
        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/checkout", Places(40, 2));
        await ShiftQuotedPeriodAsync(reference, TimeSpan.FromDays(-6));
        await ShiftQuotedEndToAsync(reference, new DateTimeOffset(termEnd.ToDateTime(new TimeOnly(23, 59, 59)), Lagos));
        await ConfirmAsync(reference, amount);

        var sub = Assert.Single(await PaygSubsAsync(school.TenantId));
        Assert.Equal(new DateTimeOffset(termEnd.ToDateTime(new TimeOnly(23, 59, 59)), Lagos), sub.CurrentPeriodEnd);
    });

    private Task ShiftQuotedEndToAsync(string reference, DateTimeOffset end) => api.WithDbAsync(async db =>
    {
        var payment = await db.Payments.IgnoreQueryFilters().SingleAsync(p => p.ProviderRef == reference, Ct);
        payment.Metadata = new Dictionary<string, string>(payment.Metadata) { [PaygPayment.PeriodEndKey] = PaygPayment.Time(end) };
        return await db.SaveChangesAsync(Ct);
    });

    [Fact]
    public async Task A_top_up_confirmed_after_its_period_ended_goes_to_the_running_period() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await PaidSchoolAsync("Payg Late Topup Academy");
        var (reference, amount) = await CheckoutAsync(school.Owner, "/api/billing/payg/topup/checkout", Places(students: 20));
        var old = Assert.Single(await PaygSubsAsync(school.TenantId));
        // The term ends before the top-up's transfer is confirmed, and the school pays for the next one.
        await api.WithDbAsync(async db =>
        {
            var s = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == old.Id, Ct);
            s.CurrentPeriodStart = DateTimeOffset.UtcNow.AddDays(-90);
            s.CurrentPeriodEnd = DateTimeOffset.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync(Ct);
        });
        var next = await CheckoutAsync(school.Owner, "/api/billing/payg/checkout", Places(300, 25));
        await ConfirmAsync(next.Reference, next.Amount);
        await ConfirmAsync(reference, amount);

        var subs = await PaygSubsAsync(school.TenantId);
        Assert.Equal(300, subs.Single(s => s.Id == old.Id).Limits![LimitKeys.Students]);
        Assert.Equal(320, subs.Single(s => s.Id != old.Id).Limits![LimitKeys.Students]);
    });

    [Fact]
    public async Task Renewal_settles_the_patient_overage() => await WithPaygOnAsync(api, Products.Care, async () =>
    {
        var kit = new CareKit(api);
        var clinic = await kit.ClinicAsync("Payg Overage Clinic");
        var patients = new List<Guid>();
        for (var i = 0; i < 3; i++) patients.Add((await kit.PatientAsync(clinic, $"Ov{i}")).GetProperty("id").GetGuid());
        var now = DateTimeOffset.UtcNow;
        var ended = await api.WithDbAsync(async db =>
        {
            var plan = await db.Plans.FirstAsync(p => p.Product == Products.Care && p.Code == PaygUnits.PlanCode, Ct);
            var sub = new Subscription
            {
                TenantId = clinic.TenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = now.AddDays(-40), CurrentPeriodEnd = now.AddDays(-10),
                PriceMinor = 1_000_000, Currency = "NGN", Limits = new() { [PaygUnits.Patients] = 1, [PaygUnits.Staff] = 1 },
                UnitPrices = new() { [PaygUnits.Patients] = 10_000, [PaygUnits.Staff] = 200_000 }, Features = [],
            };
            db.Subscriptions.Add(sub);
            foreach (var p in patients) db.Visits.Add(new Visit { TenantId = clinic.TenantId, PatientId = p, ArrivedAt = now.AddDays(-30) });
            await db.SaveChangesAsync(Ct);
            return sub.Id;
        });

        var quote = (await Json(await clinic.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("quote");
        Assert.Equal(20_000, quote.GetProperty("overageMinor").GetInt64());
        var (reference, amount) = await CheckoutAsync(clinic.Owner, "/api/billing/payg/checkout", Places(staff: 0, patients: 200));
        Assert.Equal(200 * 10_000 + 20_000, amount);
        Assert.Null((await PaygSubsAsync(clinic.TenantId)).Single(s => s.Id == ended).OverageSettledAt);

        await ConfirmAsync(reference, amount);
        Assert.NotNull((await PaygSubsAsync(clinic.TenantId)).Single(s => s.Id == ended).OverageSettledAt);
        var after = (await Json(await clinic.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("quote");
        Assert.Equal(0, after.GetProperty("overageMinor").GetInt64());
    });

    [Fact]
    public async Task Disabled_payg_and_demo_are_refused()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Payg Refused Academy");
        var off = await school.Owner.PostAsJsonAsync("/api/billing/payg/checkout", Places(10, 1), Ct);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);
        Assert.Contains("payg_off", await off.Content.ReadAsStringAsync(Ct));
        Assert.False((await Json(await school.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("enabled").GetBoolean());

        await WithPaygOnAsync(api, Products.School, async () =>
        {
            var fixedRoute = await school.Owner.PostAsJsonAsync("/api/billing/checkout", new { planCode = PaygUnits.PlanCode }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, fixedRoute.StatusCode);

            var noRunning = await school.Owner.PostAsJsonAsync("/api/billing/payg/topup/checkout", Places(students: 5), Ct);
            Assert.Equal(HttpStatusCode.Conflict, noRunning.StatusCode);

            var (staff, _) = await kit.StaffAsync(school, MemberRole.Staff, "Teacher");
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/billing/payg/checkout", Places(10, 1), Ct)).StatusCode);

            await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == school.TenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, true), Ct));
            var demo = await school.Owner.PostAsJsonAsync("/api/billing/payg/checkout", Places(10, 1), Ct);
            Assert.Equal(HttpStatusCode.Conflict, demo.StatusCode);
            Assert.Contains("demo_business", await demo.Content.ReadAsStringAsync(Ct));
        });

        var shop = (await api.SignupAsync("PaygNotForShops")).Client;
        Assert.Equal(HttpStatusCode.BadRequest, (await shop.PostAsJsonAsync("/api/billing/payg/checkout", Places(1, 1), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_top_up_needs_extra_places() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await PaidSchoolAsync("Payg Empty Topup", students: 5, staff: 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await school.Owner.PostAsJsonAsync("/api/billing/payg/topup/checkout", Places(0, 0), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await school.Owner.PostAsJsonAsync("/api/billing/payg/topup/checkout", Places(-3, 5), Ct)).StatusCode);
    });

    [Fact]
    public async Task Bank_transfer_confirmed_by_admin_raises_places() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await new SchoolKit(api).SchoolAsync("Payg Transfer Academy");
        await SetTermEndAsync(school.TenantId, LagosToday().AddDays(60));
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        await api.SetPaymentSettingsAsync(false);
        try
        {
            var claim = await Json(await school.Owner.PostAsJsonAsync("/api/billing/payg/transfer", Places(30, 3), Ct));
            Assert.Equal(30 * 50_000 + 3 * 200_000, claim.GetProperty("amountMinor").GetInt64());
            var id = await api.WithDbAsync(db => db.Payments.IgnoreQueryFilters().Where(p => p.ProviderRef == claim.GetProperty("reference").GetString()).Select(p => p.Id).SingleAsync(Ct));
            await Json(await finance.PostAsync($"/api/platform/transfers/{id}/confirm", null, Ct));
            Assert.Equal(30, Assert.Single(await PaygSubsAsync(school.TenantId)).Limits![LimitKeys.Students]);

            var topup = await Json(await school.Owner.PostAsJsonAsync("/api/billing/payg/topup/transfer", Places(students: 5), Ct));
            Assert.Equal(5 * 50_000, topup.GetProperty("amountMinor").GetInt64());
            var topupId = await api.WithDbAsync(db => db.Payments.IgnoreQueryFilters().Where(p => p.ProviderRef == topup.GetProperty("reference").GetString()).Select(p => p.Id).SingleAsync(Ct));
            await Json(await finance.PostAsync($"/api/platform/transfers/{topupId}/confirm", null, Ct));
            Assert.Equal(35, Assert.Single(await PaygSubsAsync(school.TenantId)).Limits![LimitKeys.Students]);
        }
        finally { await api.ResetPaymentSettingsAsync(); }
    });

    [Fact]
    public async Task Payg_period_gets_the_usual_reminders_and_falls_back_to_free() => await WithPaygOnAsync(api, Products.School, async () =>
    {
        var school = await PaidSchoolAsync("Payg Reminder Academy", students: 5, staff: 1);
        var sub = Assert.Single(await PaygSubsAsync(school.TenantId));
        var now = DateTimeOffset.UtcNow;
        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.Id == sub.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentPeriodEnd, now.AddDays(6.5)), Ct));
        await api.Services.GetRequiredService<PlanReminderJobs>().RunOnceAsync(now, Ct);
        var reminder = await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.TenantId == school.TenantId && n.TemplateKey == "plan.ending").ToListAsync(Ct));
        Assert.Single(reminder);

        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.Id == sub.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentPeriodEnd, now.AddMinutes(-1)), Ct));
        var billing = await Json(await school.Owner.GetAsync("/api/billing", Ct));
        Assert.Equal("free", billing.GetProperty("currentPlan").GetProperty("code").GetString());
    });
}
