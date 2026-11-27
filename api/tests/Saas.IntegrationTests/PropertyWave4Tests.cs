using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Property;
using Saas.Infrastructure.Property;
using static Saas.IntegrationTests.PropertyKit;

namespace Saas.IntegrationTests;

/// <summary>Wave 4 (4d): embedded video and 3D tours on listings, and developer project pages.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PropertyWave4Tests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    // ---------------- Video and 3D tours ----------------

    [Fact]
    public async Task YouTube_and_Matterport_links_are_stored_as_provider_and_id_and_embedded_on_the_listing_page()
    {
        var agency = await kit.AgencyAsync("Tour Agency", verified: true);
        var body = await kit.ListingBodyAsync(title: "Toured flat");
        body["videoUrl"] = "https://youtu.be/dQw4w9WgXcQ?si=tracking";
        body["tourUrl"] = "https://my.matterport.com/show/?m=SxQL3iGyoDo&play=1";
        var created = await kit.CreateListingAsync(agency.Client, body);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", created.GetProperty("videoUrl").GetString()); // normalised
        Assert.Equal("https://my.matterport.com/show/?m=SxQL3iGyoDo", created.GetProperty("tourUrl").GetString());
        var id = created.GetProperty("id").GetGuid();
        (await kit.SubmitAsync(agency.Client, id)).EnsureSuccessStatusCode();

        var stored = await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().SingleAsync(l => l.Id == id, Ct));
        Assert.Equal((EmbedProvider.YouTube, "dQw4w9WgXcQ"), (stored.VideoProvider, stored.VideoId));
        Assert.Equal((EmbedProvider.Matterport, "SxQL3iGyoDo"), (stored.TourProvider, stored.TourId));

        var page = await PublicListingAsync(agency, created);
        var video = page.GetProperty("video");
        Assert.Equal("YouTube", video.GetProperty("provider").GetString());
        Assert.Equal("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", video.GetProperty("embedUrl").GetString());
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", video.GetProperty("watchUrl").GetString());
        var tour = page.GetProperty("tour");
        Assert.Equal("Matterport", tour.GetProperty("provider").GetString());
        Assert.Equal("https://my.matterport.com/show/?m=SxQL3iGyoDo", tour.GetProperty("embedUrl").GetString());
    }

    [Fact]
    public async Task Shorts_and_Vimeo_links_embed_and_other_hosts_stay_plain_links()
    {
        var agency = await kit.AgencyAsync("Shorts Agency", verified: true);
        var body = await kit.ListingBodyAsync(title: "Shorts flat");
        body["videoUrl"] = "https://www.youtube.com/shorts/dQw4w9WgXcQ";
        body["tourUrl"] = "https://kuula.co/share/collection/7abcd";
        var created = await kit.CreateListingAsync(agency.Client, body);
        (await kit.SubmitAsync(agency.Client, created.GetProperty("id").GetGuid())).EnsureSuccessStatusCode();

        var page = await PublicListingAsync(agency, created);
        Assert.Equal("dQw4w9WgXcQ", page.GetProperty("video").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("tour").ValueKind); // never embedded
        Assert.Equal("https://kuula.co/share/collection/7abcd", page.GetProperty("tourUrl").GetString()); // still a link

        body["videoUrl"] = "https://vimeo.com/76979871/ab12cd34ef";
        body["tourUrl"] = "https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ";
        var updated = await agency.Client.PutAsJsonAsync($"/api/property/listings/{created.GetProperty("id").GetGuid()}", body, Ct);
        updated.EnsureSuccessStatusCode();
        page = await PublicListingAsync(agency, created);
        Assert.Equal("https://player.vimeo.com/video/76979871?dnt=1&h=ab12cd34ef", page.GetProperty("video").GetProperty("embedUrl").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("tour").ValueKind);
    }

    [Fact]
    public async Task A_YouTube_link_that_is_not_a_video_is_refused_and_removing_a_link_clears_the_embed()
    {
        var agency = await kit.AgencyAsync("Channel Agency", verified: true);
        var body = await kit.ListingBodyAsync(title: "Channel flat");
        body["videoUrl"] = "https://www.youtube.com/@someagency";
        var refused = await agency.Client.PostAsJsonAsync("/api/property/listings", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("videoUrl", await refused.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);

        body["videoUrl"] = "https://youtu.be/dQw4w9WgXcQ";
        var created = await kit.CreateListingAsync(agency.Client, body);
        var id = created.GetProperty("id").GetGuid();
        body["videoUrl"] = null;
        (await agency.Client.PutAsJsonAsync($"/api/property/listings/{id}", body, Ct)).EnsureSuccessStatusCode();
        var stored = await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().SingleAsync(l => l.Id == id, Ct));
        Assert.Equal((null, null, null), (stored.VideoUrl, stored.VideoProvider, stored.VideoId));
    }

    // ---------------- Developer projects ----------------

    private async Task<Agency> DeveloperAsync(string name, bool verified = false, string plan = "pro")
    {
        var agency = await kit.AgencyAsync(name, verified);
        if (plan != "free") await api.MakeProAsync(agency.TenantId, Products.Property, plan);
        return agency;
    }

    private async Task<Dictionary<string, object?>> ProjectBodyAsync(string name = "Palm Grove Estate") => new()
    {
        ["name"] = name, ["description"] = "A gated estate of terraces and detached duplexes, ten minutes from the Lekki toll gate.",
        ["locationId"] = await kit.LocationAsync("lekki-lagos"), ["address"] = "Off Orchid Road", ["lat"] = 6.43, ["lng"] = 3.52, ["stage"] = "UnderConstruction",
        ["phases"] = new object[]
        {
            new { name = "Phase 1", status = "Completed", completion = "Q2 2026", description = "40 terraces handed over." },
            new { name = "Phase 2", status = "UnderConstruction", completion = "Q4 2027" },
        },
        ["houseTypes"] = new object[]
        {
            new { name = "4-bed terrace", bedrooms = 4, sizeSqm = 220, priceMinor = 85_000_000_00L, unitsAvailable = 12 },
            new { name = "5-bed detached duplex", bedrooms = 5, sizeSqm = 350, priceMinor = 150_000_000_00L },
        },
        ["paymentPlans"] = new object[]
        {
            new { name = "Outright", depositPercent = 100, months = 0, note = "5% discount" },
            new { name = "18 months", depositPercent = 30, months = 18 },
        },
    };

    private async Task<JsonElement> CreateProjectAsync(HttpClient client, Dictionary<string, object?>? body = null)
    {
        var response = await client.PostAsJsonAsync("/api/property/projects", body ?? await ProjectBodyAsync(), Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    private async Task<string> SlugOfAsync(Agency agency) =>
        (await Json(await agency.Client.GetAsync("/api/property/profile/agency", Ct))).GetProperty("slug").GetString()!;

    private async Task<HttpResponseMessage> PublicProjectAsync(string agencySlug, string projectSlug) =>
        await api.CreateClient().GetAsync($"/api/projects/{agencySlug}/{projectSlug}", Ct);

    private async Task<JsonElement> PublicListingAsync(Agency agency, JsonElement listing)
    {
        var response = await api.CreateClient().GetAsync($"/api/listings/{await SlugOfAsync(agency)}/{listing.GetProperty("slug").GetString()}", Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    [Fact]
    public async Task Free_plan_has_no_project_pages()
    {
        var agency = await DeveloperAsync("Free Developer", verified: true, plan: "free");
        var response = await agency.Client.PostAsJsonAsync("/api/property/projects", await ProjectBodyAsync(), Ct);
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
    }

    [Fact]
    public async Task Unverified_developer_project_waits_for_a_moderator_then_goes_public()
    {
        var dev = await DeveloperAsync("Palm Developers");
        var project = await CreateProjectAsync(dev.Client);
        Assert.Equal("Draft", project.GetProperty("status").GetString());
        Assert.Equal(2, project.GetProperty("houseTypes").GetArrayLength());
        var id = project.GetProperty("id").GetGuid();
        var slug = project.GetProperty("slug").GetString()!;
        var agencySlug = await SlugOfAsync(dev);

        Assert.Equal(HttpStatusCode.NotFound, (await PublicProjectAsync(agencySlug, slug)).StatusCode); // drafts aren't public
        var submitted = await Json(await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct));
        Assert.Equal("Pending", submitted.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await PublicProjectAsync(agencySlug, slug)).StatusCode);

        var admin = await kit.AdminAsync();
        var queue = await Json(await admin.GetAsync("/api/admin/property/projects", Ct));
        Assert.Contains(queue.EnumerateArray(), p => p.GetProperty("projectId").GetGuid() == id);
        var rejectWithoutNote = await admin.PostAsJsonAsync($"/api/admin/property/projects/{id}/decision", new { approve = false }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejectWithoutNote.StatusCode);
        (await admin.PostAsJsonAsync($"/api/admin/property/projects/{id}/decision", new { approve = true }, Ct)).EnsureSuccessStatusCode();
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "project.approved" && n.Recipient == dev.Email, Ct)));

        var page = await PublicProjectAsync(agencySlug, slug);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var detail = await Json(page);
        Assert.Equal("Palm Grove Estate", detail.GetProperty("name").GetString());
        Assert.Equal("UnderConstruction", detail.GetProperty("stage").GetString());
        Assert.Equal(85_000_000_00L, detail.GetProperty("fromPriceMinor").GetInt64());
        Assert.Equal(30, detail.GetProperty("paymentPlans")[1].GetProperty("depositPercent").GetInt32());
        Assert.Equal(18, detail.GetProperty("paymentPlans")[1].GetProperty("months").GetInt32());
        Assert.Equal("Q4 2027", detail.GetProperty("phases")[1].GetProperty("completion").GetString());
        Assert.Equal(agencySlug, detail.GetProperty("agency").GetProperty("slug").GetString());

        var list = await Json(await api.CreateClient().GetAsync("/api/projects?location=lekki-lagos&pageSize=48", Ct));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), p => p.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Rejected_project_needs_changes_and_verification_releases_waiting_projects()
    {
        var dev = await DeveloperAsync("Waiting Developers");
        var id = (await CreateProjectAsync(dev.Client)).GetProperty("id").GetGuid();
        (await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct)).EnsureSuccessStatusCode();
        var admin = await kit.AdminAsync();
        (await admin.PostAsJsonAsync($"/api/admin/property/projects/{id}/decision", new { approve = false, note = "Add real photos." }, Ct)).EnsureSuccessStatusCode();
        var rejected = await Json(await dev.Client.GetAsync($"/api/property/projects/{id}", Ct));
        Assert.Equal(("Rejected", "Add real photos."), (rejected.GetProperty("status").GetString(), rejected.GetProperty("moderationNote").GetString()));

        (await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct)).EnsureSuccessStatusCode();
        // Verifying the agency puts projects that were only waiting on it live, as it does listings.
        await api.WithDbAsync(async db =>
        {
            var userId = await db.Users.Where(u => u.Email == dev.Email).Select(u => u.Id).SingleAsync(Ct);
            db.VerificationRequests.Add(new VerificationRequest { TenantId = dev.TenantId, Kind = AgencyKind.Developer, SubmittedBy = userId });
            return await db.SaveChangesAsync(Ct);
        });
        var verification = (await Json(await admin.GetAsync("/api/admin/property/verifications?status=Pending", Ct))).EnumerateArray()
            .Single(v => v.GetProperty("tenantId").GetGuid() == dev.TenantId).GetProperty("id").GetGuid();
        (await admin.PostAsJsonAsync($"/api/admin/property/verifications/{verification}/decision", new { approve = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Active", (await Json(await dev.Client.GetAsync($"/api/property/projects/{id}", Ct))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Verified_developer_goes_live_at_once_within_the_plan_limit()
    {
        var dev = await DeveloperAsync("Quick Developers", verified: true);
        var first = (await CreateProjectAsync(dev.Client)).GetProperty("id").GetGuid();
        var live = await Json(await dev.Client.PostAsync($"/api/property/projects/{first}/submit", null, Ct));
        Assert.Equal("Active", live.GetProperty("status").GetString());

        // Pro allows one project page; a second can be drafted but not published.
        var second = (await CreateProjectAsync(dev.Client, await ProjectBodyAsync("Second Estate"))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.PaymentRequired, (await dev.Client.PostAsync($"/api/property/projects/{second}/submit", null, Ct)).StatusCode);

        var usage = await Json(await dev.Client.GetAsync("/api/billing", Ct));
        Assert.Contains("projects", usage.ToString());
    }

    [Fact]
    public async Task Project_enquiries_reach_the_developer_inbox_and_the_seekers_list()
    {
        var dev = await DeveloperAsync("Lead Developers", verified: true);
        var project = await CreateProjectAsync(dev.Client);
        var id = project.GetProperty("id").GetGuid();
        (await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct)).EnsureSuccessStatusCode();

        var seeker = await kit.SeekerAsync("Estate Buyer");
        var sent = await seeker.PostAsJsonAsync($"/api/projects/{id}/enquiries",
            new { name = "Ada Obi", phone = "+2348022222222", email = "ada@example.com", message = "Is the 18-month plan open for the 4-bed terrace?" }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);

        var inbox = await Json(await dev.Client.GetAsync("/api/property/enquiries", Ct));
        var lead = inbox.EnumerateArray().Single();
        Assert.Equal(id, lead.GetProperty("projectId").GetGuid());
        Assert.Equal(JsonValueKind.Null, lead.GetProperty("listingId").ValueKind);
        Assert.Equal("Palm Grove Estate", lead.GetProperty("listingTitle").GetString());
        Assert.True(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.TemplateKey == "enquiry.new" && n.Recipient == dev.Email, Ct)));

        var mine = await Json(await seeker.GetAsync("/api/me/enquiries", Ct));
        Assert.EndsWith($"/projects/{await SlugOfAsync(dev)}/{project.GetProperty("slug").GetString()}", mine[0].GetProperty("listingUrl").GetString());

        // A draft project takes no enquiries.
        var draft = (await CreateProjectAsync(dev.Client, await ProjectBodyAsync("Draft Estate"))).GetProperty("id").GetGuid();
        var refused = await api.CreateClient().PostAsJsonAsync($"/api/projects/{draft}/enquiries", new { name = "X", phone = "+2348033333333" }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task Another_agency_cannot_see_edit_or_link_to_my_project()
    {
        var dev = await DeveloperAsync("Private Developers", verified: true);
        var id = (await CreateProjectAsync(dev.Client)).GetProperty("id").GetGuid();
        var other = await DeveloperAsync("Nosy Agency", verified: true);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/property/projects/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/property/projects/{id}", await ProjectBodyAsync(), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/property/projects/{id}", Ct)).StatusCode);
        Assert.Empty((await Json(await other.Client.GetAsync("/api/property/projects", Ct))).EnumerateArray());

        var body = await kit.ListingBodyAsync(title: "Unit in someone else's estate");
        body["projectId"] = id;
        var linked = await other.Client.PostAsJsonAsync("/api/property/listings", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, linked.StatusCode);
        Assert.Contains("projectId", await linked.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Listings_link_to_a_live_project_both_ways()
    {
        var dev = await DeveloperAsync("Linked Developers", verified: true);
        var project = await CreateProjectAsync(dev.Client);
        var projectId = project.GetProperty("id").GetGuid();
        (await dev.Client.PostAsync($"/api/property/projects/{projectId}/submit", null, Ct)).EnsureSuccessStatusCode();

        var body = await kit.ListingBodyAsync(title: "4-bed terrace in Palm Grove", purpose: ListingPurpose.Sale, price: 85_000_000_00);
        body["projectId"] = projectId;
        var listing = await kit.CreateListingAsync(dev.Client, body);
        Assert.Equal(projectId, listing.GetProperty("projectId").GetGuid());
        (await kit.SubmitAsync(dev.Client, listing.GetProperty("id").GetGuid())).EnsureSuccessStatusCode();

        var page = await PublicListingAsync(dev, listing);
        Assert.Equal("Palm Grove Estate", page.GetProperty("project").GetProperty("name").GetString());

        var detail = await Json(await PublicProjectAsync(await SlugOfAsync(dev), project.GetProperty("slug").GetString()!));
        Assert.Contains(detail.GetProperty("listings").EnumerateArray(), l => l.GetProperty("id").GetGuid() == listing.GetProperty("id").GetGuid());

        // Deleting the project unlinks the listing; the listing stays live.
        (await dev.Client.DeleteAsync($"/api/property/projects/{projectId}", Ct)).EnsureSuccessStatusCode();
        page = await PublicListingAsync(dev, listing);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("project").ValueKind);
    }

    [Fact]
    public async Task Progress_photos_go_through_the_photo_pipeline_and_the_brochure_must_be_a_pdf()
    {
        var dev = await DeveloperAsync("Gallery Developers", verified: true);
        var project = await CreateProjectAsync(dev.Client);
        var id = project.GetProperty("id").GetGuid();

        var form = new MultipartFormDataContent { { new ByteArrayContent(PropertyMediaTests.Photo(3)), "file", "site.png" } };
        var uploaded = await Json(await dev.Client.PostAsync($"/api/property/projects/{id}/media", form, Ct));
        Assert.Equal("Processing", uploaded.GetProperty("status").GetString());
        // Photos must be ready before the project goes out.
        Assert.Equal(HttpStatusCode.BadRequest, (await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct)).StatusCode);

        using (var scope = api.Services.CreateScope())
        {
            var processor = ActivatorUtilities.CreateInstance<PhotoProcessor>(scope.ServiceProvider);
            while (await processor.ProcessNextAsync(Ct)) { }
        }
        var media = (await Json(await dev.Client.GetAsync($"/api/property/projects/{id}", Ct))).GetProperty("media")[0];
        Assert.Equal("Ready", media.GetProperty("status").GetString());
        var card = await api.CreateClient().GetAsync(new Uri(media.GetProperty("cardUrl").GetString()!).PathAndQuery, Ct);
        Assert.Equal("image/webp", card.Content.Headers.ContentType?.MediaType);

        var notPdf = new MultipartFormDataContent { { new ByteArrayContent(PropertyMediaTests.Photo(4)), "file", "brochure.pdf" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await dev.Client.PostAsync($"/api/property/projects/{id}/brochure", notPdf, Ct)).StatusCode);
        var pdf = new MultipartFormDataContent { { new ByteArrayContent("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF"u8.ToArray()), "file", "Palm Grove brochure.pdf" } };
        var withBrochure = await Json(await dev.Client.PostAsync($"/api/property/projects/{id}/brochure", pdf, Ct));
        var brochureUrl = withBrochure.GetProperty("brochureUrl").GetString()!;
        Assert.EndsWith(".pdf", brochureUrl);

        (await dev.Client.PostAsync($"/api/property/projects/{id}/submit", null, Ct)).EnsureSuccessStatusCode();
        var detail = await Json(await PublicProjectAsync(await SlugOfAsync(dev), project.GetProperty("slug").GetString()!));
        Assert.Equal(1, detail.GetProperty("photos").GetArrayLength());
        Assert.Equal(brochureUrl, detail.GetProperty("brochureUrl").GetString());
        var file = await api.CreateClient().GetAsync(new Uri(brochureUrl).PathAndQuery, Ct);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task House_types_and_payment_plans_are_validated()
    {
        var dev = await DeveloperAsync("Sloppy Developers", verified: true);
        var body = await ProjectBodyAsync();
        body["paymentPlans"] = new object[] { new { name = "Odd", depositPercent = 130, months = 400 } };
        body["houseTypes"] = new object[] { new { name = "", bedrooms = 3, priceMinor = 0L } };
        var response = await dev.Client.PostAsJsonAsync("/api/property/projects", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("paymentPlans[0].DepositPercent", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("houseTypes[0].PriceMinor", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Plans_get_the_project_limit_from_the_data_migration()
    {
        await api.WithDbAsync(async db =>
        {
            foreach (var plan in await db.Plans.Where(p => p.Product == Products.Property).ToListAsync(Ct))
            {
                plan.Limits.Remove(LimitKeys.Projects);
                plan.Features.RemoveAll(f => f.Contains("project page"));
                db.Entry(plan).Property(p => p.Limits).IsModified = true;
                db.Entry(plan).Property(p => p.Features).IsModified = true;
            }
            return await db.SaveChangesAsync(Ct);
        });
        await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Saas.Infrastructure.Persistence.Migrations.PropertyWave4.PlansSql, Ct));
        await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Saas.Infrastructure.Persistence.Migrations.PropertyWave4.PlansSql, Ct)); // twice

        var plans = await api.WithDbAsync(db => db.Plans.AsNoTracking().Where(p => p.Product == Products.Property).ToListAsync(Ct));
        Assert.Equal(0, plans.Single(p => p.Code == "free").Limit(LimitKeys.Projects));
        Assert.Equal(1, plans.Single(p => p.Code == "pro").Limit(LimitKeys.Projects));
        Assert.Equal(10, plans.Single(p => p.Code == "agency").Limit(LimitKeys.Projects));
        Assert.Single(plans.Single(p => p.Code == "agency").Features, f => f.Contains("project page"));
        Assert.DoesNotContain(plans.Single(p => p.Code == "free").Features, f => f.Contains("project page"));
    }
}
