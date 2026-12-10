using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Property;
using Saas.Domain.Courses;
using Saas.Domain.Property;
using Saas.Infrastructure.Demo;

namespace Saas.IntegrationTests;

/// <summary>
/// Demo businesses run on production: their content stays out of every cross-business public list (search, featured, area guides,
/// projects, banners, the marketplace, sitemap lists, search alerts) for the public, while a demo user, a member of that demo business
/// and a platform admin still see it, and its own pages (by slug) open for everyone.
/// </summary>
[Collection(nameof(DemoCollection))]
public sealed class DemoPublicHidingTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private Task SetDemoAsync(Guid tenantId) =>
        api.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsDemo, true), Ct));

    /// <summary>A seeker account flagged as a demo account (users.is_demo), as the seeder makes them.</summary>
    private async Task<HttpClient> DemoUserAsync(string name)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}@example.com";
        var client = await kit.SeekerAsync(name, email);
        await api.WithDbAsync(db => db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDemo, true), Ct));
        return client;
    }

    private async Task<HttpClient> LoginAsync(string email, string password, string product)
    {
        var client = api.CreateClient();
        var auth = await Json(await client.PostAsJsonAsync("/api/auth/login", new { email, password, product }, Ct));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    private static IEnumerable<string?> AgencySlugs(JsonElement cards) => cards.EnumerateArray().Select(c => c.GetProperty("agencySlug").GetString());

    [Fact]
    public async Task Property_lists_hide_a_demo_agency_from_the_public_but_not_from_its_owner_demo_users_or_admins()
    {
        await DemoTestKit.EnsureOwnerAsync(api);
        var seeded = await DemoTestKit.SeedAsync(api, "property");
        var demoTenant = Assert.Single(seeded.TenantIds);
        try
        {
            var real = await kit.AgencyAsync("Hiding Real Agency", verified: true);
            var realListing = await kit.LiveListingAsync(real.Client, await kit.ListingBodyAsync(title: "Real hiding flat in Lekki"));
            var now = DateTimeOffset.UtcNow;
            await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().Where(l => l.Id == realListing)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.FeaturedUntil, now.AddDays(3)), Ct));

            var (demoSlug, demoListing, demoProject, demoArea) = await api.WithDbAsync(async db =>
            {
                var slug = await db.AgencyProfiles.IgnoreQueryFilters().Where(a => a.TenantId == demoTenant).Select(a => a.Slug).SingleAsync(Ct);
                var featured = await db.Listings.IgnoreQueryFilters().FirstAsync(l => l.TenantId == demoTenant && l.Status == ListingStatus.Active && l.FeaturedUntil > now, Ct);
                var project = await db.DevelopmentProjects.IgnoreQueryFilters().FirstAsync(p => p.TenantId == demoTenant && p.Status == ProjectStatus.Active, Ct);
                var area = await db.Locations.Where(l => l.Id == featured.LocationId).Select(l => l.Slug).SingleAsync(Ct);
                return (slug, featured, project, area);
            });
            var realSlug = await api.WithDbAsync(db => db.AgencyProfiles.IgnoreQueryFilters().Where(a => a.TenantId == real.TenantId).Select(a => a.Slug).SingleAsync(Ct));

            var anon = api.CreateClient();
            var owner = await LoginAsync(DemoTestKit.OwnerEmail, "owner-password-123", "property");
            var demoUser = await DemoUserAsync("Hiding Demo Seeker");
            var admin = await kit.AdminAsync();
            var stranger = await kit.SeekerAsync("Hiding Real Seeker");

            // Search (the cards and every map pin), featured, projects and the area guide.
            int? publicAreaCount = null;
            foreach (var (client, sees) in new[] { (anon, false), (stranger, false), (real.Client, false), (owner, true), (demoUser, true), (admin, true) })
            {
                var search = await Json(await client.GetAsync("/api/listings?sort=newest&pageSize=48", Ct));
                var pins = search.GetProperty("pins").EnumerateArray().Select(p => p.GetProperty("agencySlug").GetString()).ToList();
                Assert.Contains(realSlug, pins);
                Assert.Equal(sees, pins.Contains(demoSlug));
                Assert.Equal(sees, AgencySlugs(search.GetProperty("items").GetProperty("items")).Contains(demoSlug));

                var featured = await Json(await client.GetAsync("/api/listings/featured", Ct));
                Assert.Contains(featured.EnumerateArray(), c => c.GetProperty("id").GetGuid() == realListing);
                Assert.Equal(sees, featured.EnumerateArray().Any(c => c.GetProperty("id").GetGuid() == demoListing.Id));

                var projects = await Json(await client.GetAsync("/api/projects?pageSize=48", Ct));
                Assert.Equal(sees, projects.GetProperty("items").EnumerateArray().Any(p => p.GetProperty("id").GetGuid() == demoProject.Id));

                var area = await Json(await client.GetAsync($"/api/areas/{demoArea}", Ct));
                Assert.Equal(sees, AgencySlugs(area.GetProperty("latest")).Contains(demoSlug));
                var count = area.GetProperty("activeCount").GetInt32();
                publicAreaCount ??= count; // the anonymous caller comes first
                Assert.Equal(sees, count > publicAreaCount);
            }

            // A real listing's "similar" row never offers the demo agency's listings to the public.
            var realTitleSlug = await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().Where(l => l.Id == realListing).Select(l => l.Slug).SingleAsync(Ct));
            var realPage = await Json(await anon.GetAsync($"/api/listings/{realSlug}/{realTitleSlug}", Ct));
            Assert.DoesNotContain(demoSlug, AgencySlugs(realPage.GetProperty("similar")));

            // Direct pages keep working for everyone, so the owner can test them by link.
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/listings/{demoSlug}/{demoListing.Slug}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/agencies/{demoSlug}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/projects/{demoSlug}/{demoProject.Slug}", Ct)).StatusCode);

            // A demo project's enquiry makes no partner leads, as a demo listing's doesn't.
            var partner = await api.WithDbAsync(async db =>
            {
                var p = new Partner { Name = "Hiding Lender", ContactEmail = $"lender-{Guid.NewGuid():N}@partners.example.com", Categories = [PartnerCategory.Mortgage] };
                db.Partners.Add(p);
                await db.SaveChangesAsync(Ct);
                return p;
            });
            try
            {
                (await stranger.PostAsJsonAsync($"/api/projects/{demoProject.Id}/enquiries",
                    new { name = "Real Seeker", phone = "08031234567", partnerOffers = new[] { "Mortgage" } }, Ct)).EnsureSuccessStatusCode();
                (await stranger.PostAsJsonAsync($"/api/listings/{demoListing.Id}/enquiries",
                    new { name = "Real Seeker", phone = "08031234567", partnerOffers = new[] { "Mortgage" } }, Ct)).EnsureSuccessStatusCode();
                Assert.False(await api.WithDbAsync(db => db.PartnerLeads.AnyAsync(l => l.PartnerId == partner.Id, Ct)));
                Assert.False(await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AnyAsync(n => n.Recipient == partner.ContactEmail, Ct)));
            }
            finally
            {
                await api.WithDbAsync(db => db.Partners.Where(p => p.Id == partner.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Active, false), Ct));
            }

            // Daily digests: the public's searches never carry the demo agency's listings; a demo user's do.
            var strangerEmail = (await Json(await stranger.GetAsync("/api/me", Ct))).GetProperty("user").GetProperty("email").GetString()!;
            var demoEmail = (await Json(await demoUser.GetAsync("/api/me", Ct))).GetProperty("user").GetProperty("email").GetString()!;
            foreach (var client in new[] { stranger, demoUser })
                (await client.PostAsJsonAsync("/api/me/saved-searches", new { name = "Hiding digest", frequency = "Daily", filter = new { purpose = "Rent" } }, Ct))
                    .EnsureSuccessStatusCode();
            await api.WithDbAsync(db => db.SavedSearches.Where(s => s.Name == "Hiding digest")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSentAt, DateTimeOffset.UtcNow.AddDays(-400)), Ct));
            using (var scope = api.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<PropertyJobs>().SendDailyDigestsAsync(DateTimeOffset.UtcNow, Ct);
            var digests = await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
                .Where(n => n.TemplateKey == "search.digest" && (n.Recipient == strangerEmail || n.Recipient == demoEmail)).ToListAsync(Ct));
            var strangerDigest = Assert.Single(digests, n => n.Recipient == strangerEmail).Payload["listings"];
            Assert.Contains($"/listings/{realSlug}/", strangerDigest);
            Assert.DoesNotContain($"/listings/{demoSlug}/", strangerDigest);
            Assert.Contains($"/listings/{demoSlug}/", Assert.Single(digests, n => n.Recipient == demoEmail).Payload["listings"]);

            // Instant alerts: a demo agency's new listing alerts no one from the public.
            var instantPrice = Random.Shared.NextInt64(100_000, 900_000) * 10_000_00 + 7;
            foreach (var client in new[] { stranger, demoUser })
                (await client.PostAsJsonAsync("/api/me/saved-searches", new
                {
                    name = "Hiding instant", frequency = "Instant", filter = new { minPrice = instantPrice, maxPrice = instantPrice },
                }, Ct)).EnsureSuccessStatusCode();
            var demoTwo = await kit.AgencyAsync("Hiding Instant Demo", verified: true);
            await SetDemoAsync(demoTwo.TenantId);
            await kit.LiveListingAsync(demoTwo.Client, await kit.ListingBodyAsync(title: "Demo instant flat", price: instantPrice));
            var alerts = await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
                .Where(n => n.TemplateKey == "search.alert" && (n.Recipient == strangerEmail || n.Recipient == demoEmail)).ToListAsync(Ct));
            Assert.Equal([demoEmail], alerts.Where(n => n.Payload["listing"] == "Demo instant flat").Select(n => n.Recipient));
        }
        finally
        {
            using var scope = api.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<DemoDataService>().RemoveAsync("property", Ct);
        }
    }

    [Fact]
    public async Task The_course_marketplace_hides_a_demo_academy_but_its_course_page_still_opens()
    {
        var courses = new CourseFlowTests(api);
        var marker = $"Hidingmarker{Guid.NewGuid():N}"[..20];
        var (realTutor, realTenant) = await courses.TutorAsync("HidingReal");
        var (demoTutor, demoTenant) = await courses.TutorAsync("HidingDemo");
        var realCourse = await courses.CreateCourseAsync(realTutor, $"{marker} real spreadsheets", 1_000_000);
        var demoCourse = await courses.CreateCourseAsync(demoTutor, $"{marker} demo spreadsheets", 1_000_000);
        await api.WithDbAsync(db => db.Courses.IgnoreQueryFilters().Where(c => c.Id == realCourse || c.Id == demoCourse).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Status, CourseStatus.Published).SetProperty(c => c.PublishedAt, DateTimeOffset.UtcNow)
            .SetProperty(c => c.ListOnMarketplace, true).SetProperty(c => c.MarketplaceStatus, MarketplaceStatus.Approved), Ct));
        await SetDemoAsync(demoTenant);

        var anon = api.CreateClient();
        var learner = await courses.LearnerAsync("HidingLearner");
        var demoUser = await DemoUserAsync("Hiding Demo Learner");
        var admin = await kit.AdminAsync();
        foreach (var (client, sees) in new[] { (anon, false), (learner, false), (realTutor, false), (demoTutor, true), (demoUser, true), (admin, true) })
        {
            foreach (var sort in new[] { "newest", "popular" })
            {
                var page = await Json(await client.GetAsync($"/api/catalog/courses?q={marker}&sort={sort}", Ct));
                var ids = page.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
                Assert.Contains(realCourse, ids);
                Assert.Equal(sees, ids.Contains(demoCourse));
                Assert.Equal(sees ? 2 : 1, page.GetProperty("total").GetInt32());
            }
        }

        var (academy, slug) = await api.WithDbAsync(async db => (
            await db.Academies.IgnoreQueryFilters().Where(a => a.TenantId == demoTenant).Select(a => a.Slug).SingleAsync(Ct),
            await db.Courses.IgnoreQueryFilters().Where(c => c.Id == demoCourse).Select(c => c.Slug).SingleAsync(Ct)));
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/catalog/courses/{academy}/{slug}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync($"/api/catalog/academies/{academy}", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("stores")]
    [InlineData("book")]
    public async Task Sitemap_lists_leave_demo_businesses_out_for_the_public_and_never_cache_a_demo_answer(string list)
    {
        string realSlug, demoSlug;
        HttpClient demoOwner;
        if (list == "stores")
        {
            var (realSeller, realAuth) = await api.SignupAsync("HidingRealShop");
            var (demoSeller, demoAuth) = await api.SignupAsync("HidingDemoShop");
            foreach (var seller in new[] { realSeller, demoSeller })
                (await seller.PostAsJsonAsync("/api/products", new { name = "Zobo", priceMinor = 50_000, inStock = true, isActive = true }, Ct)).EnsureSuccessStatusCode();
            var realTenant = realAuth.GetProperty("tenant").GetProperty("id").GetGuid();
            var demoTenant = demoAuth.GetProperty("tenant").GetProperty("id").GetGuid();
            await SetDemoAsync(demoTenant);
            realSlug = await api.WithDbAsync(db => db.Stores.IgnoreQueryFilters().Where(s => s.TenantId == realTenant).Select(s => s.Slug).SingleAsync(Ct));
            demoSlug = await api.WithDbAsync(db => db.Stores.IgnoreQueryFilters().Where(s => s.TenantId == demoTenant).Select(s => s.Slug).SingleAsync(Ct));
            demoOwner = demoSeller;
        }
        else
        {
            async Task<(HttpClient, Guid)> SalonAsync(string name)
            {
                var client = api.CreateClient();
                var auth = await Json(await api.SignUpAsync(client, "/api/auth/signup", new
                {
                    fullName = $"{name} Owner", email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com", password = "orchid-lantern-73",
                    country = "NG", product = "bookings", businessName = $"{name} Salon",
                }, Ct));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
                return (client, auth.GetProperty("tenant").GetProperty("id").GetGuid());
            }
            var (_, realTenant) = await SalonAsync("HidingReal");
            var (demoClient, demoTenant) = await SalonAsync("HidingDemo");
            await SetDemoAsync(demoTenant);
            realSlug = await api.WithDbAsync(db => db.BookingBusinesses.IgnoreQueryFilters().Where(b => b.TenantId == realTenant).Select(b => b.Slug).SingleAsync(Ct));
            demoSlug = await api.WithDbAsync(db => db.BookingBusinesses.IgnoreQueryFilters().Where(b => b.TenantId == demoTenant).Select(b => b.Slug).SingleAsync(Ct));
            demoOwner = demoClient;
        }

        // A page size no other test asks for, so nothing cached before this test answers it.
        var url = $"/api/public/{list}?page=1&pageSize={Random.Shared.Next(700, 999)}";
        async Task<List<string?>> SlugsAsync(HttpClient client) =>
            (await Json(await client.GetAsync(url, Ct))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()).ToList();

        // The demo owner first: their answer has the demo business and must not be what the public is then served.
        var ownerSees = await SlugsAsync(demoOwner);
        Assert.Contains(demoSlug, ownerSees);
        Assert.Contains(realSlug, ownerSees);
        var anon = api.CreateClient();
        for (var i = 0; i < 2; i++) // the second from the cache
        {
            var publicSees = await SlugsAsync(anon);
            Assert.Contains(realSlug, publicSees);
            Assert.DoesNotContain(demoSlug, publicSees);
        }
        Assert.Contains(demoSlug, await SlugsAsync(await DemoUserAsync("Hiding Sitemap Demo")));

        // The demo business's own page opens for anyone.
        var page = list == "stores" ? $"/api/public/stores/{demoSlug}" : $"/api/public/book/{demoSlug}";
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync(page, Ct)).StatusCode);
    }
}
