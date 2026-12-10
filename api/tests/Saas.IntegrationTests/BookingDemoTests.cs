using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Domain.Bookings;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>The BookLink demo seeder (what it makes, its logins, running it again, removing it) and a demo business taking no real money.</summary>
[Collection(nameof(DemoCollection))]
public sealed class BookingDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Bookings_seed_makes_a_salon_with_six_weeks_of_bookings_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        var (_, _, realTenant) = await SignupAsync("RealDemoNeighbour");

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "bookings");
        output.WriteLine($"bookings seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        var tenantId = Assert.Single(seeded.TenantIds);

        var tenant = await api.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Id == tenantId, Ct));
        Assert.True(tenant.IsDemo && tenant.DemoSeededAt != null && tenant.Product == "bookings" && tenant.DemoKey == "bookings:main");
        var subs = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).Where(s => s.TenantId == tenantId).ToListAsync(Ct));
        Assert.All(subs, s => Assert.True(s.Plan!.Code == "business" && s.CurrentPeriodEnd == null && s.Provider == "comp" && s.Status == SubscriptionStatus.Active));

        var counts = await Counts(tenantId);
        output.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key}={c.Value}")));
        Assert.InRange(counts["bookings"], 180, 240);
        Assert.True(counts["completed"] >= 100);
        Assert.True(counts["upcoming"] >= 30);
        Assert.True(counts["cancelled"] >= 8);
        Assert.True(counts["no-shows"] >= 5);
        Assert.True(counts["moved"] >= 6);
        Assert.True(counts["reviews"] >= 25);
        Assert.True(counts["deposits"] >= 15);
        Assert.True(counts["balances"] >= 60);
        Assert.True(counts["walk-ins"] >= 10 && counts["phone"] >= 10 && counts["online"] >= 50);
        Assert.InRange(counts["customers"], 80, 170);
        Assert.True(counts["phone-only customers"] >= 20);
        Assert.True(counts["staff"] >= 5 && counts["bookable staff"] >= 4);
        Assert.True(counts["services"] >= 10 && counts["services with deposit"] >= 3);
        Assert.True(counts["time off"] >= 3);
        Assert.True(counts["scheduled reminders"] >= 10);
        Assert.Equal(1, counts["sms reminders on"]);

        // Internal consistency: payments, no-show counters, history, reminders, reviews, overlaps, time off.
        await api.WithDbAsync(async db =>
        {
            var bookings = await db.Bookings.IgnoreQueryFilters().Where(b => b.TenantId == tenantId)
                .Include(b => b.Payments).Include(b => b.History).Include(b => b.Reminders).AsSplitQuery().ToListAsync(Ct);
            var now = DateTimeOffset.UtcNow;
            Assert.All(bookings, b =>
            {
                Assert.Equal(b.Payments.Sum(p => p.Type == BookingPaymentType.Refund ? -p.AmountMinor : p.AmountMinor), b.PaidMinor);
                Assert.InRange(b.PaidMinor, 0, b.PriceMinor);
                Assert.Equal(b.StartsAt.AddMinutes(b.DurationMinutes), b.EndsAt);
                Assert.True(b.BlockedFrom <= b.StartsAt && b.BlockedTo >= b.EndsAt);
                Assert.Equal(b.Status, b.History.OrderBy(h => h.CreatedAt).Last().Status);
                Assert.True(b.CreatedAt <= b.History.Min(h => h.CreatedAt));
                if (b.Status == BookingStatus.Completed) Assert.True(b.EndsAt <= now);
                if (b.Status == BookingStatus.NoShow) Assert.True(b.StartsAt <= now);
                if (b.Rating is not null) Assert.True(b.Status == BookingStatus.Completed && b.ReviewedAt > b.EndsAt);
                Assert.All(b.Reminders.Where(r => r.Status == ReminderStatus.Scheduled), r =>
                    Assert.True(b.Status == BookingStatus.Confirmed && r.SendAt > now.AddMinutes(-5) && r.SendAt < b.StartsAt));
                Assert.Null(b.HoldExpiresAt);
            });
            var holding = bookings.Where(b => Booking.Holding.Contains(b.Status)).GroupBy(b => b.StaffId);
            foreach (var staff in holding)
            {
                var ordered = staff.OrderBy(b => b.BlockedFrom).ToList();
                for (var i = 1; i < ordered.Count; i++) Assert.True(ordered[i].BlockedFrom >= ordered[i - 1].BlockedTo, "overlapping bookings");
            }
            var timeOff = await db.TimeOffs.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).ToListAsync(Ct);
            Assert.DoesNotContain(bookings, b => Booking.Holding.Contains(b.Status)
                && timeOff.Any(t => t.StaffId == b.StaffId && t.StartsAt < b.BlockedTo && t.EndsAt > b.BlockedFrom));
            var customers = await db.BookingCustomers.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(customers, c =>
            {
                Assert.Equal(bookings.Count(b => b.CustomerId == c.Id && b.Status == BookingStatus.NoShow), c.NoShowCount);
                Assert.StartsWith("234", c.Phone);
                Assert.True(c.Email is null || c.Email.EndsWith("@demo.linksuite.invalid"));
            });
            Assert.Equal(customers.Count, customers.Select(c => c.Phone).Distinct().Count());
            return 0;
        });

        // Logins: the two plus-address stylists, linked to their staff profiles; no passwords; the rest undeliverable.
        var memberIds = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.UserId).ToListAsync(Ct));
        var demoUsers = await api.WithDbAsync(db => db.Users.Where(u => u.IsDemo && memberIds.Contains(u.Id)).Select(u => new { u.Id, u.Email, u.PasswordHash, u.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(memberIds.Distinct().Count() - 1, demoUsers.Count);
        var plus = demoUsers.Where(u => u.Email!.StartsWith("guysky19+")).Select(u => u.Email!).ToList();
        Assert.Contains("guysky19+book.staff1@gmail.com", plus);
        Assert.Contains("guysky19+book.staff2@gmail.com", plus);
        Assert.All(demoUsers, u => Assert.True(u.PasswordHash is null && u.EmailConfirmed));
        Assert.All(demoUsers.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith("@demo.linksuite.invalid", u.Email));
        var linked = await api.WithDbAsync(db => db.StaffMembers.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && s.UserId != null).Select(s => s.UserId!.Value).ToListAsync(Ct));
        Assert.All(demoUsers.Where(u => u.Email!.StartsWith("guysky19+")), u => Assert.Contains(u.Id, linked));
        Assert.Equal(seeded.Logins.Count, seeded.Logins.Select(l => l.Email).Distinct().Count());
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // Again: skipped, nothing doubled. Reseeded: rebuilt with the same counts.
        var again = await DemoTestKit.SeedAsync(api, "bookings");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await Counts(tenantId));
        var reseeded = await DemoTestKit.SeedAsync(api, "bookings", reseed: true);
        Assert.False(reseeded.Skipped);
        var newId = Assert.Single(reseeded.TenantIds);
        var recount = await Counts(newId);
        Assert.Equal(counts["bookings"], recount["bookings"]);
        Assert.Equal(counts["customers"], recount["customers"]);
        Assert.Equal(counts["completed"], recount["completed"]);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct)));

        // Removal: the bookings demo data and accounts go; the owner and the real salon stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "bookings");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "bookings", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Bookings.IgnoreQueryFilters().AnyAsync(b => b.TenantId == newId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.BookingCustomers.IgnoreQueryFilters().AnyAsync(b => b.TenantId == newId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email == "guysky19+book.staff1@gmail.com", Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.BookingBusinesses.IgnoreQueryFilters().AnyAsync(b => b.TenantId == realTenant, Ct)));
    }

    [Fact]
    public async Task A_demo_salon_takes_bookings_without_a_deposit_and_refuses_deposit_checkouts()
    {
        var (owner, slug, tenantId) = await SignupAsync("DemoDeposit");
        await api.MakeProAsync(tenantId, Products.Bookings, "solo");
        (await owner.PutAsJsonAsync("/api/booking-business/paystack", new { secretKey = "sk_test_0123456789abcdef0123" }, Ct)).EnsureSuccessStatusCode();
        var staffIds = (await Json(await owner.GetAsync("/api/staff", Ct))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).ToList();
        var created = await owner.PostAsJsonAsync("/api/services", new
        {
            name = "Bridal make-up", durationMinutes = 60, bufferBeforeMinutes = 0, bufferAfterMinutes = 0, priceMinor = 5_000_000,
            depositType = "Fixed", depositValue = 1_500_000, isActive = true, position = 0, staffIds,
        }, Ct);
        created.EnsureSuccessStatusCode();
        var serviceId = (await Json(created)).GetProperty("id").GetGuid();
        var anon = api.CreateClient();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)).AddDays(3);
        while (day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(1);
        var slots = (await Json(await anon.GetAsync($"/api/public/book/{slug}/availability?serviceId={serviceId}&date={day:yyyy-MM-dd}", Ct)))
            .GetProperty("slots").EnumerateArray().Select(s => s.GetProperty("startsAt").GetDateTimeOffset()).ToList();

        // Before it is a demo business: a deposit hold with a checkout.
        var held = await Json(await Book(anon, slug, serviceId, slots[0], "08034440001"));
        Assert.Equal("Pending", held.GetProperty("booking").GetProperty("status").GetString());
        var token = held.GetProperty("manageUrl").GetString()!.Split("/b/")[1];

        await SetDemoAsync(tenantId, true);
        try
        {
            var initialized = api.Merchant.Initialized.Count;
            var page = await Json(await anon.GetAsync($"/api/public/book/{slug}", Ct));
            Assert.Equal(0, page.GetProperty("services")[0].GetProperty("depositMinor").GetInt64());

            // Public booking still works, unpaid and confirmed, with no checkout.
            var response = await Book(anon, slug, serviceId, slots[^1], "08034440002");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var booked = await Json(response);
            Assert.Equal("Confirmed", booked.GetProperty("booking").GetProperty("status").GetString());
            Assert.Equal(0, booked.GetProperty("booking").GetProperty("depositMinor").GetInt64());
            Assert.Equal(JsonValueKind.Null, booked.GetProperty("authorizationUrl").ValueKind);

            // Paying the earlier hold online is refused.
            var pay = await anon.PostAsJsonAsync($"/api/public/bookings/{token}/pay", new { email = "bride@example.com" }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, pay.StatusCode);
            Assert.Contains("demo_business", await pay.Content.ReadAsStringAsync(Ct));
            Assert.Equal(initialized, api.Merchant.Initialized.Count);
        }
        finally
        {
            await SetDemoAsync(tenantId, false);
        }
    }

    private Task<Dictionary<string, int>> Counts(Guid id) => api.WithDbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var bookings = db.Bookings.IgnoreQueryFilters().Where(b => b.TenantId == id);
        var payments = db.BookingPayments.IgnoreQueryFilters().Where(p => p.TenantId == id);
        var services = await db.BookableServices.IgnoreQueryFilters().Where(s => s.TenantId == id).ToListAsync(Ct);
        return new Dictionary<string, int>
        {
            ["bookings"] = await bookings.CountAsync(Ct),
            ["completed"] = await bookings.CountAsync(b => b.Status == BookingStatus.Completed, Ct),
            ["upcoming"] = await bookings.CountAsync(b => b.Status == BookingStatus.Confirmed && b.StartsAt > now, Ct),
            ["cancelled"] = await bookings.CountAsync(b => b.Status == BookingStatus.Cancelled, Ct),
            ["no-shows"] = await bookings.CountAsync(b => b.Status == BookingStatus.NoShow, Ct),
            ["moved"] = await db.BookingStatusHistory.IgnoreQueryFilters().Where(h => h.TenantId == id && h.Note != null && h.Note.StartsWith("Moved"))
                .Select(h => h.BookingId).Distinct().CountAsync(Ct),
            ["reviews"] = await bookings.CountAsync(b => b.Rating != null, Ct),
            ["deposits"] = await payments.CountAsync(p => p.Type == BookingPaymentType.Deposit, Ct),
            ["balances"] = await payments.CountAsync(p => p.Type == BookingPaymentType.Balance, Ct),
            ["walk-ins"] = await bookings.CountAsync(b => b.Source == BookingSource.WalkIn, Ct),
            ["phone"] = await bookings.CountAsync(b => b.Source == BookingSource.Phone, Ct),
            ["online"] = await bookings.CountAsync(b => b.Source == BookingSource.Online, Ct),
            ["customers"] = await db.BookingCustomers.IgnoreQueryFilters().CountAsync(c => c.TenantId == id, Ct),
            ["phone-only customers"] = await db.BookingCustomers.IgnoreQueryFilters().CountAsync(c => c.TenantId == id && c.Email == null, Ct),
            ["staff"] = await db.StaffMembers.IgnoreQueryFilters().CountAsync(s => s.TenantId == id, Ct),
            ["bookable staff"] = await db.StaffMembers.IgnoreQueryFilters().CountAsync(s => s.TenantId == id && s.IsBookable, Ct),
            ["services"] = services.Count,
            ["services with deposit"] = services.Count(s => s.DepositMinor > 0),
            ["time off"] = await db.TimeOffs.IgnoreQueryFilters().CountAsync(t => t.TenantId == id, Ct),
            ["scheduled reminders"] = await db.BookingReminders.IgnoreQueryFilters().CountAsync(r => r.TenantId == id && r.Status == ReminderStatus.Scheduled, Ct),
            ["sms reminders on"] = await db.SmsAccounts.IgnoreQueryFilters().CountAsync(a => a.TenantId == id && a.AppointmentReminders, Ct),
        };
    });

    private async Task<(HttpClient Owner, string Slug, Guid TenantId)> SignupAsync(string name)
    {
        var client = api.CreateClient();
        var response = await api.SignUpAsync(client, "/api/auth/signup", new
        {
            fullName = $"{name} Owner", email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
            country = "NG", product = "bookings", businessName = $"{name} Salon",
        }, Ct);
        response.EnsureSuccessStatusCode();
        var auth = await Json(response);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        var business = await Json(await client.GetAsync("/api/booking-business", Ct));
        return (client, business.GetProperty("slug").GetString()!, auth.GetProperty("tenant").GetProperty("id").GetGuid());
    }

    private static Task<HttpResponseMessage> Book(HttpClient client, string slug, Guid serviceId, DateTimeOffset startsAt, string phone) =>
        client.PostAsJsonAsync($"/api/public/book/{slug}/bookings", new
        {
            serviceId, staffId = (Guid?)null, startsAt, notes = (string?)null, customer = new { name = "Tunde", phone, email = (string?)null },
        }, Ct);

    private Task SetDemoAsync(Guid tenantId, bool demo) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, demo), Ct));

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
}
