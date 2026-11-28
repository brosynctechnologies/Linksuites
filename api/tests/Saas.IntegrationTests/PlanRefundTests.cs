using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 admin console: Finance refunds a plan payment, in full or in part, through the provider that took it (Paystack, OPay) or by
/// hand (bank transfer). Once only; an unclear provider answer leaves the refund pending for the re-check; the plan ends now or is
/// shortened pro-rata; the owner is emailed and the refund is audited.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class PlanRefundTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const long ProPrice = 300_000;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private async Task<HttpClient> FinanceAsync() => (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance)).Client;

    /// <summary>An OrderLink business that paid for Pro (300,000 kobo, one month) with Paystack.</summary>
    private async Task<(HttpClient Owner, Guid TenantId, Guid PaymentId, string Reference)> PaystackProAsync(string name)
    {
        var (owner, auth) = await api.SignupAsync(name);
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var reference = (await Json(await owner.PostAsJsonAsync("/api/billing/checkout", new { planCode = "pro" }, Ct)))
            .GetProperty("authorizationUrl").GetString()!.Split('/').Last();
        api.Gateway.Charges[reference] = new VerifiedCharge(reference, ProPrice, "NGN", DateTimeOffset.UtcNow);
        await Json(await owner.PostAsJsonAsync("/api/billing/verify", new { reference }, Ct));
        return (owner, tenantId, await PaymentIdAsync(reference), reference);
    }

    private Task<Guid> PaymentIdAsync(string reference) => api.WithDbAsync(db =>
        db.Payments.IgnoreQueryFilters().Where(p => p.ProviderRef == reference).Select(p => p.Id).SingleAsync(Ct));

    private Task<Payment> PaymentAsync(Guid id) =>
        api.WithDbAsync(db => db.Payments.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id, Ct));

    private Task<Subscription> SubscriptionAsync(Guid tenantId) => api.WithDbAsync(db =>
        db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Where(s => s.TenantId == tenantId).OrderByDescending(s => s.CreatedAt).FirstAsync(Ct));

    private static async Task<string> PlanAsync(HttpClient owner) =>
        (await Json(await owner.GetAsync("/api/billing", Ct))).GetProperty("currentPlan").GetProperty("code").GetString()!;

    private static Task<HttpResponseMessage> RefundAsync(HttpClient admin, Guid paymentId, object body) =>
        admin.PostAsJsonAsync($"/api/platform/payments/{paymentId}/refund", body, Ct);

    private const string Reason = "The business was charged twice by mistake.";

    [Fact]
    public async Task Full_paystack_refund_ending_now_returns_the_money_ends_the_plan_emails_the_owner_and_is_audited()
    {
        var (owner, tenantId, paymentId, reference) = await PaystackProAsync("RefundFull");
        var finance = await FinanceAsync();
        Assert.Equal("pro", await PlanAsync(owner));

        var result = await Json(await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" }));

        Assert.Equal(("Refunded", ProPrice, false, "ended"), (result.GetProperty("status").GetString(), result.GetProperty("refundedMinor").GetInt64(),
            result.GetProperty("refundPending").GetBoolean(), result.GetProperty("planOutcome").GetString()));
        Assert.Contains((reference, ProPrice), api.Gateway.Refunds);
        var payment = await PaymentAsync(paymentId);
        Assert.Equal((PaymentStatus.Refunded, ProPrice, Reason, 1), (payment.Status, payment.RefundedMinor, payment.RefundReason, payment.RefundAttempts));
        Assert.Null(payment.RefundPendingSince);
        Assert.Equal("free", await PlanAsync(owner));
        Assert.Equal(SubscriptionStatus.Cancelled, (await SubscriptionAsync(tenantId)).Status);

        var email = await api.WithDbAsync(db => db.Notifications.SingleAsync(n => n.TemplateKey == "plan.refunded" && n.TenantId == tenantId, Ct));
        Assert.Equal(Reason, email.Payload["reason"]);
        Assert.Equal("true", email.Payload["ended"]);
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "plan.refund" && a.EntityId == paymentId.ToString() && a.TenantId == tenantId, Ct)));

        // The payments list shows it refunded, nothing collected.
        var list = await Json(await finance.GetAsync($"/api/platform/payments?status=Refunded&pageSize=100", Ct));
        var row = list.GetProperty("items").EnumerateArray().First(r => r.GetProperty("id").GetGuid() == paymentId);
        Assert.Equal((ProPrice, 0L), (row.GetProperty("refundedMinor").GetInt64(), row.GetProperty("collectedMinor").GetInt64()));
    }

    [Fact]
    public async Task Partial_refund_shortens_the_period_pro_rata_and_updates_the_snapshot()
    {
        var (owner, tenantId, paymentId, reference) = await PaystackProAsync("RefundPart");
        var finance = await FinanceAsync();
        var before = await SubscriptionAsync(tenantId);

        var result = await Json(await RefundAsync(finance, paymentId, new { reason = Reason, plan = "prorate", amountMinor = 100_000 }));

        Assert.Equal("shortened", result.GetProperty("planOutcome").GetString());
        Assert.Contains((reference, 100_000L), api.Gateway.Refunds);
        var after = await SubscriptionAsync(tenantId);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(SubscriptionStatus.Active, after.Status);
        // A third of the paid month is taken off the end.
        var month = before.CurrentPeriodEnd!.Value - before.CurrentPeriodStart;
        Assert.InRange((before.CurrentPeriodEnd.Value - after.CurrentPeriodEnd!.Value).TotalHours, month.TotalHours / 3 - 1, month.TotalHours / 3 + 1);
        Assert.Equal(200_000L, after.PriceMinor); // what the period is now paid with
        Assert.Equal("pro", await PlanAsync(owner));

        var list = await Json(await finance.GetAsync($"/api/platform/payments?status=Refunded&pageSize=100", Ct));
        var row = list.GetProperty("items").EnumerateArray().First(r => r.GetProperty("id").GetGuid() == paymentId);
        Assert.Equal((100_000L, 200_000L), (row.GetProperty("refundedMinor").GetInt64(), row.GetProperty("collectedMinor").GetInt64()));
        var email = await api.WithDbAsync(db => db.Notifications.SingleAsync(n => n.TemplateKey == "plan.refunded" && n.TenantId == tenantId, Ct));
        Assert.Equal("false", email.Payload["ended"]);
        Assert.True(email.Payload.ContainsKey("until"));
    }

    [Fact]
    public async Task A_refund_is_once_only_even_when_two_arrive_together()
    {
        var (_, _, paymentId, reference) = await PaystackProAsync("RefundTwice");
        var finance = await FinanceAsync();
        api.Gateway.RefundDelay = TimeSpan.FromMilliseconds(300);
        try
        {
            var both = await Task.WhenAll(RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" }),
                RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" }));
            Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
            Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        }
        finally { api.Gateway.RefundDelay = TimeSpan.Zero; }
        lock (api.Gateway.Refunds) Assert.Single(api.Gateway.Refunds, r => r.Reference == reference);

        var again = await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end", amountMinor = 1000 });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task An_unclear_provider_answer_leaves_the_refund_pending_until_the_recheck_confirms_it()
    {
        var (owner, _, paymentId, reference) = await PaystackProAsync("RefundUnclear");
        var finance = await FinanceAsync();
        api.Gateway.RefundTimesOut[reference] = true;

        var result = await Json(await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" }));

        Assert.True(result.GetProperty("refundPending").GetBoolean());
        var payment = await PaymentAsync(paymentId);
        Assert.Equal(PaymentStatus.Refunded, payment.Status); // never put back: the money may have gone
        Assert.NotNull(payment.RefundPendingSince);
        Assert.Equal("free", await PlanAsync(owner));
        var list = await Json(await finance.GetAsync($"/api/platform/payments?status=Refunded&pageSize=100", Ct));
        Assert.True(list.GetProperty("items").EnumerateArray().First(r => r.GetProperty("id").GetGuid() == paymentId).GetProperty("refundPending").GetBoolean());

        // The re-check asks Paystack, which has the refund: settled.
        await api.ExpireStatusCooldownAsync(reference);
        using (var scope = api.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SalesPaymentJobs>().RunOnceAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Null((await PaymentAsync(paymentId)).RefundPendingSince);
    }

    [Fact]
    public async Task A_plan_change_that_fails_after_the_money_went_back_is_audited_and_finance_is_told()
    {
        var (owner, tenantId, paymentId, reference) = await PaystackProAsync("RefundPlanFails");
        var finance = await FinanceAsync();
        var subscriptionId = (await SubscriptionAsync(tenantId)).Id;
        // The plan change fails (here: the database refuses to touch this subscription) after the provider took the refund.
        var trigger = "t_" + Guid.NewGuid().ToString("N")[..12];
        await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            $"CREATE FUNCTION {trigger}() RETURNS trigger AS $$ BEGIN IF OLD.id = '{subscriptionId}' THEN RAISE EXCEPTION 'plan store down'; END IF; " +
            $"RETURN NEW; END $$ LANGUAGE plpgsql; CREATE TRIGGER {trigger} BEFORE UPDATE ON subscriptions FOR EACH ROW EXECUTE FUNCTION {trigger}();", Ct));
        try
        {
            var response = await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" });

            var result = await Json(response); // not a 500: the refund stands
            Assert.Equal(("Refunded", ProPrice, "failed"), (result.GetProperty("status").GetString(), result.GetProperty("refundedMinor").GetInt64(),
                result.GetProperty("planOutcome").GetString()));
            Assert.Contains((reference, ProPrice), api.Gateway.Refunds);
            Assert.Equal(PaymentStatus.Refunded, (await PaymentAsync(paymentId)).Status);
            Assert.Equal(SubscriptionStatus.Active, (await SubscriptionAsync(tenantId)).Status); // unchanged: Finance does it by hand
            var audit = await api.WithDbAsync(db => db.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.Action == "plan.refund" && a.EntityId == paymentId.ToString(), Ct));
            Assert.Equal(tenantId, audit.TenantId);
            Assert.Equal("failed", JsonDocument.Parse(audit.AfterJson!).RootElement.GetProperty("outcome").GetString());
            var alerts = await api.WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.TemplateKey == "plan.refund_plan_failed").ToListAsync(Ct));
            Assert.Contains(alerts, n => n.Payload["reference"] == reference);
        }
        finally
        {
            await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync($"DROP TRIGGER {trigger} ON subscriptions; DROP FUNCTION {trigger}();", Ct));
        }
        Assert.Equal("pro", await PlanAsync(owner));
    }

    [Fact]
    public async Task A_refused_refund_changes_nothing_and_can_be_tried_again()
    {
        var (owner, tenantId, paymentId, reference) = await PaystackProAsync("RefundRefused");
        var finance = await FinanceAsync();
        api.Gateway.RefundRefused[reference] = "Transaction has been fully reversed";

        var refused = await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        var payment = await PaymentAsync(paymentId);
        Assert.Equal((PaymentStatus.Succeeded, 0L), (payment.Status, payment.RefundedMinor));
        Assert.Equal("pro", await PlanAsync(owner));
        Assert.False(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "plan.refunded" && n.TenantId == tenantId, Ct)));

        api.Gateway.RefundRefused.TryRemove(reference, out _);
        await Json(await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" }));
        Assert.Equal(2, (await PaymentAsync(paymentId)).RefundAttempts); // a new attempt, so a new refund at the provider
    }

    [Fact]
    public async Task Opay_plan_payment_is_refunded_through_opay()
    {
        var (signedIn, auth) = await api.SignupAsync("RefundOpay");
        var owner = ApiFixture.On(api.OpayHost, signedIn);
        var reference = (await Json(await owner.PostAsJsonAsync("/api/billing/checkout", new { planCode = "pro" }, Ct)))
            .GetProperty("authorizationUrl").GetString()!.Split('/').Last();
        api.Opay.Pay(reference);
        await Json(await owner.PostAsJsonAsync("/api/billing/verify", new { reference }, Ct));
        var paymentId = await PaymentIdAsync(reference);
        Assert.Equal("opay", (await PaymentAsync(paymentId)).Provider);

        await Json(await RefundAsync(await FinanceAsync(), paymentId, new { reason = Reason, plan = "prorate", amountMinor = 150_000 }));

        var refund = api.Opay.Refunds[$"{reference}_rf"];
        Assert.Equal((reference, 150_000L), (refund.OriginalReference, refund.Total));
        Assert.Equal(PaymentStatus.Refunded, (await PaymentAsync(paymentId)).Status);
    }

    [Fact]
    public async Task Bank_transfer_payment_is_refunded_by_hand_with_a_note_and_no_provider_call()
    {
        var (owner, auth) = await api.SignupAsync("RefundTransfer");
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var finance = await FinanceAsync();
        await api.SetPaymentSettingsAsync(false);
        Guid paymentId;
        try
        {
            var reference = (await Json(await owner.PostAsJsonAsync("/api/billing/transfer", new { planCode = "pro" }, Ct))).GetProperty("reference").GetString()!;
            paymentId = await PaymentIdAsync(reference);
            await Json(await finance.PostAsync($"/api/platform/transfers/{paymentId}/confirm", null, Ct));
        }
        finally { await api.ResetPaymentSettingsAsync(); }
        var gatewayRefunds = api.Gateway.Refunds.Count;

        var noNote = await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end" });
        Assert.Equal(HttpStatusCode.BadRequest, noNote.StatusCode);
        Assert.Contains("note", await noNote.Content.ReadAsStringAsync(Ct));

        const string note = "Sent back from the company account, transfer ref TRF-2211.";
        var result = await Json(await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end", note }));

        Assert.False(result.GetProperty("refundPending").GetBoolean());
        Assert.Equal(gatewayRefunds, api.Gateway.Refunds.Count);
        var payment = await PaymentAsync(paymentId);
        Assert.Equal((PaymentStatus.Refunded, ProPrice, note), (payment.Status, payment.RefundedMinor, payment.RefundNote));
        Assert.Equal("free", await PlanAsync(owner));
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "plan.refunded" && n.TenantId == tenantId, Ct)));
    }

    [Fact]
    public async Task Refunds_are_checked_and_only_finance_may_send_them()
    {
        var (_, _, paymentId, _) = await PaystackProAsync("RefundRules");
        var finance = await FinanceAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await RefundAsync(finance, paymentId, new { reason = "short", plan = "end" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefundAsync(finance, paymentId, new { reason = Reason, plan = "sometime" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end", amountMinor = ProPrice + 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefundAsync(finance, paymentId, new { reason = Reason, plan = "end", amountMinor = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RefundAsync(finance, Guid.NewGuid(), new { reason = Reason, plan = "end" })).StatusCode);
        var support = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support)).Client;
        Assert.Equal(HttpStatusCode.Forbidden, (await RefundAsync(support, paymentId, new { reason = Reason, plan = "end" })).StatusCode);
        Assert.Equal(PaymentStatus.Succeeded, (await PaymentAsync(paymentId)).Status);

        // An unpaid checkout can't be refunded.
        var (owner, _) = await api.SignupAsync("RefundUnpaid");
        var pending = (await Json(await owner.PostAsJsonAsync("/api/billing/checkout", new { planCode = "pro" }, Ct)))
            .GetProperty("authorizationUrl").GetString()!.Split('/').Last();
        Assert.Equal(HttpStatusCode.Conflict, (await RefundAsync(finance, await PaymentIdAsync(pending), new { reason = Reason, plan = "end" })).StatusCode);
    }
}
