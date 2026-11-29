using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static Saas.IntegrationTests.PropertyKit;

namespace Saas.IntegrationTests;

/// <summary>Wave 4 (4d): seekers opt in to partner offers; approved partners get exactly what was shared; consents can be withdrawn.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PropertyPartnerTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    private async Task<(Guid Id, string Email)> PartnerAsync(HttpClient admin, string name, string[] categories, bool active = true)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}@partners.example.com";
        var response = await admin.PostAsJsonAsync("/api/admin/property/partners", new { name, categories, contactEmail = email, active }, Ct);
        response.EnsureSuccessStatusCode();
        return ((await Json(response)).GetProperty("id").GetGuid(), email);
    }

    private Task<List<Saas.Domain.Core.Notification>> MailToAsync(string email) =>
        api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking().Where(n => n.Recipient == email).OrderBy(n => n.CreatedAt).ToListAsync(Ct));

    private async Task<Guid> LiveListingAsync(string agencyName)
    {
        var agency = await kit.AgencyAsync(agencyName, verified: true);
        return await kit.LiveListingAsync(agency.Client, await kit.ListingBodyAsync(title: "2 bedroom flat in Lekki", price: 4_000_000_00));
    }

    [Fact]
    public async Task Admins_manage_partners_and_every_change_is_audited()
    {
        var admin = await kit.AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/partners",
            new { name = "No Categories", categories = Array.Empty<string>(), contactEmail = "x@partners.example.com" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/partners",
            new { name = "Bad Email", categories = new[] { "Mortgage" }, contactEmail = "not-an-email" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/admin/property/partners",
            new { name = "Plain Site", categories = new[] { "Mortgage" }, contactEmail = "a@partners.example.com", website = "http://lender.example.com" }, Ct)).StatusCode);

        var (id, email) = await PartnerAsync(admin, "Audit Lender", ["Mortgage"]);
        var updated = await admin.PutAsJsonAsync($"/api/admin/property/partners/{id}",
            new { name = "Audit Lender Ltd", categories = new[] { "Mortgage", "Interior" }, contactEmail = email, active = false }, Ct);
        updated.EnsureSuccessStatusCode();
        var dto = await Json(updated);
        Assert.False(dto.GetProperty("active").GetBoolean());
        Assert.Equal(["Mortgage", "Interior"], dto.GetProperty("categories").EnumerateArray().Select(c => c.GetString()));

        var list = await Json(await admin.GetAsync("/api/admin/property/partners", Ct));
        Assert.Contains(list.EnumerateArray(), p => p.GetProperty("id").GetGuid() == id && p.GetProperty("name").GetString() == "Audit Lender Ltd");
        var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityId == id.ToString()).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["partner.create", "partner.update"], audit.Order());
    }

    [Fact]
    public async Task An_enquiry_without_the_box_ticked_shares_nothing()
    {
        var admin = await kit.AdminAsync();
        var (_, partnerEmail) = await PartnerAsync(admin, "Quiet Lender", ["Mortgage", "Movers", "Interior"]);
        var listing = await LiveListingAsync("Quiet Agency");
        var seeker = await kit.SeekerAsync("Private");

        (await seeker.PostAsJsonAsync($"/api/listings/{listing}/enquiries", new { name = "Private Person", phone = "08031234567", message = "Is it available?" }, Ct))
            .EnsureSuccessStatusCode();
        (await seeker.PostAsJsonAsync($"/api/listings/{listing}/enquiries",
            new { name = "Private Person", phone = "08031234567", partnerOffers = Array.Empty<string>() }, Ct)).EnsureSuccessStatusCode();

        Assert.Empty(await MailToAsync(partnerEmail));
        Assert.Empty((await Json(await seeker.GetAsync("/api/me/partner-offers", Ct))).GetProperty("consents").EnumerateArray());
    }

    [Fact]
    public async Task An_opted_in_enquiry_goes_to_active_partners_in_the_chosen_categories_with_a_consent_record()
    {
        var admin = await kit.AdminAsync();
        var (_, lender) = await PartnerAsync(admin, "Opt Lender", ["Mortgage"]);
        var (_, movers) = await PartnerAsync(admin, "Opt Movers", ["Movers"]);
        var (_, sleeping) = await PartnerAsync(admin, "Sleeping Interiors", ["Interior"], active: false);
        var listing = await LiveListingAsync("Opt Agency");
        var seeker = await kit.SeekerAsync("Opted");

        (await seeker.PostAsJsonAsync($"/api/listings/{listing}/enquiries",
            new { name = "Ada Opted", phone = "08031234567", email = "ada@example.com", partnerOffers = new[] { "Mortgage", "Interior" } }, Ct)).EnsureSuccessStatusCode();

        var lead = Assert.Single(await MailToAsync(lender));
        Assert.Equal("partner.lead", lead.TemplateKey);
        // The account's own details, not what was typed on the enquiry (this account has no confirmed phone).
        Assert.Equal("Opted Seeker", lead.Payload["name"]);
        Assert.Equal("", lead.Payload["phone"]);
        Assert.NotEqual("ada@example.com", lead.Payload["email"]);
        Assert.Equal("2 bedroom flat in Lekki", lead.Payload["listing"]);
        Assert.Contains("Lekki", lead.Payload["area"]);
        Assert.Equal("₦4,000,000 a year", lead.Payload["budget"]);
        Assert.Empty(await MailToAsync(movers)); // not a chosen category
        Assert.Empty(await MailToAsync(sleeping)); // not active

        var consent = Assert.Single((await Json(await seeker.GetAsync("/api/me/partner-offers", Ct))).GetProperty("consents").EnumerateArray());
        Assert.Equal("Enquiry", consent.GetProperty("source").GetString());
        Assert.Equal(["Mortgage", "Interior"], consent.GetProperty("categories").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(lead.Payload["email"], consent.GetProperty("shared").GetProperty("email").GetString());
        Assert.Contains(consent.GetProperty("sharedWith").EnumerateArray(), w => w.GetProperty("partnerName").GetString() == "Opt Lender");
        Assert.DoesNotContain(consent.GetProperty("sharedWith").EnumerateArray(), w => w.GetProperty("partnerName").GetString() == "Sleeping Interiors");
    }

    private Task SetPhoneAsync(string email, string phone, bool confirmed) => api.WithDbAsync(db => db.Users.Where(u => u.Email == email)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.PhoneNumber, phone).SetProperty(u => u.PhoneNumberConfirmed, confirmed), Ct));

    [Fact]
    public async Task A_partner_gets_the_accounts_own_details_never_the_ones_typed_on_an_enquiry()
    {
        var admin = await kit.AdminAsync();
        var (_, lender) = await PartnerAsync(admin, "Consent Lender", ["Mortgage"]);
        var listing = await LiveListingAsync("Consent Agency");
        var email = $"consent-{Guid.NewGuid():N}@example.com";
        var seeker = await kit.SeekerAsync("Consent", email);
        await SetPhoneAsync(email, "+2348030000001", confirmed: true);

        // Someone else's details typed on the form: the agent gets the enquiry as typed, the partner only the account's own.
        (await seeker.PostAsJsonAsync($"/api/listings/{listing}/enquiries", new
        {
            name = "Third Party", phone = "08099999999", email = "third.party@example.com", partnerOffers = new[] { "Mortgage" },
        }, Ct)).EnsureSuccessStatusCode();
        var lead = Assert.Single(await MailToAsync(lender));
        Assert.Equal(("Consent Seeker", "+2348030000001", email), (lead.Payload["name"], lead.Payload["phone"], lead.Payload["email"]));
        Assert.DoesNotContain(lead.Payload.Values, v => v.Contains("Third Party") || v.Contains("08099999999") || v.Contains("third.party"));
        var consent = Assert.Single((await Json(await seeker.GetAsync("/api/me/partner-offers", Ct))).GetProperty("consents").EnumerateArray());
        Assert.Equal(("Consent Seeker", "+2348030000001", email), (consent.GetProperty("shared").GetProperty("name").GetString(),
            consent.GetProperty("shared").GetProperty("phone").GetString(), consent.GetProperty("shared").GetProperty("email").GetString()));

        // An unconfirmed phone on the account is not shared either.
        var other = $"unconfirmed-{Guid.NewGuid():N}@example.com";
        var unconfirmed = await kit.SeekerAsync("Unconfirmed", other);
        await SetPhoneAsync(other, "+2348030000002", confirmed: false);
        var (_, movers) = await PartnerAsync(admin, "Consent Movers", ["Movers"]);
        (await unconfirmed.PostAsJsonAsync($"/api/listings/{listing}/enquiries", new { name = "Unconfirmed", phone = "08030000002", partnerOffers = new[] { "Movers" } }, Ct))
            .EnsureSuccessStatusCode();
        Assert.Equal("", Assert.Single(await MailToAsync(movers)).Payload["phone"]);
    }

    [Fact]
    public async Task A_profile_opt_in_or_saved_search_shares_only_the_confirmed_account_phone()
    {
        var admin = await kit.AdminAsync();
        var (_, designer) = await PartnerAsync(admin, "Phone Interiors", ["Interior"]);
        var email = $"phone-{Guid.NewGuid():N}@example.com";
        var seeker = await kit.SeekerAsync("Phone", email);

        // A typed phone that isn't the account's confirmed one is refused, and nothing is sent.
        var typed = await seeker.PostAsJsonAsync("/api/me/partner-offers", new { categories = new[] { "Interior" }, phone = "08012345678" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, typed.StatusCode);
        Assert.Contains("phone", (await Json(typed)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Empty(await MailToAsync(designer));

        await SetPhoneAsync(email, "+2348031112222", confirmed: true);
        (await seeker.PostAsJsonAsync("/api/me/partner-offers", new { categories = new[] { "Interior" }, phone = "+2348031112222" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("+2348031112222", Assert.Single(await MailToAsync(designer)).Payload["phone"]);

        // A saved search with an unconfirmed account phone shares no phone.
        var (_, movers) = await PartnerAsync(admin, "Phone Movers", ["Movers"]);
        await SetPhoneAsync(email, "+2348031113333", confirmed: false);
        (await seeker.PostAsJsonAsync("/api/me/saved-searches", new { name = "Yaba", frequency = "Daily", partnerOffers = new[] { "Movers" }, filter = new { purpose = "Rent" } }, Ct))
            .EnsureSuccessStatusCode();
        Assert.Equal("", Assert.Single(await MailToAsync(movers)).Payload["phone"]);
    }

    [Fact]
    public async Task Signed_out_enquiries_cannot_opt_in()
    {
        var listing = await LiveListingAsync("Anon Agency");
        var response = await api.CreateClient().PostAsJsonAsync($"/api/listings/{listing}/enquiries",
            new { name = "Anon", phone = "08031234567", partnerOffers = new[] { "Mortgage" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_partner_hears_about_a_seeker_once_a_month_per_category()
    {
        var admin = await kit.AdminAsync();
        var (_, lender) = await PartnerAsync(admin, "Once Lender", ["Mortgage", "Movers"]);
        var listing = await LiveListingAsync("Repeat Agency");
        var seeker = await kit.SeekerAsync("Repeat");
        foreach (var offers in new[] { new[] { "Mortgage" }, ["Mortgage"], ["Mortgage", "Movers"] })
            (await seeker.PostAsJsonAsync($"/api/listings/{listing}/enquiries", new { name = "Repeat Seeker", phone = "08031234567", partnerOffers = offers }, Ct))
                .EnsureSuccessStatusCode();

        var leads = await MailToAsync(lender);
        Assert.Equal(2, leads.Count); // the first, then movers only (mortgage was already sent)
        Assert.Equal("movers", leads[1].Payload["categories"]);
        Assert.Equal(3, (await Json(await seeker.GetAsync("/api/me/partner-offers", Ct))).GetProperty("consents").GetArrayLength()); // every tick is recorded
    }

    [Fact]
    public async Task A_saved_search_opt_in_shares_its_area_and_budget()
    {
        var admin = await kit.AdminAsync();
        var (_, movers) = await PartnerAsync(admin, "Search Movers", ["Movers"]);
        var seeker = await kit.SeekerAsync("Searcher");
        (await seeker.PostAsJsonAsync("/api/me/saved-searches", new
        {
            name = "Lekki flats", frequency = "Daily", partnerOffers = new[] { "Movers" },
            filter = new { purpose = "Rent", location = "lekki-lagos", minPrice = 2_000_000_00L, maxPrice = 5_000_000_00L },
        }, Ct)).EnsureSuccessStatusCode();
        (await seeker.PostAsJsonAsync("/api/me/saved-searches", new { name = "No offers", frequency = "Daily", filter = new { purpose = "Rent" } }, Ct))
            .EnsureSuccessStatusCode();

        var lead = Assert.Single(await MailToAsync(movers));
        Assert.Contains("Lekki", lead.Payload["area"]);
        Assert.Equal("₦2,000,000 to ₦5,000,000", lead.Payload["budget"]);
        var consent = Assert.Single((await Json(await seeker.GetAsync("/api/me/partner-offers", Ct))).GetProperty("consents").EnumerateArray());
        Assert.Equal("SavedSearch", consent.GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_profile_opt_in_can_be_withdrawn_and_partners_are_told_to_delete()
    {
        var admin = await kit.AdminAsync();
        var (_, designer) = await PartnerAsync(admin, "Withdraw Interiors", ["Interior"]);
        var seeker = await kit.SeekerAsync("Changing");
        Assert.Equal(HttpStatusCode.BadRequest, (await seeker.PostAsJsonAsync("/api/me/partner-offers", new { categories = Array.Empty<string>() }, Ct)).StatusCode);

        var offers = await Json(await seeker.PostAsJsonAsync("/api/me/partner-offers",
            new { categories = new[] { "Interior" }, area = "Yaba", budget = "₦2m" }, Ct));
        var consent = Assert.Single(offers.GetProperty("consents").EnumerateArray());
        Assert.Equal("partner.lead", Assert.Single(await MailToAsync(designer)).TemplateKey);

        var other = await kit.SeekerAsync("Nosy");
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/me/partner-offers/{consent.GetProperty("id").GetGuid()}/withdraw", null, Ct)).StatusCode);

        var after = await Json(await seeker.PostAsync($"/api/me/partner-offers/{consent.GetProperty("id").GetGuid()}/withdraw", null, Ct));
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("consents")[0].GetProperty("withdrawnAt").ValueKind);
        (await seeker.PostAsync($"/api/me/partner-offers/{consent.GetProperty("id").GetGuid()}/withdraw", null, Ct)).EnsureSuccessStatusCode(); // twice is fine

        var mail = await MailToAsync(designer);
        Assert.Equal(["partner.lead", "partner.withdrawn"], mail.Select(n => n.TemplateKey));
    }
}
