using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Payouts;
using Saas.Domain.Payouts;

namespace Saas.IntegrationTests;

/// <summary>Security review (money): payout races, transfer webhook replays.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecMoneyTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private WebApplicationFactory<Program> Host => api.PayoutsHost;
    private FakePaystackTransfers Paystack => api.PaystackTransfers;

    // 1. Payout requests and sends

    [Fact]
    public async Task Parallel_payout_requests_for_the_whole_balance_hold_it_once()
    {
        var (tutor, tenantId) = await TutorAsync("ParallelPayout");
        await SeedEarningAsync(tenantId, 800_000);
        await VerifiedAccountAsync(tutor);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => tutor.PostAsJsonAsync("/api/studio/payouts", new { amountMinor = 800_000 }, Ct)));

        Assert.All(responses, r => Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode));
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        var held = await api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId && p.Status == PayoutStatus.Requested, Ct));
        Assert.Equal(1, held);
        Assert.Equal(0, (await LedgerAsync(tenantId)).AvailableMinor);
    }

    [Fact]
    public async Task Sending_a_requested_payout_the_balance_no_longer_covers_is_refused()
    {
        var (_, tenantId, payoutId) = await RequestedPayoutAsync("Uncovered", 500_000, earned: 500_000);
        // The sale behind the money is refunded after the request.
        await api.WithDbAsync(db => db.Earnings.IgnoreQueryFilters().Where(e => e.TenantId == tenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Reversed, true), Ct));
        var admin = ApiFixture.On(Host, await AdminAsync());
        var before = Paystack.TransferCalls.Count;

        var sent = await admin.PostAsync($"/api/admin/payouts/{payoutId}/send", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, sent.StatusCode);
        Assert.Contains("no longer covers", await sent.Content.ReadAsStringAsync(Ct));
        Assert.Equal(before, Paystack.TransferCalls.Count);
        Assert.Equal(PayoutStatus.Requested, (await PayoutAsync(payoutId)).Status);
    }

    [Fact]
    public async Task Sending_a_requested_payout_that_is_still_covered_goes_ahead()
    {
        var (_, _, payoutId) = await RequestedPayoutAsync("Covered", 800_000, earned: 800_000);
        var admin = ApiFixture.On(Host, await AdminAsync());
        var sent = await Json(await admin.PostAsync($"/api/admin/payouts/{payoutId}/send", null, Ct));
        Assert.Equal("Processing", sent.GetProperty("status").GetString());
    }

    // 7. Transfer webhooks

    [Fact]
    public async Task A_replayed_transfer_success_never_turns_a_rejected_payout_into_paid()
    {
        var (_, tenantId, payoutId) = await RequestedPayoutAsync("Replayed", 500_000);
        var admin = ApiFixture.On(Host, await AdminAsync());
        var reference = (await Json(await admin.PostAsync($"/api/admin/payouts/{payoutId}/send", null, Ct))).GetProperty("transferReference").GetString()!;
        Paystack.Transfers[reference].Status = "failed";
        (await TransferWebhookAsync("transfer.failed", reference, 500_000)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/admin/payouts/{payoutId}/reject", new { note = "Bank closed" }, Ct)).EnsureSuccessStatusCode();

        // An old signed success for the same transfer arrives again (Paystack itself says the transfer failed).
        (await TransferWebhookAsync("transfer.success", reference, 500_000)).EnsureSuccessStatusCode();

        Assert.Equal(PayoutStatus.Rejected, (await PayoutAsync(payoutId)).Status);
        Assert.Equal(800_000, (await LedgerAsync(tenantId)).AvailableMinor);
    }

    [Fact]
    public async Task A_transfer_event_delivered_twice_is_recorded_once()
    {
        var (_, _, payoutId) = await RequestedPayoutAsync("Duplicate", 500_000);
        var admin = ApiFixture.On(Host, await AdminAsync());
        var reference = (await Json(await admin.PostAsync($"/api/admin/payouts/{payoutId}/send", null, Ct))).GetProperty("transferReference").GetString()!;

        (await TransferWebhookAsync("transfer.success", reference, 500_000, "TRF_dup")).EnsureSuccessStatusCode();
        (await TransferWebhookAsync("transfer.success", reference, 500_000, "TRF_dup")).EnsureSuccessStatusCode();

        Assert.Equal(PayoutStatus.Paid, (await PayoutAsync(payoutId)).Status);
        var recorded = await api.WithDbAsync(db => db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM paystack_transfer_events WHERE reference = {reference}").SingleAsync(Ct));
        Assert.Equal(1, recorded);
    }

    // Helpers

    private Task SeedEarningAsync(Guid tenantId, long amount) => api.WithDbAsync(async db =>
    {
        db.Earnings.Add(new Earning
        {
            TenantId = tenantId, Source = EarningSource.CourseOrder, SourceId = Guid.NewGuid(), Description = "Seeded sale",
            UserId = Guid.NewGuid(), Channel = Saas.Domain.Courses.SaleChannel.Academy, GrossMinor = amount, NetMinor = amount,
            AvailableAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        return await db.SaveChangesAsync(Ct);
    });

    private async Task<(HttpClient Client, Guid TenantId)> TutorAsync(string name)
    {
        var client = Host.CreateClient();
        var response = await api.SignUpAsync(client, "/api/auth/signup", new
        {
            fullName = $"{name} Tutor", email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
            country = "NG", product = "courses", businessName = $"{name} Academy",
        }, Ct);
        response.EnsureSuccessStatusCode();
        var auth = await Json(response);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return (client, auth.GetProperty("tenant").GetProperty("id").GetGuid());
    }

    private async Task VerifiedAccountAsync(HttpClient tutor) =>
        (await tutor.PutAsJsonAsync("/api/academy/payout-account",
            new { bankName = "Guaranty Trust Bank", bankCode = "058", accountNumber = "0123456789", accountName = "Ada" }, Ct)).EnsureSuccessStatusCode();

    private async Task<(HttpClient Tutor, Guid TenantId, Guid PayoutId)> RequestedPayoutAsync(string name, long amount, long earned = 800_000)
    {
        var (tutor, tenantId) = await TutorAsync(name);
        await SeedEarningAsync(tenantId, earned);
        await VerifiedAccountAsync(tutor);
        var payout = await Json(await tutor.PostAsJsonAsync("/api/studio/payouts", new { amountMinor = amount }, Ct));
        return (tutor, tenantId, payout.GetProperty("id").GetGuid());
    }

    private async Task<HttpClient> AdminAsync()
    {
        var admin = api.CreateClient();
        var login = await api.SignUpAsync(admin, "/api/auth/learner/signup", new { fullName = "Admin", email = ApiFixture.AdminEmail, password = "orchid-lantern-73" }, Ct);
        if (!login.IsSuccessStatusCode)
            (await admin.PostAsJsonAsync("/api/auth/learner/login", new { email = ApiFixture.AdminEmail, password = "orchid-lantern-73" }, Ct)).EnsureSuccessStatusCode();
        return (await PlatformAuthTests.PanelLoginAsync(api, ApiFixture.AdminEmail, "orchid-lantern-73")).Client;
    }

    private Task<Payout> PayoutAsync(Guid id) => api.WithDbAsync(db => db.Payouts.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id, Ct));

    private Task<LedgerRules.Ledger> LedgerAsync(Guid tenantId) =>
        api.AsTenantAsync<PayoutService, LedgerRules.Ledger>(tenantId, s => s.LedgerAsync(Ct));

    private Task<HttpResponseMessage> TransferWebhookAsync(string ev, string reference, long amount, string transferCode = "TRF_hook")
    {
        var body = JsonSerializer.Serialize(new
        {
            @event = ev,
            data = new { reference, amount, currency = "NGN", status = ev["transfer.".Length..], transfer_code = transferCode, reason = "LinkSuite payout" },
        });
        var signature = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(ApiFixture.PaystackSecret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paystack") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("x-paystack-signature", signature);
        return api.CreateClient().SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) Assert.Fail($"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }
}
