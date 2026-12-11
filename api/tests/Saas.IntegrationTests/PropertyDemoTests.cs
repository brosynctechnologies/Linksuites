using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Platform;
using Saas.Application.Property;
using Saas.Domain.Core;
using Saas.Domain.Payouts;
using Saas.Domain.Property;
using static Saas.IntegrationTests.PropertyKit;

namespace Saas.IntegrationTests;

/// <summary>The PropertyLink demo seeder: what it makes, its logins, running it again, removing it, and the money a demo agency never takes.</summary>
[Collection(nameof(DemoCollection))]
public sealed class PropertyDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeZoneInfo Lagos = TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos");
    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Lagos).DateTime);
    private readonly PropertyKit kit = new(api);

    private async Task<OverviewDto> OverviewAsync()
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformOverviewService>().AllFiguresAsync(Ct);
    }

    [Fact]
    public async Task Property_seed_makes_a_verified_agency_with_listings_leads_stays_and_a_seeker_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        // A real agency of the same product, which removal must leave alone.
        var real = await kit.AgencyAsync("Real Property Agency", verified: true);
        var feesBefore = (await OverviewAsync()).Fees;

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "property");
        output.WriteLine($"property seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        var tenantId = Assert.Single(seeded.TenantIds);

        var tenant = await api.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Id == tenantId, Ct));
        Assert.True(tenant.IsDemo && tenant.DemoSeededAt != null && tenant.Product == "property" && tenant.DemoKey == "property:main");
        var sub = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).SingleAsync(s => s.TenantId == tenantId, Ct));
        Assert.True(sub.Plan!.Code == "agency" && sub.CurrentPeriodEnd == null && sub.Provider == "comp" && sub.Status == SubscriptionStatus.Active);

        var counts = await Counts(tenantId);
        Assert.Equal(4, counts["agents"]);
        Assert.InRange(counts["listings"], 38, 45);
        Assert.True(counts["active listings"] >= 30);
        Assert.True(counts["rent"] >= 10 && counts["sale"] >= 8 && counts["short-lets"] >= 5);
        Assert.True(counts["lagos listings"] >= 20 && counts["abuja listings"] >= 10);
        Assert.True(counts["rented or sold"] >= 2);
        Assert.Equal(0, counts["pending listings"]); // nothing for the real moderators' queue
        Assert.True(counts["tours"] >= 4);
        Assert.True(counts["slots"] >= 5);
        Assert.True(counts["enquiries"] >= 50 && counts["enquiry statuses"] == 3 && counts["project enquiries"] >= 3);
        Assert.True(counts["past viewings"] >= 5 && counts["upcoming viewings"] >= 5);
        Assert.True(counts["completed stays"] >= 6 && counts["upcoming stays"] >= 4 && counts["cancelled stays"] >= 1);
        Assert.Equal(0, counts["unpaid stays"]); // nothing for the payment re-check to ask a provider about
        Assert.True(counts["stat days"] > 300);
        Assert.Equal(1, counts["active boosts"]);
        Assert.True(counts["expired boosts"] >= 2);
        Assert.Equal(0, counts["pending boosts"]);
        Assert.True(counts["approved banners"] >= 1 && counts["banner stat days"] > 0);
        Assert.Equal(0, counts["live or open banners"]); // never on real pages, never in the moderators' queue, never holding a week
        Assert.True(counts["reviews"] >= 4);
        Assert.Equal(1, counts["approved verifications"]);
        Assert.Equal(1, counts["projects"]);
        Assert.True(counts["project units"] >= 2 && counts["project photos"] >= 3);

        await api.WithDbAsync(async db =>
        {
            // The agency is verified as an approved verification request leaves it.
            var agency = await db.AgencyProfiles.IgnoreQueryFilters().SingleAsync(a => a.TenantId == tenantId, Ct);
            var request = await db.VerificationRequests.IgnoreQueryFilters().SingleAsync(v => v.TenantId == tenantId, Ct);
            Assert.Equal(request.ReviewedAt, agency.VerifiedAt);
            Assert.True(agency.LogoUrl is not null && agency.Phone is not null);
            Assert.All(request.Documents, d => Assert.StartsWith("private/", d.Key));

            // Photos look like processed ones: ready, three sizes, no hash (never matched against real agencies' photos).
            var listings = await db.Listings.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).ToListAsync(Ct);
            var media = await db.ListingMedia.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).ToListAsync(Ct);
            Assert.All(listings, l => Assert.True(media.Count(m => m.ListingId == l.Id) >= 3, l.Title));
            Assert.All(media, m => Assert.True(m.Status == MediaStatus.Ready && m.ThumbUrl != null && m.CardUrl != null && m.FullUrl != null && m.Phash == null
                && m.Width > 0 && !m.OriginalKey.StartsWith("demo/")));
            Assert.True(media.Select(m => m.FullUrl).Distinct().Count() <= 15);
            Assert.All(listings.Where(l => l.TourUrl != null), l => Assert.NotNull(l.TourProvider));

            // Live listings are in their term; stats add up to the counters.
            Assert.All(listings.Where(l => l.Status == ListingStatus.Active), l =>
                Assert.True(l.ExpiresAt > DateTimeOffset.UtcNow.AddDays(5) && l.FirstPublishedAt < DateTimeOffset.UtcNow.AddDays(-2) && l.PublishedAt != null));
            var stats = await db.ListingStats.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).GroupBy(s => s.ListingId)
                .Select(g => new { g.Key, Views = g.Sum(s => s.Views), Enquiries = g.Sum(s => s.Enquiries) }).ToDictionaryAsync(x => x.Key, Ct);
            var enquiries = await db.Enquiries.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && e.ListingId != null).GroupBy(e => e.ListingId!.Value)
                .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, Ct);
            Assert.All(listings, l =>
            {
                Assert.Equal(stats.GetValueOrDefault(l.Id)?.Views ?? 0, l.ViewsCount);
                Assert.Equal(enquiries.GetValueOrDefault(l.Id), stats.GetValueOrDefault(l.Id)?.Enquiries ?? 0);
            });

            // Stays add up, and every paid stay has the host's earning as confirming it would.
            var stays = await db.Stays.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).ToListAsync(Ct);
            var earnings = await db.Earnings.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && e.Source == EarningSource.Stay).ToDictionaryAsync(e => e.SourceId, Ct);
            Assert.All(stays, s =>
            {
                Assert.Equal(s.CheckOut.DayNumber - s.CheckIn.DayNumber, s.Nights);
                Assert.Equal(s.NightlyMinor * s.Nights + s.CleaningMinor, s.TotalMinor);
                Assert.Equal(PropertyRules.Commission(s.TotalMinor), s.CommissionMinor);
                Assert.NotNull(s.PaidAt);
                var e = earnings[s.Id];
                Assert.Equal(s.Status == StayStatus.Cancelled && s.RefundMinor == s.TotalMinor, e.Reversed);
                if (s.Status != StayStatus.Cancelled) Assert.Equal(s.TotalMinor - s.CommissionMinor, e.NetMinor);
                if (s.Status != StayStatus.Cancelled) Assert.Equal(s.Status == StayStatus.Completed, s.CheckOut <= Today);
            });

            // Boosts: the active one is what features its listing; ratings agree with the reviews.
            var active = await db.Boosts.IgnoreQueryFilters().SingleAsync(b => b.TenantId == tenantId && b.Status == BoostStatus.Active, Ct);
            Assert.Equal(active.EndsAt, listings.Single(l => l.Id == active.ListingId).FeaturedUntil);
            Assert.Equal(BoostKind.Featured, active.Kind);
            var agents = await db.AgentProfiles.IgnoreQueryFilters().Where(a => a.TenantId == tenantId).ToListAsync(Ct);
            var reviews = await db.AgentReviews.IgnoreQueryFilters().Where(r => r.TenantId == tenantId && r.Status == ReviewStatus.Published).ToListAsync(Ct);
            Assert.All(agents, a =>
            {
                var mine = reviews.Where(r => r.AgentProfileId == a.Id).Select(r => r.Rating).ToList();
                Assert.Equal(mine.Count, a.RatingCount);
                Assert.Equal(mine.Count == 0 ? 0 : Math.Round(mine.Average(), 1), a.RatingAverage);
            });
            return 0;
        });

        // The seeder's money is not the platform's: the overview's fees didn't move.
        Assert.Equal(feesBefore, (await OverviewAsync()).Fees);

        // Logins: plus-addresses for the key people, no passwords; everyone else on the undeliverable domain.
        var seekerId = await api.WithDbAsync(db => db.Users.Where(u => u.Email == "guysky19+seeker01@gmail.com").Select(u => u.Id).SingleAsync(Ct));
        var userIds = await UserIdsAsync(tenantId);
        var demoUsers = await api.WithDbAsync(db => db.Users.Where(u => u.IsDemo && userIds.Contains(u.Id)).Select(u => new { u.Email, u.PasswordHash, u.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(userIds.Count - 1, demoUsers.Count); // everyone but the owner was made by the seeder
        Assert.True(demoUsers.Count >= 20);
        var plus = demoUsers.Where(u => u.Email!.StartsWith("guysky19+")).Select(u => u.Email!).ToList();
        Assert.Contains("guysky19+property.agent1@gmail.com", plus);
        Assert.Contains("guysky19+seeker01@gmail.com", plus);
        Assert.All(demoUsers, u => Assert.True(u.PasswordHash is null && u.EmailConfirmed));
        Assert.All(demoUsers.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith("@demo.linksuite.invalid", u.Email));
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+seeker01@gmail.com");
        Assert.Contains(seeded.Logins, l => l.Email == "guysky19+property.agent1@gmail.com");
        Assert.Contains(seeded.Logins, l => l.Email == DemoTestKit.OwnerEmail);
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // The seeker's own (not business-owned) records.
        var seeker = await SeekerCountsAsync(seekerId);
        Assert.True(seeker["saved listings"] >= 5 && seeker["saved searches"] >= 2 && seeker["enquiries"] >= 1 && seeker["viewings"] >= 2 && seeker["stays"] >= 2);
        Assert.Equal(0, seeker["alerting searches"]); // saved searches send no email

        // Again without --reseed: skipped, nothing doubled. With --reseed: rebuilt with the same counts.
        var again = await DemoTestKit.SeedAsync(api, "property");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await Counts(tenantId));
        var reseeded = await DemoTestKit.SeedAsync(api, "property", reseed: true);
        Assert.False(reseeded.Skipped);
        var newId = Assert.Single(reseeded.TenantIds);
        Assert.Equal(counts, await Counts(newId));
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == tenantId, Ct)));
        Assert.Equal(userIds.Count, (await UserIdsAsync(newId)).Count);
        seekerId = await api.WithDbAsync(db => db.Users.Where(u => u.Email == "guysky19+seeker01@gmail.com").Select(u => u.Id).SingleAsync(Ct));
        Assert.Equal(seeker, await SeekerCountsAsync(seekerId));

        // Removing another product's demo data leaves the property seekers and guests (each is named by a business row).
        Assert.Equal(0, (await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "care")).Code);
        Assert.Equal(userIds.Count, (await UserIdsAsync(newId)).Count);

        // Removal: the property demo data, its accounts and the seeker's saved records go; the owner and the real agency stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "property");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "property", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().AnyAsync(l => l.TenantId == newId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email!.StartsWith("guysky19+seeker01") || u.Email!.StartsWith("guysky19+property."), Ct)));
        Assert.False(await api.WithDbAsync(db => db.SavedListings.AnyAsync(s => s.UserId == seekerId, Ct)));
        Assert.False(await api.WithDbAsync(db => db.SavedSearches.AnyAsync(s => s.UserId == seekerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.AgencyProfiles.IgnoreQueryFilters().AnyAsync(a => a.TenantId == real.TenantId, Ct)));
    }

    [Fact]
    public async Task A_demo_agency_takes_no_real_money_and_its_fees_are_left_out_of_the_overview()
    {
        var agency = await kit.AgencyAsync("Demo Money Homes", verified: true);
        var shortLet = await kit.LiveListingAsync(agency.Client, await kit.ListingBodyAsync(title: "Demo money studio", purpose: ListingPurpose.ShortLet, price: 5_000_000));
        var guest = await kit.SeekerAsync("Demo Money Guest");
        // A stay booked and paid while the agency was real, then the agency becomes a demo one.
        var booking = await Json(await guest.PostAsJsonAsync("/api/stays", Dates(shortLet, Today.AddDays(12)), Ct));
        var reference = api.Gateway.Initialized.Last(i => booking.GetProperty("authorizationUrl").GetString()!.EndsWith(i.Reference)).Reference;
        api.Gateway.Charges[reference] = new VerifiedCharge(reference, booking.GetProperty("totalMinor").GetInt64(), "NGN", DateTimeOffset.UtcNow);
        (await guest.PostAsJsonAsync($"/api/stays/{booking.GetProperty("stayId").GetGuid()}/verify", new { reference }, Ct)).EnsureSuccessStatusCode();
        await SetDemoAsync(agency.TenantId, true);
        try
        {
            // Checkouts: a stay on its listing, a boost, a banner; and payouts of its earnings.
            await AssertRefusedAsync(await (await kit.SeekerAsync("Demo Money Guest 2")).PostAsJsonAsync("/api/stays", Dates(shortLet, Today.AddDays(30)), Ct));
            await AssertRefusedAsync(await agency.Client.PostAsJsonAsync($"/api/property/listings/{shortLet}/boosts", new { code = "featured-7" }, Ct));
            await AssertRefusedAsync(await agency.Client.PostAsJsonAsync("/api/property/banners", new
            {
                slot = "search-top", startsOn = BannerRules.FirstBookable(Today).ToString("yyyy-MM-dd"), weeks = 1, imageId = Guid.NewGuid(),
                linkUrl = "https://example.com", altText = "A demo banner",
            }, Ct));
            await AssertRefusedAsync(await agency.Client.PostAsJsonAsync("/api/property/payouts", new { amountMinor = 1_000_000 }, Ct));

            // Cancelling a demo stay refunds on the record only: nothing is sent to the provider.
            var refundsBefore = api.Gateway.Refunds.Count(r => r.Reference == reference);
            (await guest.PostAsync($"/api/stays/{booking.GetProperty("stayId").GetGuid()}/cancel", null, Ct)).EnsureSuccessStatusCode();
            Assert.Equal(refundsBefore, api.Gateway.Refunds.Count(r => r.Reference == reference));
            var stay = await api.WithDbAsync(db => db.Stays.IgnoreQueryFilters().SingleAsync(s => s.Reference == reference, Ct));
            Assert.True(stay.Status == StayStatus.Cancelled && stay.RefundMinor == stay.TotalMinor && stay.RefundPendingSince == null);

            // The overview's fees leave out a demo agency's boosts and short-let commission.
            var before = (await OverviewAsync()).Fees;
            await api.WithDbAsync(async db =>
            {
                db.Boosts.Add(new Boost
                {
                    TenantId = agency.TenantId, ListingId = shortLet, Code = "featured-7", Kind = BoostKind.Featured, Days = 7, AmountMinor = 300_000,
                    Reference = $"bst_{Guid.NewGuid():N}", Status = BoostStatus.Active, PaidAt = DateTimeOffset.UtcNow, EndsAt = DateTimeOffset.UtcNow.AddDays(7),
                });
                db.Earnings.Add(new Earning
                {
                    TenantId = agency.TenantId, Source = EarningSource.Stay, SourceId = Guid.NewGuid(), Description = "Demo stay", UserId = Guid.NewGuid(),
                    GrossMinor = 1_000_000, FeePercent = 10, FeeMinor = 100_000, NetMinor = 900_000, AvailableAt = DateTimeOffset.UtcNow,
                });
                return await db.SaveChangesAsync(Ct);
            });
            Assert.Equal(before, (await OverviewAsync()).Fees);
            await SetDemoAsync(agency.TenantId, false);
            var counted = (await OverviewAsync()).Fees;
            Assert.True(counted.BoostsMinor >= before.BoostsMinor + 300_000);
            Assert.True(counted.ShortLetCommissionMinor >= before.ShortLetCommissionMinor + 100_000);
        }
        finally
        {
            await SetDemoAsync(agency.TenantId, false);
        }
    }

    private static object Dates(Guid listingId, DateOnly checkIn) =>
        new { listingId, checkIn = checkIn.ToString("yyyy-MM-dd"), checkOut = checkIn.AddDays(3).ToString("yyyy-MM-dd"), guests = 2, phone = "+2348066666666" };

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, body);
        Assert.Contains("demo_business", body);
    }

    private Task SetDemoAsync(Guid tenantId, bool demo) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, demo), Ct));

    /// <summary>Everyone the demo agency's rows name: members, enquirers, viewers, guests and reviewers.</summary>
    private Task<List<Guid>> UserIdsAsync(Guid tenantId) => api.WithDbAsync(async db =>
        (await db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == tenantId).Select(m => m.UserId).ToListAsync(Ct))
            .Concat(await db.Enquiries.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && e.UserId != null).Select(e => e.UserId!.Value).ToListAsync(Ct))
            .Concat(await db.Inspections.IgnoreQueryFilters().Where(i => i.TenantId == tenantId).Select(i => i.SeekerUserId).ToListAsync(Ct))
            .Concat(await db.Stays.IgnoreQueryFilters().Where(s => s.TenantId == tenantId).Select(s => s.GuestUserId).ToListAsync(Ct))
            .Concat(await db.AgentReviews.IgnoreQueryFilters().Where(r => r.TenantId == tenantId).Select(r => r.UserId).ToListAsync(Ct))
            .Where(id => db.Users.Any(u => u.Id == id)).Distinct().ToList());

    private Task<Dictionary<string, int>> SeekerCountsAsync(Guid seekerId) => api.WithDbAsync(async db => new Dictionary<string, int>
    {
        ["saved listings"] = await db.SavedListings.CountAsync(s => s.UserId == seekerId, Ct),
        ["saved searches"] = await db.SavedSearches.CountAsync(s => s.UserId == seekerId, Ct),
        ["alerting searches"] = await db.SavedSearches.CountAsync(s => s.UserId == seekerId && s.Frequency != AlertFrequency.Off, Ct),
        ["enquiries"] = await db.Enquiries.IgnoreQueryFilters().CountAsync(e => e.UserId == seekerId, Ct),
        ["viewings"] = await db.Inspections.IgnoreQueryFilters().CountAsync(i => i.SeekerUserId == seekerId, Ct),
        ["stays"] = await db.Stays.IgnoreQueryFilters().CountAsync(s => s.GuestUserId == seekerId, Ct),
    });

    private Task<Dictionary<string, int>> Counts(Guid t) => api.WithDbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var today = Today;
        var lagos = await db.Locations.Where(l => l.Slug == "lagos").Select(l => l.Id).SingleAsync(Ct);
        var abuja = await db.Locations.Where(l => l.Slug == "abuja").Select(l => l.Id).SingleAsync(Ct);
        var listings = db.Listings.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var stays = db.Stays.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var inspections = db.Inspections.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var boosts = db.Boosts.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var banners = db.BannerBookings.IgnoreQueryFilters().Where(x => x.TenantId == t);
        var enquiries = db.Enquiries.IgnoreQueryFilters().Where(x => x.TenantId == t);
        return new Dictionary<string, int>
        {
            ["agents"] = await db.AgentProfiles.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["listings"] = await listings.CountAsync(Ct),
            ["active listings"] = await listings.CountAsync(x => x.Status == ListingStatus.Active, Ct),
            ["pending listings"] = await listings.CountAsync(x => x.Status == ListingStatus.Pending || x.Status == ListingStatus.Hidden, Ct),
            ["rent"] = await listings.CountAsync(x => x.Purpose == ListingPurpose.Rent, Ct),
            ["sale"] = await listings.CountAsync(x => x.Purpose == ListingPurpose.Sale, Ct),
            ["short-lets"] = await listings.CountAsync(x => x.Purpose == ListingPurpose.ShortLet, Ct),
            ["lagos listings"] = await listings.CountAsync(x => db.Locations.Any(l => l.Id == x.LocationId && l.ParentId == lagos), Ct),
            ["abuja listings"] = await listings.CountAsync(x => db.Locations.Any(l => l.Id == x.LocationId && l.ParentId == abuja), Ct),
            ["rented or sold"] = await listings.CountAsync(x => x.Status == ListingStatus.Rented || x.Status == ListingStatus.Sold, Ct),
            ["tours"] = await listings.CountAsync(x => x.TourUrl != null, Ct),
            ["media"] = await db.ListingMedia.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["amenities"] = await db.ListingAmenities.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["costs"] = await db.ListingCosts.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["slots"] = await db.InspectionSlots.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["enquiries"] = await enquiries.CountAsync(Ct),
            ["enquiry statuses"] = await enquiries.Select(x => x.Status).Distinct().CountAsync(Ct),
            ["project enquiries"] = await enquiries.CountAsync(x => x.ProjectId != null, Ct),
            ["past viewings"] = await inspections.CountAsync(x => x.ScheduledAt < now && x.Status == InspectionStatus.Done, Ct),
            ["upcoming viewings"] = await inspections.CountAsync(x => x.ScheduledAt > now && (x.Status == InspectionStatus.Requested || x.Status == InspectionStatus.Confirmed), Ct),
            ["completed stays"] = await stays.CountAsync(x => x.Status == StayStatus.Completed, Ct),
            ["upcoming stays"] = await stays.CountAsync(x => x.Status == StayStatus.Confirmed && x.CheckIn > today, Ct),
            ["cancelled stays"] = await stays.CountAsync(x => x.Status == StayStatus.Cancelled, Ct),
            ["unpaid stays"] = await stays.CountAsync(x => x.PaidAt == null || x.Status == StayStatus.Pending || x.Status == StayStatus.Expired, Ct),
            ["stay blocks"] = await db.StayBlocks.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["stat days"] = await db.ListingStats.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["active boosts"] = await boosts.CountAsync(x => x.Status == BoostStatus.Active, Ct),
            ["expired boosts"] = await boosts.CountAsync(x => x.Status == BoostStatus.Expired && x.PaidAt != null, Ct),
            ["pending boosts"] = await boosts.CountAsync(x => x.Status == BoostStatus.Pending, Ct),
            ["approved banners"] = await banners.CountAsync(x => x.Status == BannerStatus.Approved && x.PaidAt != null, Ct),
            ["live or open banners"] = await banners.CountAsync(x => x.EndsOn > today || x.Status == BannerStatus.Pending || x.Status == BannerStatus.InReview, Ct),
            ["banner stat days"] = await db.BannerStats.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["reviews"] = await db.AgentReviews.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == ReviewStatus.Published, Ct),
            ["approved verifications"] = await db.VerificationRequests.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == VerificationStatus.Approved, Ct),
            ["projects"] = await db.DevelopmentProjects.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == ProjectStatus.Active, Ct),
            ["project units"] = await listings.CountAsync(x => x.ProjectId != null, Ct),
            ["project photos"] = await db.ProjectMedia.IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == MediaStatus.Ready, Ct),
            ["earnings"] = await db.Earnings.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
        };
    });
}
