using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Sms;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Stands in for Termii: records each text; numbers in <see cref="Fail"/> are refused (permanently or not).</summary>
public sealed class FakeSmsSender : ISmsSender
{
    public string Name => "FakeSms";
    public ConcurrentQueue<(string To, string Text)> Sent { get; } = new();
    public ConcurrentDictionary<string, bool> Fail { get; } = new();

    public async Task<SmsSendResult> SendAsync(string to, string text, CancellationToken ct)
    {
        await Task.Yield();
        if (Fail.TryGetValue(to, out var permanent)) throw new SmsSendException("Refused by the fake", permanent);
        Sent.Enqueue((to, text));
        return new SmsSendResult(Guid.NewGuid().ToString("N"));
    }

    public Task<SmsProviderBalance?> BalanceAsync(CancellationToken ct) => Task.FromResult<SmsProviderBalance?>(new SmsProviderBalance(1234.5m, "NGN"));
}

[Collection(nameof(ApiCollection))]
public sealed partial class SmsTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly FakeSmsSender Sender = new();
    private static WebApplicationFactory<Program>? host;

    /// <summary>The same API and database with SMS switched on (the suite's own host has it off) and the fake sender.</summary>
    private WebApplicationFactory<Program> Host => host ??= api.WithWebHostBuilder(b =>
    {
        b.UseSetting("Sms:Enabled", "true");
        b.UseSetting("Sms:Provider", "Log");
        b.UseSetting("Sms:PriceMinor", "500");
        b.UseSetting("Jobs:SmsEnabled", "false"); // tests run the delivery by hand
        b.ConfigureTestServices(s => s.AddSingleton<ISmsSender>(Sender));
    });

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    private static Guid TenantId(JsonElement auth) => auth.GetProperty("tenant").GetProperty("id").GetGuid();

    private async Task<(HttpClient Client, Guid TenantId, string Slug)> SellerAsync(string name)
    {
        var (seller, auth) = await api.SignupAsync(name);
        return (ApiFixture.On(Host, seller), TenantId(auth), auth.GetProperty("tenant").GetProperty("slug").GetString()!);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Host.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<long?> CreditAsync(Guid tenantId, long amount) =>
        InScopeAsync(sp => sp.GetRequiredService<SmsCredit>().MoveAsync(tenantId, amount, SmsLedgerKind.TopUp, Ct, note: "test"));

    private Task<long> BalanceAsync(Guid tenantId) =>
        api.WithDbAsync(db => db.SmsAccounts.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).Select(a => a.BalanceMinor).SingleAsync(Ct));

    private Task<List<SmsMessage>> MessagesAsync(Guid tenantId) =>
        api.WithDbAsync(db => db.SmsMessages.AsNoTracking().Where(m => m.TenantId == tenantId).OrderBy(m => m.CreatedAt).ToListAsync(Ct));

    private Task<int> RunAsync(DateTimeOffset now) => InScopeAsync(sp => sp.GetRequiredService<SmsDelivery>().RunOnceAsync(now, Ct));

    /// <summary>The next 12:00 Lagos from now: daytime, after any quiet-hours wait, before a 24-hour expiry.</summary>
    private static DateTimeOffset NextNoon()
    {
        var lagos = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(1));
        var noon = new DateTimeOffset(lagos.Date.AddHours(12), TimeSpan.FromHours(1));
        return noon > DateTimeOffset.UtcNow ? noon : noon.AddDays(1);
    }

    /// <summary>
    /// Adds texts straight to the queue (due now, any hour allowed by <paramref name="urgent"/>). Business texts are order updates, and the
    /// business's order-update switch is turned on first (the delivery checks it again).
    /// </summary>
    private Task<List<Guid>> QueueRawAsync(Guid? tenantId, int count, string to = "2348030000001", bool urgent = false, DateTimeOffset? nextAt = null) =>
        api.WithDbAsync(async db =>
        {
            if (tenantId is { } owner)
                await db.SmsAccounts.IgnoreQueryFilters().Where(a => a.TenantId == owner).ExecuteUpdateAsync(u => u.SetProperty(a => a.OrderUpdates, true), Ct);
            var ids = new List<Guid>();
            for (var i = 0; i < count; i++)
            {
                var m = new SmsMessage
                {
                    TenantId = tenantId, Type = tenantId is null ? SmsType.SignInCode : SmsType.OrderUpdate, To = to, Text = $"Test text {i}", Pages = 1,
                    CostMinor = 500, Urgent = urgent, NextAttemptAt = (nextAt ?? DateTimeOffset.UtcNow.AddMinutes(-1)).ToUniversalTime(), ExpiresAt = DateTimeOffset.UtcNow.AddDays(3),
                };
                db.SmsMessages.Add(m);
                ids.Add(m.Id);
            }
            await db.SaveChangesAsync(Ct);
            return ids;
        });

    [Fact]
    public async Task Business_sees_its_page_and_switches_only_its_products_texts()
    {
        var s = await SellerAsync("SmsPage");
        var page = await Json(await s.Client.GetAsync("/api/sms", Ct));
        Assert.True(page.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, page.GetProperty("balanceMinor").GetInt64());
        Assert.Equal(500, page.GetProperty("priceMinor").GetInt64());
        var type = Assert.Single(page.GetProperty("types").EnumerateArray());
        Assert.Equal("OrderUpdate", type.GetProperty("type").GetString());
        Assert.False(type.GetProperty("enabled").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutAsJsonAsync("/api/sms/settings", new { enabledTypes = new[] { "AbsenceAlert" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PutAsJsonAsync("/api/sms/settings", new { }, Ct)).StatusCode);
        var saved = await Json(await s.Client.PutAsJsonAsync("/api/sms/settings", new { enabledTypes = new[] { "OrderUpdate" } }, Ct));
        Assert.True(saved.GetProperty("types")[0].GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Order_update_is_texted_only_when_switched_on_and_charged_when_sent()
    {
        var s = await SellerAsync("SmsOrders");
        var rice = await Json(await s.Client.PostAsJsonAsync("/api/products", new { name = "Rice", priceMinor = 1_000 }, Ct));
        var order = await Json(await Host.CreateClient().PostAsJsonAsync($"/api/public/stores/{s.Slug}/orders", new
        {
            items = new[] { new { productId = rice.GetProperty("id").GetGuid(), quantity = 1 } },
            fulfilment = "Pickup", customerName = "Bola", phone = "0803 555 0101",
        }, Ct));
        var orderId = (await Json(await s.Client.GetAsync("/api/orders", Ct))).GetProperty("items")[0].GetProperty("id").GetGuid();
        await CreditAsync(s.TenantId, 10_000);

        // Switched off: no text.
        (await s.Client.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "Confirmed" }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await MessagesAsync(s.TenantId));

        (await s.Client.PutAsJsonAsync("/api/sms/settings", new { enabledTypes = new[] { "OrderUpdate" } }, Ct)).EnsureSuccessStatusCode();
        (await s.Client.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = "Delivered" }, Ct)).EnsureSuccessStatusCode();
        var queued = Assert.Single(await MessagesAsync(s.TenantId));
        Assert.Equal("2348035550101", queued.To);
        Assert.Contains($"your order #{order.GetProperty("number").GetInt64()} has been delivered", queued.Text);
        Assert.Equal(SmsStatus.Queued, queued.Status);
        Assert.Equal(1, queued.Pages);
        Assert.True(queued.Text.Length <= 160);
        Assert.Equal(10_000, await BalanceAsync(s.TenantId)); // charged only when sent

        await RunAsync(NextNoon());
        var sent = Assert.Single(await MessagesAsync(s.TenantId));
        Assert.Equal(SmsStatus.Sent, sent.Status);
        Assert.Equal(500, sent.ChargedMinor);
        Assert.Contains(Sender.Sent, x => x.To == "2348035550101" && x.Text == sent.Text);
        Assert.Equal(9_500, await BalanceAsync(s.TenantId));

        var page = await Json(await s.Client.GetAsync("/api/sms", Ct));
        Assert.Equal("Sent", page.GetProperty("recent")[0].GetProperty("status").GetString());
        Assert.Contains(page.GetProperty("ledger").EnumerateArray(), l => l.GetProperty("kind").GetString() == "Send" && l.GetProperty("amountMinor").GetInt64() == -500);
    }

    [Fact]
    public async Task Outbox_refuses_without_credit_or_without_the_switch()
    {
        var s = await SellerAsync("SmsOutbox");
        Task<bool> QueueAsync() => InScopeAsync(async sp =>
        {
            var queued = await sp.GetRequiredService<SmsOutbox>().AbsenceAlertAsync(s.TenantId, "08030000002", "Ada", "Test School", "today", Ct);
            await sp.GetRequiredService<Saas.Infrastructure.Persistence.AppDbContext>().SaveChangesAsync(Ct);
            return queued;
        });
        // AbsenceAlert isn't an OrderLink text, so it is never on for this business, credit or not.
        await CreditAsync(s.TenantId, 5_000);
        Assert.False(await QueueAsync());
        await api.WithDbAsync(db => db.SmsAccounts.IgnoreQueryFilters().Where(a => a.TenantId == s.TenantId)
            .ExecuteUpdateAsync(x => x.SetProperty(a => a.AbsenceAlerts, true), Ct));
        Assert.True(await QueueAsync());
        // No credit left: refused at queue time (the email or WhatsApp link is the fallback).
        await InScopeAsync(sp => sp.GetRequiredService<SmsCredit>().MoveAsync(s.TenantId, -5_000, SmsLedgerKind.Adjustment, Ct));
        Assert.False(await QueueAsync());
        Assert.Single(await MessagesAsync(s.TenantId));
    }

    [Fact]
    public async Task Concurrent_debits_never_take_credit_below_zero()
    {
        var s = await SellerAsync("SmsRace");
        await CreditAsync(s.TenantId, 2_000);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            InScopeAsync(sp => sp.GetRequiredService<SmsCredit>().MoveAsync(s.TenantId, -500, SmsLedgerKind.Send, Ct)), Ct)));
        Assert.Equal(4, results.Count(r => r is not null));
        Assert.Equal(0, await BalanceAsync(s.TenantId));
        var sends = await api.WithDbAsync(db => db.SmsLedger.IgnoreQueryFilters().Where(l => l.TenantId == s.TenantId && l.Kind == SmsLedgerKind.Send)
            .Select(l => l.BalanceAfterMinor).ToListAsync(Ct));
        Assert.Equal([0L, 500L, 1_000L, 1_500L], sends.Order());
    }

    [Fact]
    public async Task Delivery_refuses_texts_once_the_credit_runs_out_and_warns_the_owner_once()
    {
        var s = await SellerAsync("SmsEmpty");
        await CreditAsync(s.TenantId, 1_000);
        await QueueRawAsync(s.TenantId, 3);
        await RunAsync(NextNoon());
        var messages = await MessagesAsync(s.TenantId);
        Assert.Equal(2, messages.Count(m => m.Status == SmsStatus.Sent));
        var refused = Assert.Single(messages, m => m.Status == SmsStatus.Refused);
        Assert.Equal(SmsDelivery.NoCredit, refused.Error);
        Assert.Equal(0, refused.ChargedMinor);
        Assert.Equal(0, await BalanceAsync(s.TenantId));
        var alerts = await api.WithDbAsync(db => db.Notifications.CountAsync(n => n.TenantId == s.TenantId && n.TemplateKey == "sms.low_balance", Ct));
        Assert.Equal(1, alerts);
    }

    [Fact]
    public async Task Queued_texts_are_refused_uncharged_when_the_switch_went_off_or_the_business_is_not_active()
    {
        var off = await SellerAsync("SmsSwitchedOff");
        var suspended = await SellerAsync("SmsSuspended");
        var on = await SellerAsync("SmsStillOn");
        foreach (var s in new[] { off, suspended, on }) await CreditAsync(s.TenantId, 5_000);
        // Queued while order updates were on; then one owner switched them off and another business was suspended.
        await QueueRawAsync(off.TenantId, 1);
        (await off.Client.PutAsJsonAsync("/api/sms/settings", new { enabledTypes = Array.Empty<string>() }, Ct)).EnsureSuccessStatusCode();
        await QueueRawAsync(suspended.TenantId, 1);
        await QueueRawAsync(on.TenantId, 1);
        await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == suspended.TenantId).ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, TenantStatus.Suspended), Ct));

        await RunAsync(NextNoon());

        foreach (var s in new[] { off, suspended })
        {
            var refused = Assert.Single(await MessagesAsync(s.TenantId));
            Assert.Equal(SmsStatus.Refused, refused.Status);
            Assert.Equal(0, refused.ChargedMinor);
            Assert.Equal(5_000, await BalanceAsync(s.TenantId));
        }
        Assert.Equal(SmsStatus.Sent, Assert.Single(await MessagesAsync(on.TenantId)).Status);
        Assert.Equal(4_500, await BalanceAsync(on.TenantId));
    }

    [Fact]
    public async Task Two_delivery_runs_at_once_send_and_charge_each_text_once()
    {
        var s = await SellerAsync("SmsTwice");
        await CreditAsync(s.TenantId, 100_000);
        var to = "234803" + Random.Shared.Next(1_000_000, 9_999_999);
        await QueueRawAsync(s.TenantId, 10, to);
        var now = NextNoon();
        await Task.WhenAll(Task.Run(() => RunAsync(now), Ct), Task.Run(() => RunAsync(now), Ct));
        Assert.Equal(10, Sender.Sent.Count(x => x.To == to));
        Assert.All(await MessagesAsync(s.TenantId), m => Assert.Equal(SmsStatus.Sent, m.Status));
        Assert.Equal(95_000, await BalanceAsync(s.TenantId));
    }

    [Fact]
    public async Task Quiet_hours_hold_business_texts_but_not_sign_in_codes()
    {
        var s = await SellerAsync("SmsQuiet");
        await CreditAsync(s.TenantId, 10_000);
        var night = NextNoon().AddHours(11); // 23:00 Lagos
        var business = (await QueueRawAsync(s.TenantId, 1, nextAt: night.AddHours(-1)))[0];
        var code = (await QueueRawAsync(null, 1, urgent: true, nextAt: night.AddHours(-1)))[0];
        await RunAsync(night);
        var rows = await api.WithDbAsync(db => db.SmsMessages.AsNoTracking().Where(m => m.Id == business || m.Id == code).ToDictionaryAsync(m => m.Id, Ct));
        Assert.Equal(SmsStatus.Queued, rows[business].Status);
        Assert.Equal(SmsStatus.Sent, rows[code].Status);
        Assert.Equal(0, rows[code].ChargedMinor); // the platform pays for sign-in codes
        Assert.Equal(10_000, await BalanceAsync(s.TenantId));

        await RunAsync(night.AddHours(8).AddMinutes(30)); // 07:30 Lagos
        Assert.Equal(SmsStatus.Sent, (await api.WithDbAsync(db => db.SmsMessages.AsNoTracking().SingleAsync(m => m.Id == business, Ct))).Status);
    }

    [Fact]
    public async Task Failures_are_retried_and_a_text_that_never_goes_is_refunded()
    {
        var s = await SellerAsync("SmsFail");
        await CreditAsync(s.TenantId, 10_000);
        var bad = "234809" + Random.Shared.Next(1_000_000, 9_999_999);
        var flaky = "234807" + Random.Shared.Next(1_000_000, 9_999_999);
        Sender.Fail[bad] = true;
        Sender.Fail[flaky] = false;
        var badId = (await QueueRawAsync(s.TenantId, 1, bad))[0];
        var flakyId = (await QueueRawAsync(s.TenantId, 1, flaky))[0];
        var now = NextNoon();
        await RunAsync(now);

        var rows = await api.WithDbAsync(db => db.SmsMessages.AsNoTracking().Where(m => m.TenantId == s.TenantId).ToDictionaryAsync(m => m.Id, Ct));
        Assert.Equal(SmsStatus.Failed, rows[badId].Status);
        Assert.Equal(0, rows[badId].ChargedMinor);
        Assert.Equal(SmsStatus.Queued, rows[flakyId].Status);
        Assert.Equal(500, rows[flakyId].ChargedMinor);
        Assert.Equal(now.AddMinutes(1), rows[flakyId].NextAttemptAt);
        Assert.Equal(9_500, await BalanceAsync(s.TenantId)); // the bad number's 500 came back

        Sender.Fail.TryRemove(flaky, out _);
        await RunAsync(now.AddMinutes(2));
        Assert.Equal(SmsStatus.Sent, (await api.WithDbAsync(db => db.SmsMessages.AsNoTracking().SingleAsync(m => m.Id == flakyId, Ct))).Status);
        Assert.Equal(9_500, await BalanceAsync(s.TenantId)); // charged once across both attempts
        var kinds = await api.WithDbAsync(db => db.SmsLedger.IgnoreQueryFilters().Where(l => l.TenantId == s.TenantId).Select(l => l.Kind).ToListAsync(Ct));
        Assert.Equal(2, kinds.Count(k => k == SmsLedgerKind.Send));
        Assert.Equal(1, kinds.Count(k => k == SmsLedgerKind.Refund));
    }

    [GeneratedRegex(@"\b(\d{6})\b")]
    private static partial Regex Code();

    [Fact]
    public async Task Sign_in_code_by_sms_goes_to_the_phone_on_file_and_signs_in()
    {
        var (_, auth) = await api.SignupAsync("SmsCode");
        var email = auth.GetProperty("user").GetProperty("email").GetString()!;
        var userId = auth.GetProperty("user").GetProperty("id").GetGuid();
        var client = Host.CreateClient();

        // No phone on the account: nothing is sent, and the answer is the same.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/otp/sms", new { email }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/otp/sms", new { email = "nobody-" + Guid.NewGuid() + "@example.com" }, Ct)).StatusCode);
        Task<List<SmsMessage>> CodesAsync() => api.WithDbAsync(db => db.SmsMessages.AsNoTracking().Where(m => m.UserId == userId).ToListAsync(Ct));
        Assert.Empty(await CodesAsync());

        await api.WithDbAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(x => x.SetProperty(u => u.PhoneNumber, "08031110000"), Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/otp/sms", new { email, product = "whatsapp-orders" }, Ct)).StatusCode);
        var text = Assert.Single(await CodesAsync());
        Assert.Equal(SmsType.SignInCode, text.Type);
        Assert.Null(text.TenantId);
        Assert.True(text.Urgent);
        Assert.Equal("2348031110000", text.To);
        Assert.StartsWith("Your OrderLink sign-in code is", text.Text);
        // Off on the suite's own host: nothing.
        Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsJsonAsync("/api/auth/otp/sms", new { email }, Ct)).StatusCode);

        var code = Code().Match(text.Text).Groups[1].Value;
        var signedIn = await client.PostAsJsonAsync("/api/auth/otp/verify", new { email, code, product = "whatsapp-orders" }, Ct);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);

        // At most 2 texts an hour per account.
        await client.PostAsJsonAsync("/api/auth/otp/sms", new { email }, Ct);
        await client.PostAsJsonAsync("/api/auth/otp/sms", new { email }, Ct);
        Assert.Equal(2, (await CodesAsync()).Count);
    }

    [Fact]
    public async Task Credit_bought_online_is_added_once()
    {
        var s = await SellerAsync("SmsBuy");
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Client.PostAsJsonAsync("/api/sms/purchases", new { amountMinor = 100 }, Ct)).StatusCode);
        // SMS off on the suite's own host: refused before anything is made.
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await ApiFixture.On(api, s.Client).PostAsJsonAsync("/api/sms/purchases", new { amountMinor = 200_000 }, Ct)).StatusCode);

        var start = await Json(await s.Client.PostAsJsonAsync("/api/sms/purchases", new { amountMinor = 200_000 }, Ct));
        var reference = api.Gateway.Initialized.Last(i => start.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference)).Reference;
        Assert.StartsWith("sms_", reference);
        var pending = await Json(await s.Client.PostAsJsonAsync("/api/sms/purchases/verify", new { reference }, Ct));
        Assert.Equal("Pending", pending.GetProperty("status").GetString());

        api.Gateway.Charges[reference] = new VerifiedCharge(reference, 200_000, "NGN", DateTimeOffset.UtcNow);
        var paid = await Json(await s.Client.PostAsJsonAsync("/api/sms/purchases/verify", new { reference }, Ct));
        Assert.Equal("Paid", paid.GetProperty("status").GetString());
        await InScopeAsync(async sp => { await sp.GetRequiredService<SmsService>().ConfirmAsync(reference, 200_000, "NGN", Ct); return 0; }); // the webhook too
        Assert.Equal(200_000, await BalanceAsync(s.TenantId));
        Assert.Equal(1, await api.WithDbAsync(db => db.SmsLedger.IgnoreQueryFilters().CountAsync(l => l.TenantId == s.TenantId && l.Kind == SmsLedgerKind.TopUp, Ct)));

        // A payment of the wrong amount adds nothing.
        var second = await Json(await s.Client.PostAsJsonAsync("/api/sms/purchases", new { amountMinor = 300_000 }, Ct));
        var ref2 = api.Gateway.Initialized.Last(i => second.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference)).Reference;
        api.Gateway.Charges[ref2] = new VerifiedCharge(ref2, 1_000, "NGN", DateTimeOffset.UtcNow);
        Assert.Equal("Pending", (await Json(await s.Client.PostAsJsonAsync("/api/sms/purchases/verify", new { reference = ref2 }, Ct))).GetProperty("status").GetString());
        Assert.Equal(200_000, await BalanceAsync(s.TenantId));
    }

    [Fact]
    public async Task Finance_sees_the_sms_page_and_adjusts_credit_with_an_audit_row()
    {
        var s = await SellerAsync("SmsAdmin");
        await CreditAsync(s.TenantId, 1_000);
        var (panel, adminId, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var finance = ApiFixture.On(Host, panel);

        var overview = await Json(await finance.GetAsync("/api/platform/sms", Ct));
        Assert.True(overview.GetProperty("enabled").GetBoolean());
        Assert.Equal(1234.5m, overview.GetProperty("providerBalance").GetProperty("amount").GetDecimal());
        var list = await Json(await finance.GetAsync("/api/platform/sms/businesses?q=SmsAdmin", Ct));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), b => b.GetProperty("tenantId").GetGuid() == s.TenantId);

        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PostAsJsonAsync($"/api/platform/sms/businesses/{s.TenantId}/adjust", new { amountMinor = 500, reason = "short" }, Ct)).StatusCode);
        var tooMuch = await finance.PostAsJsonAsync($"/api/platform/sms/businesses/{s.TenantId}/adjust", new { amountMinor = -5_000, reason = "Taking back a duplicate top-up" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        var row = await Json(await finance.PostAsJsonAsync($"/api/platform/sms/businesses/{s.TenantId}/adjust",
            new { amountMinor = 2_500, reason = "Goodwill credit after an outage" }, Ct));
        Assert.Equal("Adjustment", row.GetProperty("kind").GetString());
        Assert.Equal(3_500, row.GetProperty("balanceAfterMinor").GetInt64());
        Assert.Equal(3_500, await BalanceAsync(s.TenantId));
        var actor = await api.WithDbAsync(db => db.SmsLedger.IgnoreQueryFilters().Where(l => l.TenantId == s.TenantId && l.Kind == SmsLedgerKind.Adjustment)
            .Select(l => l.ActorUserId).SingleAsync(Ct));
        Assert.Equal(adminId, actor);
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "sms.credit_adjusted" && a.TenantId == s.TenantId && a.ActorId == adminId, Ct)));

        // A business owner's own token never reaches it.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Client.GetAsync("/api/platform/sms", Ct)).StatusCode);
    }
}
