using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Property;
using Saas.Domain.Property;
using Saas.Infrastructure.Property;
using static Saas.IntegrationTests.PropertyKit;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4d): banner ads booked by the week, paid like boosts, moderated before they show, capped per slot and week, counted without
/// trackers. Each test books its own weeks so capacity checks don't see the others' bookings.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class PropertyBannerTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    private static DateOnly Week(int offset) => BannerRules.FirstBookable(StayService.Today(DateTimeOffset.UtcNow)).AddDays(7 * offset);

    private async Task ProcessImagesAsync()
    {
        using var scope = api.Services.CreateScope();
        var processor = ActivatorUtilities.CreateInstance<PhotoProcessor>(scope.ServiceProvider);
        while (await processor.ProcessNextAsync(Ct)) { }
    }

    private async Task<JsonElement> UploadAsync(HttpClient agency, string slot, int width, int height, int seed = 3)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(PropertyMediaTests.Photo(seed, width, height)), "file", "banner.png" }, { new StringContent(slot), "slot" } };
        var response = await agency.PostAsync("/api/property/banner-images", form, Ct);
        response.EnsureSuccessStatusCode();
        var uploaded = await Json(response);
        await ProcessImagesAsync();
        return await Json(await agency.GetAsync($"/api/property/banner-images/{uploaded.GetProperty("id").GetGuid()}", Ct));
    }

    private async Task<Guid> ImageAsync(HttpClient agency, string slot = "search-top")
    {
        var image = slot == "search-top" ? await UploadAsync(agency, slot, 1200, 200) : await UploadAsync(agency, slot, 970, 250);
        Assert.Equal("Ready", image.GetProperty("status").GetString());
        return image.GetProperty("id").GetGuid();
    }

    private static object Body(Guid imageId, DateOnly startsOn, int weeks = 1, string slot = "search-top", string? city = null,
        string link = "https://agency.example.com/new-homes", string alt = "New homes in Lekki from Example Realty") =>
        new { slot, city, startsOn, weeks, imageId, linkUrl = link, altText = alt };

    private async Task<JsonElement> BookAsync(HttpClient agency, object body)
    {
        var response = await agency.PostAsJsonAsync("/api/property/banners", body, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await Json(response);
    }

    private Task<string> ReferenceAsync(Guid bannerId) =>
        api.WithDbAsync(db => db.BannerBookings.IgnoreQueryFilters().Where(b => b.Id == bannerId).Select(b => b.Reference).SingleAsync(Ct));

    private async Task<JsonElement> PayAsync(HttpClient agency, JsonElement purchase, long? amount = null)
    {
        var id = purchase.GetProperty("bannerId").GetGuid();
        var reference = await ReferenceAsync(id);
        api.Gateway.Charges[reference] = new VerifiedCharge(reference, amount ?? purchase.GetProperty("amountMinor").GetInt64(), "NGN", DateTimeOffset.UtcNow);
        var response = await agency.PostAsJsonAsync($"/api/property/banners/{id}/verify", new { reference }, Ct);
        response.EnsureSuccessStatusCode();
        return await Json(response);
    }

    private Task ExpireHoldAsync(Guid bannerId) => api.WithDbAsync(db => db.BannerBookings.IgnoreQueryFilters().Where(b => b.Id == bannerId)
        .ExecuteUpdateAsync(s => s.SetProperty(b => b.HoldExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

    /// <summary>Moves an approved booking into the current week, so it shows now.</summary>
    private Task RunThisWeekAsync(Guid bannerId)
    {
        var monday = BannerRules.Monday(StayService.Today(DateTimeOffset.UtcNow));
        return api.WithDbAsync(db => db.BannerBookings.IgnoreQueryFilters().Where(b => b.Id == bannerId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.StartsOn, monday).SetProperty(b => b.EndsOn, monday.AddDays(7)), Ct));
    }

    private async Task<int> MailCountAsync(string template, string reference) =>
        (await api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking().Where(n => n.TemplateKey == template).ToListAsync(Ct)))
        .Count(n => n.Payload is { } p && p.TryGetValue("reference", out var r) && r == reference);

    /// <summary>The creative version the moderator's queue shows for the banner (null when it isn't in the queue).</summary>
    private static async Task<int?> VersionAsync(HttpClient admin, Guid id)
    {
        var row = (await Json(await admin.GetAsync("/api/admin/property/banners", Ct))).EnumerateArray().FirstOrDefault(b => b.GetProperty("id").GetGuid() == id);
        return row.ValueKind == JsonValueKind.Undefined ? null : row.GetProperty("creativeVersion").GetInt32();
    }

    /// <summary>Decides on the version the queue shows now, as the console does.</summary>
    private static async Task<HttpResponseMessage> DecideAsync(HttpClient admin, Guid id, bool approve, string? note = null) =>
        await DecideOnAsync(admin, id, approve, await VersionAsync(admin, id), note);

    private static Task<HttpResponseMessage> DecideOnAsync(HttpClient admin, Guid id, bool approve, int? creativeVersion, string? note = null) =>
        admin.PostAsJsonAsync($"/api/admin/property/banners/{id}/decision", new { approve, note, creativeVersion }, Ct);

    private Task<HttpResponseMessage> EditAsync(HttpClient agency, Guid id, string link, string alt = "Changed creative") =>
        agency.PutAsJsonAsync($"/api/property/banners/{id}/creative", new { linkUrl = link, altText = alt }, Ct);

    [Fact]
    public async Task An_edit_after_payment_goes_back_to_review_and_a_decision_on_the_old_version_is_refused()
    {
        var agency = await kit.AgencyAsync("Swapping Advertiser");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client, "city-top"), Week(10), slot: "city-top", city: "abuja"));
        var id = purchase.GetProperty("bannerId").GetGuid();
        // Before payment: edits are free and the version moves on.
        Assert.True((await EditAsync(agency.Client, id, "https://agency.example.com/first")).IsSuccessStatusCode);
        await PayAsync(agency.Client, purchase);

        var admin = await kit.AdminAsync();
        var seen = await VersionAsync(admin, id);
        Assert.NotNull(seen);
        // The moderator looked at version `seen`; the agency swaps the link before the decision.
        var edited = await EditAsync(agency.Client, id, "https://evil.example.com/swapped");
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync(Ct));
        Assert.Equal("InReview", (await Json(edited)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await DecideOnAsync(admin, id, approve: true, seen)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideOnAsync(admin, id, approve: true, null)).StatusCode);
        Assert.Equal("InReview", (await Json(await agency.Client.GetAsync($"/api/property/banners/{id}", Ct))).GetProperty("status").GetString());

        // Approving what the queue shows now approves the new link, and it is then final.
        var now = await VersionAsync(admin, id);
        Assert.True(now > seen);
        (await DecideOnAsync(admin, id, approve: true, now)).EnsureSuccessStatusCode();
        Assert.Equal("https://evil.example.com/swapped", (await Json(await agency.Client.GetAsync($"/api/property/banners/{id}", Ct))).GetProperty("linkUrl").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await EditAsync(agency.Client, id, "https://agency.example.com/after")).StatusCode);
    }

    [Fact]
    public async Task An_edit_racing_an_approval_never_lands_on_the_approved_banner()
    {
        var agency = await kit.AgencyAsync("Racing Advertiser");
        var admin = await kit.AdminAsync();
        for (var i = 0; i < 6; i++)
        {
            var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client, "city-top"), Week(i % 3 + 9), slot: "city-top", city: "abuja"));
            var id = purchase.GetProperty("bannerId").GetGuid();
            await PayAsync(agency.Client, purchase);
            var seen = await VersionAsync(admin, id);
            var edit = EditAsync(agency.Client, id, $"https://agency.example.com/race-{i}");
            var decide = DecideOnAsync(admin, id, approve: true, seen);
            await Task.WhenAll(edit, decide);
            var (edited, approved) = (edit.Result.IsSuccessStatusCode, decide.Result.IsSuccessStatusCode);
            var row = await api.WithDbAsync(db => db.BannerBookings.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == id, Ct));
            if (approved)
            {
                // ...but an approved banner is exactly what the moderator saw.
                Assert.Equal(BannerStatus.Approved, row.Status);
                Assert.Equal("https://agency.example.com/new-homes", row.LinkUrl);
                Assert.Equal(seen, row.CreativeVersion);
                Assert.Equal(HttpStatusCode.Conflict, edit.Result.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, decide.Result.StatusCode);
                Assert.True(edited);
                Assert.Equal(BannerStatus.InReview, row.Status);
                Assert.Equal($"https://agency.example.com/race-{i}", row.LinkUrl);
            }
            // Free the week for the next round.
            await api.WithDbAsync(db => db.BannerBookings.IgnoreQueryFilters().Where(b => b.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Cancelled), Ct));
        }
    }

    [Fact]
    public async Task Slots_cities_and_free_weeks_are_listed()
    {
        var agency = await kit.AgencyAsync("Slot Browser");
        var options = await Json(await agency.Client.GetAsync("/api/property/banner-options", Ct));
        Assert.Equal([("search-top", 1200, 200, false), ("city-top", 970, 250, true)], options.GetProperty("slots").EnumerateArray()
            .Select(s => (s.GetProperty("code").GetString()!, s.GetProperty("width").GetInt32(), s.GetProperty("height").GetInt32(), s.GetProperty("needsCity").GetBoolean())));
        Assert.Contains(options.GetProperty("cities").EnumerateArray(), c => c.GetProperty("slug").GetString() == "lagos");

        var weeks = await Json(await agency.Client.GetAsync("/api/property/banner-slots/city-top/weeks?city=abuja", Ct));
        Assert.Equal(BannerRules.WeeksAhead, weeks.GetArrayLength());
        Assert.Equal(Week(0), DateOnly.Parse(weeks[0].GetProperty("startsOn").GetString()!));
        Assert.Equal(2, weeks[0].GetProperty("remaining").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Client.GetAsync("/api/property/banner-slots/city-top/weeks", Ct)).StatusCode);
    }

    [Fact]
    public async Task Images_must_fit_the_slot()
    {
        var agency = await kit.AgencyAsync("Image Checker");
        var square = await UploadAsync(agency.Client, "search-top", 800, 800);
        Assert.Equal("Failed", square.GetProperty("status").GetString());
        Assert.Contains("1200×200", square.GetProperty("error").GetString());

        var close = await UploadAsync(agency.Client, "search-top", 2400, 410); // 2% off the shape: cropped to fit
        Assert.Equal("Ready", close.GetProperty("status").GetString());
        Assert.Equal(1200, close.GetProperty("width").GetInt32());
        var file = await api.CreateClient().GetAsync(new Uri(close.GetProperty("url").GetString()!).PathAndQuery, Ct);
        Assert.Equal("image/webp", file.Content.Headers.ContentType?.MediaType);
        using var decoded = SkiaSharp.SKBitmap.Decode(await file.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((1200, 200), (decoded.Width, decoded.Height));
    }

    [Fact]
    public async Task Bookings_are_checked()
    {
        var agency = await kit.AgencyAsync("Careful Advertiser");
        var image = await ImageAsync(agency.Client);
        var city = await ImageAsync(agency.Client, "city-top");
        async Task<string?> FieldAsync(object body)
        {
            var response = await agency.Client.PostAsJsonAsync("/api/property/banners", body, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return (await Json(response)).GetProperty("errors").EnumerateObject().First().Name;
        }

        Assert.Equal("startsOn", await FieldAsync(Body(image, Week(0).AddDays(1))));
        Assert.Equal("startsOn", await FieldAsync(Body(image, Week(-1))));
        Assert.Equal("startsOn", await FieldAsync(Body(image, Week(BannerRules.WeeksAhead))));
        Assert.Equal("weeks", await FieldAsync(Body(image, Week(1), weeks: 9)));
        Assert.Equal("linkUrl", await FieldAsync(Body(image, Week(1), link: "http://agency.example.com")));
        Assert.Equal("linkUrl", await FieldAsync(Body(image, Week(1), link: "javascript:alert(1)")));
        Assert.Equal("altText", await FieldAsync(Body(image, Week(1), alt: " ")));
        Assert.Equal("imageId", await FieldAsync(Body(city, Week(1)))); // an image made for the other slot
        Assert.Equal("city", await FieldAsync(Body(city, Week(1), slot: "city-top")));
        Assert.Equal("city", await FieldAsync(Body(city, Week(1), slot: "city-top", city: "lekki-lagos"))); // an area, not a city
        var other = await kit.AgencyAsync("Image Thief");
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Client.PostAsJsonAsync("/api/property/banners", Body(image, Week(1)), Ct)).StatusCode);
        Assert.Empty((await Json(await agency.Client.GetAsync("/api/property/banners", Ct))).EnumerateArray());
    }

    [Fact]
    public async Task A_paid_banner_waits_for_a_moderator_then_shows_labelled_with_its_counts()
    {
        var agency = await kit.AgencyAsync("Banner Agency");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client), Week(0), weeks: 2));
        Assert.Equal(2 * 2_000_000L, purchase.GetProperty("amountMinor").GetInt64());
        var id = purchase.GetProperty("bannerId").GetGuid();
        var reference = await ReferenceAsync(id);
        Assert.StartsWith("ban_", reference);
        Assert.Equal($"https://checkout.example/{reference}", purchase.GetProperty("authorizationUrl").GetString());

        var paid = await PayAsync(agency.Client, purchase);
        Assert.Equal("InReview", paid.GetProperty("status").GetString());
        await PayAsync(agency.Client, purchase); // the return page again: no change
        using (var scope = api.Services.CreateScope()) // the webhook too
            await scope.ServiceProvider.GetRequiredService<BannerService>().ConfirmAsync(reference, 4_000_000, "NGN", Ct);

        await RunThisWeekAsync(id);
        var visitor = api.CreateClient();
        Assert.DoesNotContain((await Json(await visitor.GetAsync("/api/ads?page=search", Ct))).EnumerateArray(), a => a.GetProperty("id").GetGuid() == id);

        var admin = await kit.AdminAsync();
        var queue = await Json(await admin.GetAsync("/api/admin/property/banners?status=InReview", Ct));
        Assert.Contains(queue.EnumerateArray(), b => b.GetProperty("id").GetGuid() == id && b.GetProperty("businessName").GetString() == "Banner Agency");
        (await DecideAsync(admin, id, approve: true)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(admin, id, approve: false, note: "Too late")).StatusCode);
        var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityId == id.ToString()).Select(a => a.Action).ToListAsync(Ct));
        Assert.Contains("banner.approve", audit);

        JsonElement ad = default;
        for (var i = 0; i < 20 && ad.ValueKind == JsonValueKind.Undefined; i++) // up to three share the slot: they take turns
            ad = (await Json(await visitor.GetAsync("/api/ads?page=search&location=lekki-lagos", Ct))).EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("id").GetGuid() == id);
        Assert.Equal("Banner Agency", ad.GetProperty("advertiser").GetString());
        Assert.Equal("https://agency.example.com/new-homes", ad.GetProperty("linkUrl").GetString());
        Assert.Equal("New homes in Lekki from Example Realty", ad.GetProperty("altText").GetString());

        // Two visitors (two IPs). Each counts once per banner per day for each kind: repeats and reloads don't add up.
        async Task<HttpStatusCode> EventAsync(string ip, string kind)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ads/{id}/events") { Content = JsonContent.Create(new { kind }) };
            request.Headers.Add("X-Forwarded-For", ip);
            return (await visitor.SendAsync(request, Ct)).StatusCode;
        }
        foreach (var (ip, kind) in new[] { ("203.0.113.7", "Impression"), ("203.0.113.7", "Impression"), ("203.0.113.8", "Impression"),
                     ("203.0.113.7", "Click"), ("203.0.113.7", "Click"), ("203.0.113.8", "Impression") })
            Assert.Equal(HttpStatusCode.NoContent, await EventAsync(ip, kind));
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync($"/api/ads/{id}/events", new { kind = "Hover" }, Ct)).StatusCode);
        var mine = (await Json(await agency.Client.GetAsync("/api/property/banners", Ct)))[0];
        Assert.Equal(("Approved", 2, 1), (mine.GetProperty("status").GetString(), mine.GetProperty("impressions").GetInt32(), mine.GetProperty("clicks").GetInt32()));
        // Only counts are stored: no IP anywhere in the banner's stats.
        var stats = await api.WithDbAsync(db => db.BannerStats.IgnoreQueryFilters().AsNoTracking().Where(x => x.BookingId == id).ToListAsync(Ct));
        Assert.DoesNotContain("203.0.113", System.Text.Json.JsonSerializer.Serialize(stats));
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Client.PutAsJsonAsync($"/api/property/banners/{id}/creative",
            new { linkUrl = "https://agency.example.com/other", altText = "Changed after approval" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_city_banner_shows_on_its_city_and_areas_only()
    {
        var agency = await kit.AgencyAsync("City Advertiser");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client, "city-top"), Week(1), slot: "city-top", city: "lagos"));
        Assert.Equal(1_000_000L, purchase.GetProperty("amountMinor").GetInt64());
        await PayAsync(agency.Client, purchase);
        var id = purchase.GetProperty("bannerId").GetGuid();
        (await DecideAsync(await kit.AdminAsync(), id, approve: true)).EnsureSuccessStatusCode();
        await RunThisWeekAsync(id);

        var visitor = api.CreateClient();
        async Task<bool> ShownAsync(string path)
        {
            for (var i = 0; i < 20; i++)
                if ((await Json(await visitor.GetAsync(path, Ct))).EnumerateArray().Any(a => a.GetProperty("id").GetGuid() == id)) return true;
            return false;
        }
        Assert.True(await ShownAsync("/api/ads?page=city&location=lagos"));
        Assert.True(await ShownAsync("/api/ads?page=search&location=lekki-lagos"));
        Assert.False(await ShownAsync("/api/ads?page=city&location=abuja"));
        Assert.False(await ShownAsync("/api/ads?page=search"));
    }

    [Fact]
    public async Task A_slot_never_takes_more_bookings_than_its_capacity()
    {
        var a = await kit.AgencyAsync("Capacity One");
        var b = await kit.AgencyAsync("Capacity Two");
        var c = await kit.AgencyAsync("Capacity Three");
        await BookAsync(a.Client, Body(await ImageAsync(a.Client, "city-top"), Week(3), slot: "city-top", city: "port-harcourt"));
        await BookAsync(b.Client, Body(await ImageAsync(b.Client, "city-top"), Week(2), weeks: 2, slot: "city-top", city: "port-harcourt"));
        var full = await c.Client.PostAsJsonAsync("/api/property/banners", Body(await ImageAsync(c.Client, "city-top"), Week(3), slot: "city-top", city: "port-harcourt"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        // Another city, and the week before, still have room.
        await BookAsync(c.Client, Body(await ImageAsync(c.Client, "city-top"), Week(3), slot: "city-top", city: "abuja"));
        var weeks = await Json(await a.Client.GetAsync("/api/property/banner-slots/city-top/weeks?city=port-harcourt", Ct));
        Assert.Equal([1, 0], weeks.EnumerateArray().Skip(2).Take(2).Select(w => w.GetProperty("remaining").GetInt32()));

        // Many agencies at once: the lock lets exactly the capacity through.
        var racers = new List<(HttpClient Client, Guid Image)>();
        for (var i = 0; i < 4; i++)
        {
            var agency = await kit.AgencyAsync($"Racer {i}");
            racers.Add((agency.Client, await ImageAsync(agency.Client, "city-top")));
        }
        var results = await Task.WhenAll(racers.Select(r => r.Client.PostAsJsonAsync("/api/property/banners",
            Body(r.Image, Week(5), slot: "city-top", city: "abuja"), Ct)));
        Assert.Equal(2, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(2, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task An_expired_hold_frees_its_week_and_a_late_payment_is_refunded_when_the_week_is_gone()
    {
        var late = await kit.AgencyAsync("Late Payer");
        var purchase = await BookAsync(late.Client, Body(await ImageAsync(late.Client), Week(6)));
        var id = purchase.GetProperty("bannerId").GetGuid();
        await ExpireHoldAsync(id);
        Assert.Equal("Expired", (await Json(await late.Client.GetAsync($"/api/property/banners/{id}", Ct))).GetProperty("status").GetString());
        for (var i = 0; i < 3; i++)
        {
            var other = await kit.AgencyAsync($"Prompt Payer {i}");
            await BookAsync(other.Client, Body(await ImageAsync(other.Client), Week(6)));
        }

        var paid = await PayAsync(late.Client, purchase);
        Assert.Equal("Cancelled", paid.GetProperty("status").GetString());
        Assert.Equal(2_000_000L, paid.GetProperty("refundMinor").GetInt64());
        var reference = await ReferenceAsync(id);
        Assert.Single(api.Gateway.Refunds, r => r.Reference == reference);
        await PayAsync(late.Client, purchase); // again: refunded once
        Assert.Single(api.Gateway.Refunds, r => r.Reference == reference);

        // A late payment for a week that still has room is kept.
        var lucky = await kit.AgencyAsync("Lucky Late Payer");
        var second = await BookAsync(lucky.Client, Body(await ImageAsync(lucky.Client), Week(7)));
        await ExpireHoldAsync(second.GetProperty("bannerId").GetGuid());
        Assert.Equal("InReview", (await PayAsync(lucky.Client, second)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Rejecting_refunds_the_payment_through_the_provider()
    {
        var agency = await kit.AgencyAsync("Rejected Advertiser");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client), Week(8), weeks: 3));
        await PayAsync(agency.Client, purchase);
        var id = purchase.GetProperty("bannerId").GetGuid();
        var reference = await ReferenceAsync(id);
        var admin = await kit.AdminAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(admin, id, approve: false)).StatusCode);
        api.Gateway.RefundRefused[reference] = "Transaction has been fully reversed";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await DecideAsync(admin, id, approve: false, note: "Misleading claims")).StatusCode);
        Assert.Equal("InReview", (await Json(await agency.Client.GetAsync($"/api/property/banners/{id}", Ct))).GetProperty("status").GetString());
        api.Gateway.RefundRefused.TryRemove(reference, out _);

        api.Gateway.RefundTimesOut[reference] = true; // the provider takes it, but the answer is lost
        (await DecideAsync(admin, id, approve: false, note: "Misleading claims")).EnsureSuccessStatusCode();
        var rejected = await Json(await agency.Client.GetAsync($"/api/property/banners/{id}", Ct));
        Assert.Equal(("Rejected", "Misleading claims", 6_000_000L, true), (rejected.GetProperty("status").GetString(),
            rejected.GetProperty("moderationNote").GetString(), rejected.GetProperty("refundMinor").GetInt64(), rejected.GetProperty("refundPending").GetBoolean()));
        Assert.Contains(api.Gateway.Refunds, r => r.Reference == reference && r.AmountMinor == 6_000_000);
        Assert.Equal(1, await MailCountAsync("banner.rejected", reference));

        // The re-check job asks the provider about the unclear refund and clears the flag.
        using (var scope = api.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SalesPaymentJobs>().RunOnceAsync(DateTimeOffset.UtcNow, Ct);
        Assert.False((await Json(await agency.Client.GetAsync($"/api/property/banners/{id}", Ct))).GetProperty("refundPending").GetBoolean());
    }

    [Fact]
    public async Task A_wrong_amount_alerts_once_and_the_recheck_confirms_a_missed_payment()
    {
        var agency = await kit.AgencyAsync("Mismatch Advertiser");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client), Week(9)));
        var reference = await ReferenceAsync(purchase.GetProperty("bannerId").GetGuid());
        Assert.Equal("Pending", (await PayAsync(agency.Client, purchase, amount: 1_000)).GetProperty("status").GetString());
        await PayAsync(agency.Client, purchase, amount: 1_000);
        Assert.Equal(1, await MailCountAsync("banner.payment_mismatch", reference));

        // No return page and no webhook: the re-check job finds the payment.
        var missed = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client), Week(10)));
        var missedId = missed.GetProperty("bannerId").GetGuid();
        var missedRef = await ReferenceAsync(missedId);
        api.Gateway.Charges[missedRef] = new VerifiedCharge(missedRef, 2_000_000, "NGN", DateTimeOffset.UtcNow);
        using (var scope = api.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SalesPaymentJobs>().RunOnceAsync(DateTimeOffset.UtcNow + PlanPaymentJobs.RecheckAfter + TimeSpan.FromMinutes(1), Ct);
        Assert.Equal("InReview", (await Json(await agency.Client.GetAsync($"/api/property/banners/{missedId}", Ct))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_unpaid_booking_can_be_changed_or_cancelled_and_cancelling_frees_its_week()
    {
        var agency = await kit.AgencyAsync("Changing Advertiser");
        var purchase = await BookAsync(agency.Client, Body(await ImageAsync(agency.Client), Week(11)));
        var id = purchase.GetProperty("bannerId").GetGuid();
        var newImage = await ImageAsync(agency.Client);
        var changed = await agency.Client.PutAsJsonAsync($"/api/property/banners/{id}/creative",
            new { imageId = newImage, linkUrl = "https://agency.example.com/offer", altText = "A better offer" }, Ct);
        changed.EnsureSuccessStatusCode();
        Assert.Equal(newImage, (await Json(changed)).GetProperty("imageId").GetGuid());
        Assert.Equal(2, (await Json(await agency.Client.GetAsync("/api/property/banner-slots/search-top/weeks", Ct)))[11].GetProperty("remaining").GetInt32());

        Assert.Equal("Cancelled", (await Json(await agency.Client.PostAsync($"/api/property/banners/{id}/cancel", null, Ct))).GetProperty("status").GetString());
        Assert.Equal(3, (await Json(await agency.Client.GetAsync("/api/property/banner-slots/search-top/weeks", Ct)))[11].GetProperty("remaining").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Client.PostAsync($"/api/property/banners/{id}/cancel", null, Ct)).StatusCode);

        // A payment that arrives after the agency cancelled is refunded.
        var reference = await ReferenceAsync(id);
        Assert.Equal("Cancelled", (await PayAsync(agency.Client, purchase)).GetProperty("status").GetString());
        Assert.Contains(api.Gateway.Refunds, r => r.Reference == reference);
        var other = await kit.AgencyAsync("Other Advertiser");
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/property/banners/{id}", Ct)).StatusCode);
    }
}
