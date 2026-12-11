using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Domain.Bookings;

namespace Saas.IntegrationTests;

/// <summary>Security review (money): BookLink deposits are confirmed only by the stored checkout, and refunds are sent once.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecBookingMoneyTests(ApiFixture api)
{
    private const string MerchantKey = "sk_test_0123456789abcdef0123";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_one_naira_charge_with_a_forged_booking_reference_does_not_confirm()
    {
        var d = await DepositBookingAsync("ForgedRef");
        var forged = $"bk_{d.BookingId:N}_x";
        api.Merchant.Charges[forged] = new VerifiedCharge(forged, 100, "NGN", DateTimeOffset.UtcNow);

        var verified = await Json(await d.Anon.PostAsJsonAsync($"/api/public/bookings/{d.Token}/verify", new { reference = forged }, Ct));
        Assert.Equal("Pending", verified.GetProperty("status").GetString());
        (await WebhookAsync(d.TenantId, forged, 100, "NGN")).EnsureSuccessStatusCode();

        var booking = await BookingAsync(d.BookingId);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Empty(booking.Payments);
    }

    [Fact]
    public async Task The_exact_reference_for_the_wrong_amount_keeps_the_booking_pending_and_tells_the_owner()
    {
        var d = await DepositBookingAsync("Underpaid");
        (await WebhookAsync(d.TenantId, d.Reference, 100, "NGN")).EnsureSuccessStatusCode();
        api.Merchant.Charges[d.Reference] = new VerifiedCharge(d.Reference, 1_500_000, "USD", DateTimeOffset.UtcNow);
        var verified = await Json(await d.Anon.PostAsJsonAsync($"/api/public/bookings/{d.Token}/verify", new { reference = d.Reference }, Ct));

        Assert.Equal("Pending", verified.GetProperty("status").GetString());
        var booking = await BookingAsync(d.BookingId);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Empty(booking.Payments);
        Assert.Contains(booking.History, h => h.Note != null && h.Note.Contains("didn't match"));
        var alerts = await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
            .Where(n => n.TenantId == d.TenantId && n.TemplateKey == "booking.payment_mismatch").ToListAsync(Ct));
        Assert.Equal(1, alerts.Count(a => a.Recipient == d.OwnerEmail)); // once, not per report
    }

    [Fact]
    public async Task The_exact_checkout_confirms_once_through_the_webhook_and_the_return_check()
    {
        var d = await DepositBookingAsync("ExactRef");
        api.Merchant.Charges[d.Reference] = new VerifiedCharge(d.Reference, 1_500_000, "NGN", DateTimeOffset.UtcNow);

        (await WebhookAsync(d.TenantId, d.Reference, 1_500_000, "NGN")).EnsureSuccessStatusCode();
        var verified = await Json(await d.Anon.PostAsJsonAsync($"/api/public/bookings/{d.Token}/verify", new { reference = d.Reference }, Ct));
        (await WebhookAsync(d.TenantId, d.Reference, 1_500_000, "NGN")).EnsureSuccessStatusCode();

        Assert.Equal("Confirmed", verified.GetProperty("status").GetString());
        var booking = await BookingAsync(d.BookingId);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Single(booking.Payments);
        Assert.Equal(1_500_000, booking.PaidMinor);
    }

    [Fact]
    public async Task Two_refunds_of_the_whole_deposit_sent_together_reach_Paystack_once()
    {
        var d = await DepositBookingAsync("DoubleRefund");
        api.Merchant.Charges[d.Reference] = new VerifiedCharge(d.Reference, 1_500_000, "NGN", DateTimeOffset.UtcNow);
        (await d.Anon.PostAsJsonAsync($"/api/public/bookings/{d.Token}/verify", new { reference = d.Reference }, Ct)).EnsureSuccessStatusCode();

        api.Merchant.RefundDelay = TimeSpan.FromMilliseconds(500);
        HttpResponseMessage[] responses;
        try
        {
            responses = await Task.WhenAll(
                d.Owner.PostAsJsonAsync($"/api/bookings/{d.BookingId}/refund", new { amountMinor = 1_500_000 }, Ct),
                d.Owner.PostAsJsonAsync($"/api/bookings/{d.BookingId}/refund", new { amountMinor = 1_500_000 }, Ct));
        }
        finally
        {
            api.Merchant.RefundDelay = TimeSpan.Zero;
        }

        Assert.All(responses, r => Assert.NotEqual(HttpStatusCode.InternalServerError, r.StatusCode));
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Single(api.Merchant.Refunds, r => r.Reference == d.Reference);
        Assert.Equal(0, (await BookingAsync(d.BookingId)).PaidMinor);
    }

    // Helpers

    private sealed record Deposit(HttpClient Owner, HttpClient Anon, Guid TenantId, Guid BookingId, string Token, string Reference, string OwnerEmail);

    private async Task<Deposit> DepositBookingAsync(string name)
    {
        var owner = api.CreateClient();
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        var response = await api.SignUpAsync(owner, "/api/auth/signup", new
        {
            fullName = $"{name} Owner", email, password = "orchid-lantern-73", country = "NG", product = "bookings", businessName = $"{name} Salon",
        }, Ct);
        response.EnsureSuccessStatusCode();
        var auth = await Json(response);
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var slug = (await Json(await owner.GetAsync("/api/booking-business", Ct))).GetProperty("slug").GetString()!;
        await api.MakeProAsync(tenantId, Products.Bookings, "solo");
        (await owner.PutAsJsonAsync("/api/booking-business/paystack", new { secretKey = MerchantKey }, Ct)).EnsureSuccessStatusCode();
        var staffIds = (await Json(await owner.GetAsync("/api/staff", Ct))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).ToList();
        var service = await Json(await owner.PostAsJsonAsync("/api/services", new
        {
            name = "Bridal make-up", durationMinutes = 90, bufferBeforeMinutes = 0, bufferAfterMinutes = 0, priceMinor = 5_000_000,
            depositType = "Fixed", depositValue = 1_500_000, isActive = true, position = 0, staffIds,
        }, Ct));
        var serviceId = service.GetProperty("id").GetGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)).AddDays(3);
        while (day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(1);
        var anon = api.CreateClient();
        var availability = await Json(await anon.GetAsync($"/api/public/book/{slug}/availability?serviceId={serviceId}&date={day:yyyy-MM-dd}", Ct));
        var slot = availability.GetProperty("slots")[0].GetProperty("startsAt").GetDateTimeOffset();
        var held = await Json(await anon.PostAsJsonAsync($"/api/public/book/{slug}/bookings", new
        {
            serviceId, staffId = (Guid?)null, startsAt = slot, notes = (string?)null, customer = new { name = "Tunde", phone = "08030000000", email = "tunde@example.com" },
        }, Ct));
        var authUrl = held.GetProperty("authorizationUrl").GetString()!;
        var reference = api.Merchant.Initialized.Single(i => authUrl.EndsWith(i.Reference)).Reference;
        var token = held.GetProperty("manageUrl").GetString()!.Split("/b/")[1];
        var code = held.GetProperty("booking").GetProperty("code").GetString();
        var bookingId = await api.WithDbAsync(db => db.Bookings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId && b.Code == code).Select(b => b.Id).SingleAsync(Ct));
        return new Deposit(owner, anon, tenantId, bookingId, token, reference, email);
    }

    private Task<Booking> BookingAsync(Guid id) => api.WithDbAsync(db => db.Bookings.IgnoreQueryFilters().AsNoTracking()
        .Include(b => b.Payments).Include(b => b.History).SingleAsync(b => b.Id == id, Ct));

    private Task<HttpResponseMessage> WebhookAsync(Guid tenantId, string reference, long amount, string currency)
    {
        var body = JsonSerializer.Serialize(new
        {
            @event = "charge.success", data = new { status = "success", reference, amount, currency, paid_at = DateTimeOffset.UtcNow.ToString("O") },
        });
        var signature = Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(MerchantKey), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/webhooks/paystack/bookings/{tenantId}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("x-paystack-signature", signature);
        return api.CreateClient().SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) Assert.Fail($"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }
}
