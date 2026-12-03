using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using Saas.Domain.Orders;
using Saas.Domain.Property;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4e item 5): support edits a business's public content when the business asks: a PropertyLink listing's text, photo order and
/// which photos show, and an OrderLink store's and products' text and images. A reason is required, every edit is audited with before and
/// after, the owner is told what changed and by whom, and prices are never touched. Support and super admins only (the role table).
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class AdminContentEditTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly PropertyKit kit = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private Task<List<Notification>> OwnerEmailsAsync(Guid tenantId) => api.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().AsNoTracking()
        .Where(n => n.TenantId == tenantId && n.TemplateKey == "content.edited_by_support").ToListAsync(Ct));

    [Fact]
    public async Task Support_edits_a_listings_text_photo_order_and_hidden_photos_with_a_reason_audit_and_owner_email()
    {
        var agency = await kit.AgencyAsync("Content Agency", verified: true);
        var listingId = await kit.LiveListingAsync(agency.Client, await kit.ListingBodyAsync(title: "Old title"));
        var photoIds = await api.WithDbAsync(async db =>
        {
            var ids = new List<Guid>();
            for (var i = 0; i < 3; i++)
            {
                var m = new ListingMedia
                {
                    TenantId = agency.TenantId, ListingId = listingId, OriginalKey = $"k{i}", Position = i, Status = MediaStatus.Ready,
                    ThumbUrl = $"/t{i}.webp", CardUrl = $"/c{i}.webp", FullUrl = $"/f{i}.webp", Width = 10, Height = 10,
                };
                db.ListingMedia.Add(m);
                ids.Add(m.Id);
            }
            await db.SaveChangesAsync(Ct);
            return ids;
        });
        var price = await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().Where(l => l.Id == listingId).Select(l => l.PriceMinor).SingleAsync(Ct));
        var (support, supportId, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support);

        // A reason is required.
        var noReason = await support.PutAsJsonAsync($"/api/platform/content/listings/{listingId}", new { title = "New title" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var order = new[] { photoIds[2], photoIds[0], photoIds[1] };
        var edited = await Json(await support.PutAsJsonAsync($"/api/platform/content/listings/{listingId}", new
        {
            title = "Bright 3 bedroom flat", description = "Fixed spelling.", photoOrder = order, hiddenPhotoIds = new[] { photoIds[1] },
            reason = "The agency asked us to fix the title and hide a blurry photo.", priceMinor = 1,
        }, Ct));
        Assert.Equal("Bright 3 bedroom flat", edited.GetProperty("title").GetString());
        Assert.Equal(order, edited.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.True(edited.GetProperty("photos")[2].GetProperty("hidden").GetBoolean());

        // Never the price.
        Assert.Equal(price, await api.WithDbAsync(db => db.Listings.IgnoreQueryFilters().Where(l => l.Id == listingId).Select(l => l.PriceMinor).SingleAsync(Ct)));

        // The public listing shows the photos in the new order, without the hidden one.
        var (agencySlug, slug) = await api.WithDbAsync(async db => (
            await db.AgencyProfiles.IgnoreQueryFilters().Where(a => a.TenantId == agency.TenantId).Select(a => a.Slug).SingleAsync(Ct),
            await db.Listings.IgnoreQueryFilters().Where(l => l.Id == listingId).Select(l => l.Slug).SingleAsync(Ct)));
        var page = await Json(await api.CreateClient().GetAsync($"/api/listings/{agencySlug}/{slug}", Ct));
        Assert.Equal(["/c2.webp", "/c0.webp"], page.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("cardUrl").GetString()));

        // Audited with before and after; the owner is emailed what changed, by whom and why.
        var audit = await api.WithDbAsync(db => db.AuditLogs.SingleAsync(a => a.Action == "content.listing_edit" && a.EntityId == listingId.ToString(), Ct));
        Assert.Equal(supportId, audit.ActorId);
        Assert.Contains("Old title", audit.BeforeJson);
        Assert.Contains("Bright 3 bedroom flat", audit.AfterJson);
        Assert.Contains("blurry photo", audit.AfterJson);
        var email = Assert.Single(await OwnerEmailsAsync(agency.TenantId));
        Assert.Equal(agency.Email, email.Recipient);
        Assert.Contains("title", email.Payload!["changes"]);
        Assert.Contains("which photos show", email.Payload["changes"]);
        Assert.Contains("blurry photo", email.Payload["reason"]);
        Assert.False(string.IsNullOrEmpty(email.Payload["admin"]));

        // A photo order that leaves one out is refused.
        var partial = await support.PutAsJsonAsync($"/api/platform/content/listings/{listingId}",
            new { photoOrder = new[] { photoIds[0] }, reason = "The agency asked us to reorder." }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
    }

    [Fact]
    public async Task Support_edits_a_stores_and_products_text_and_images_never_the_price()
    {
        var (seller, auth) = await api.SignupAsync("ContentStore");
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var product = await Json(await seller.PostAsJsonAsync("/api/products", new { name = "Zobo drnk", priceMinor = 50_000, inStock = true, isActive = true }, Ct));
        var productId = product.GetProperty("id").GetGuid();
        var imageIds = await api.WithDbAsync(async db =>
        {
            var store = await db.Stores.IgnoreQueryFilters().SingleAsync(s => s.TenantId == tenantId, Ct);
            store.LogoUrl = "/logo.webp";
            var images = Enumerable.Range(0, 3).Select(i => new ProductImage { TenantId = tenantId, ProductId = productId, Url = $"/p{i}.webp", Position = i }).ToList();
            db.ProductImages.AddRange(images);
            await db.SaveChangesAsync(Ct);
            return images.Select(i => i.Id).ToList();
        });
        var (support, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support);

        var store = await Json(await support.GetAsync($"/api/platform/content/stores/{tenantId}", Ct));
        Assert.Equal(productId, Assert.Single(store.GetProperty("products").EnumerateArray()).GetProperty("id").GetGuid());

        var edited = await Json(await support.PutAsJsonAsync($"/api/platform/content/stores/{tenantId}",
            new { description = "Fresh drinks daily.", removeLogo = true, reason = "Owner asked to remove the old logo." }, Ct));
        Assert.Equal("Fresh drinks daily.", edited.GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("logoUrl").ValueKind);

        var productEdit = await Json(await support.PutAsJsonAsync($"/api/platform/content/products/{productId}", new
        {
            name = "Zobo drink", imageOrder = new[] { imageIds[2], imageIds[0] }, priceMinor = 1, reason = "Owner asked to fix a typo and drop a photo.",
        }, Ct));
        Assert.Equal("Zobo drink", productEdit.GetProperty("name").GetString());
        Assert.Equal(["/p2.webp", "/p0.webp"], productEdit.GetProperty("images").EnumerateArray().Select(i => i.GetProperty("url").GetString()));
        Assert.Equal(50_000, await api.WithDbAsync(db => db.Products.IgnoreQueryFilters().Where(p => p.Id == productId).Select(p => p.PriceMinor).SingleAsync(Ct)));

        var audits = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.TenantId == tenantId && a.Action.StartsWith("content.")).ToListAsync(Ct));
        Assert.Contains(audits, a => a.Action == "content.store_edit" && a.BeforeJson!.Contains("/logo.webp"));
        Assert.Contains(audits, a => a.Action == "content.product_edit" && a.BeforeJson!.Contains("Zobo drnk") && a.AfterJson!.Contains("Zobo drink"));
        Assert.Equal(2, (await OwnerEmailsAsync(tenantId)).Count);
        Assert.Equal(2, await api.WithDbAsync(db => db.UserNotifications.CountAsync(n => n.TenantId == tenantId && n.Kind == "content.edited_by_support", Ct)));

        // A store editor only for an OrderLink business; Finance can't edit content.
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.PutAsJsonAsync($"/api/platform/content/stores/{tenantId}",
            new { name = "Hijacked", reason = "No reason at all here." }, Ct)).StatusCode);
    }
}
