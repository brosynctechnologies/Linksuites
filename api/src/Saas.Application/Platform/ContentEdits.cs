using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.Orders;
using Saas.Domain.Property;

namespace Saas.Application.Platform;

public sealed record ContentListingSummaryDto(Guid Id, string Title, ListingStatus Status, int Photos);
public sealed record ContentPhotoDto(Guid Id, string? ThumbUrl, int Position, bool Hidden, MediaStatus Status);
public sealed record ContentListingDto(Guid Id, Guid TenantId, string BusinessName, string Title, string Description, ListingStatus Status,
    IReadOnlyList<ContentPhotoDto> Photos);
/// <summary>
/// Support's edit of a listing's text and photos. <c>PhotoOrder</c> lists every photo once, in the new order; <c>HiddenPhotoIds</c> are the
/// photos kept off the public listing (the rest are shown). Left-out parts don't change. Prices and payments aren't part of it.
/// </summary>
public sealed record EditListingContentRequest(string? Title, string? Description, IReadOnlyList<Guid>? PhotoOrder, IReadOnlyList<Guid>? HiddenPhotoIds,
    string? Reason);

public sealed record ContentImageDto(Guid Id, string Url, int Position);
public sealed record ContentProductDto(Guid Id, string Name, string? Description, IReadOnlyList<ContentImageDto> Images);
public sealed record ContentStoreDto(Guid TenantId, string BusinessName, string Name, string? Description, string? LogoUrl, string? CoverUrl,
    IReadOnlyList<ContentProductDto> Products);
/// <summary>Support's edit of a store's text and images: the name and description, and removing the logo or cover. Prices aren't part of it.</summary>
public sealed record EditStoreContentRequest(string? Name, string? Description, bool? RemoveLogo, bool? RemoveCover, string? Reason);
/// <summary>
/// Support's edit of a product's text and images. <c>ImageOrder</c> lists the images to keep, in the new order (an image left out is
/// removed). Left-out parts don't change. The price, stock and options aren't part of it.
/// </summary>
public sealed record EditProductContentRequest(string? Name, string? Description, IReadOnlyList<Guid>? ImageOrder, string? Reason);

/// <summary>
/// Wave 4 (4e item 5): support (and super admins) fix a business's public content when the business asks: a PropertyLink listing's
/// title, description, photo order and which photos show, and an OrderLink store's and products' text and images. Every edit needs a
/// reason, is audited with before and after (<c>content.listing_edit</c>, <c>content.store_edit</c>, <c>content.product_edit</c>), and
/// the business owner is emailed what changed, by whom and why (and told in the OrderLink app). Prices, stock and payments are never touched.
/// </summary>
public sealed class ContentEditService(IAppDbContext db, PlatformAudit audit, NotificationQueue notifications, InAppNotifications feed, AppUrls urls)
{
    // ---------- PropertyLink listings ----------

    public async Task<IReadOnlyList<ContentListingSummaryDto>> ListingsAsync(Guid tenantId, CancellationToken ct)
    {
        await BusinessAsync(tenantId, Products.Property, ct);
        var listings = await db.Listings.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == tenantId)
            .OrderByDescending(l => l.UpdatedAt).Select(l => new { l.Id, l.Title, l.Status }).Take(500).ToListAsync(ct);
        var ids = listings.Select(l => l.Id).ToList();
        var counts = await db.ListingMedia.IgnoreQueryFilters().Where(m => ids.Contains(m.ListingId)).GroupBy(m => m.ListingId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return listings.Select(l => new ContentListingSummaryDto(l.Id, l.Title, l.Status, counts.GetValueOrDefault(l.Id))).ToList();
    }

    public async Task<ContentListingDto> ListingAsync(Guid id, CancellationToken ct)
    {
        var listing = await db.Listings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Listing");
        return await ToDtoAsync(listing, ct);
    }

    public async Task<ContentListingDto> EditListingAsync(Guid id, EditListingContentRequest r, CancellationToken ct)
    {
        var reason = Reasons.Require(r.Reason);
        var listing = await db.Listings.IgnoreQueryFilters().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Listing");
        var photos = await db.ListingMedia.IgnoreQueryFilters().Where(m => m.ListingId == id).OrderBy(m => m.Position).ToListAsync(ct);
        var before = new { title = listing.Title, description = listing.Description, photoOrder = photos.Select(p => p.Id).ToList(),
            hiddenPhotos = photos.Where(p => p.Hidden).Select(p => p.Id).ToList() };

        var changed = new List<string>();
        if (r.Title is not null)
        {
            var title = r.Title.Trim();
            if (title.Length is 0 or > 120) throw BadRequestException.Field("title", "Enter a title of up to 120 characters.");
            if (title != listing.Title) { listing.Title = title; changed.Add("title"); }
        }
        if (r.Description is not null)
        {
            var description = r.Description.Trim();
            if (description.Length > 5000) throw BadRequestException.Field("description", "The description can have at most 5,000 characters.");
            if (description != listing.Description) { listing.Description = description; changed.Add("description"); }
        }
        if (r.PhotoOrder is { } order)
        {
            if (order.Count != photos.Count || order.Distinct().Count() != photos.Count || photos.Any(p => !order.Contains(p.Id)))
                throw BadRequestException.Field("photoOrder", "Send every photo of this listing once.");
            if (!order.SequenceEqual(photos.Select(p => p.Id)))
            {
                for (var i = 0; i < order.Count; i++) photos.First(p => p.Id == order[i]).Position = i;
                changed.Add("photo order");
            }
        }
        if (r.HiddenPhotoIds is { } hidden)
        {
            if (hidden.Any(h => photos.All(p => p.Id != h))) throw BadRequestException.Field("hiddenPhotoIds", "Choose photos of this listing.");
            var any = false;
            foreach (var p in photos)
            {
                var hide = hidden.Contains(p.Id);
                if (p.Hidden != hide) { p.Hidden = hide; any = true; }
            }
            if (any) changed.Add("which photos show");
        }
        if (changed.Count == 0) return await ToDtoAsync(listing, ct);

        var after = new { title = listing.Title, description = listing.Description, photoOrder = photos.OrderBy(p => p.Position).Select(p => p.Id).ToList(),
            hiddenPhotos = photos.Where(p => p.Hidden).Select(p => p.Id).ToList(), reason, changed };
        audit.Log("content.listing_edit", nameof(Listing), id.ToString(), listing.TenantId, before, after);
        await TellOwnerAsync(listing.TenantId, Products.Property, $"your listing \"{listing.Title}\"", changed, reason,
            $"{urls.Web(Products.Property)}/studio/listings/{listing.Id}", inAppLink: null, ct);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(listing, ct);
    }

    private async Task<ContentListingDto> ToDtoAsync(Listing listing, CancellationToken ct)
    {
        var business = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == listing.TenantId).Select(t => t.Name).FirstAsync(ct);
        var photos = await db.ListingMedia.IgnoreQueryFilters().AsNoTracking().Where(m => m.ListingId == listing.Id).OrderBy(m => m.Position)
            .Select(m => new ContentPhotoDto(m.Id, m.ThumbUrl, m.Position, m.Hidden, m.Status)).ToListAsync(ct);
        return new ContentListingDto(listing.Id, listing.TenantId, business, listing.Title, listing.Description, listing.Status, photos);
    }

    // ---------- OrderLink stores and products ----------

    public async Task<ContentStoreDto> StoreAsync(Guid tenantId, CancellationToken ct)
    {
        await BusinessAsync(tenantId, Products.WhatsAppOrders, ct);
        var store = await db.Stores.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.TenantId == tenantId, ct) ?? throw new NotFoundException("Store");
        return await ToDtoAsync(store, ct);
    }

    public async Task<ContentStoreDto> EditStoreAsync(Guid tenantId, EditStoreContentRequest r, CancellationToken ct)
    {
        var reason = Reasons.Require(r.Reason);
        await BusinessAsync(tenantId, Products.WhatsAppOrders, ct);
        var store = await db.Stores.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.TenantId == tenantId, ct) ?? throw new NotFoundException("Store");
        var before = new { name = store.Name, description = store.Description, logoUrl = store.LogoUrl, coverUrl = store.CoverUrl };

        var changed = new List<string>();
        if (r.Name is not null)
        {
            var name = r.Name.Trim();
            if (name.Length is 0 or > 80) throw BadRequestException.Field("name", "Enter a store name of up to 80 characters.");
            if (name != store.Name) { store.Name = name; changed.Add("store name"); }
        }
        if (r.Description is not null)
        {
            var description = r.Description.Trim();
            if (description.Length > 500) throw BadRequestException.Field("description", "The description can have at most 500 characters.");
            var value = description.Length == 0 ? null : description;
            if (value != store.Description) { store.Description = value; changed.Add("store description"); }
        }
        if (r.RemoveLogo == true && store.LogoUrl is not null) { store.LogoUrl = null; changed.Add("logo removed"); }
        if (r.RemoveCover == true && store.CoverUrl is not null) { store.CoverUrl = null; changed.Add("cover image removed"); }
        if (changed.Count == 0) return await ToDtoAsync(store, ct);

        audit.Log("content.store_edit", nameof(Store), store.Id.ToString(), tenantId, before,
            new { name = store.Name, description = store.Description, logoUrl = store.LogoUrl, coverUrl = store.CoverUrl, reason, changed });
        await TellOwnerAsync(tenantId, Products.WhatsAppOrders, "your store", changed, reason,
            $"{urls.Web(Products.WhatsAppOrders)}/dashboard/settings", "/app/settings", ct);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(store, ct);
    }

    public async Task<ContentProductDto> EditProductAsync(Guid id, EditProductContentRequest r, CancellationToken ct)
    {
        var reason = Reasons.Require(r.Reason);
        var product = await db.Products.IgnoreQueryFilters().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Product");
        var images = await db.ProductImages.IgnoreQueryFilters().Where(i => i.ProductId == id).OrderBy(i => i.Position).ToListAsync(ct);
        var before = new { name = product.Name, description = product.Description, images = images.Select(i => i.Url).ToList() };

        var changed = new List<string>();
        if (r.Name is not null)
        {
            var name = r.Name.Trim();
            if (name.Length is 0 or > 120) throw BadRequestException.Field("name", "Enter a product name of up to 120 characters.");
            if (name != product.Name) { product.Name = name; changed.Add("name"); }
        }
        if (r.Description is not null)
        {
            var description = r.Description.Trim();
            if (description.Length > 2000) throw BadRequestException.Field("description", "The description can have at most 2,000 characters.");
            var value = description.Length == 0 ? null : description;
            if (value != product.Description) { product.Description = value; changed.Add("description"); }
        }
        if (r.ImageOrder is { } order)
        {
            if (order.Distinct().Count() != order.Count || order.Any(o => images.All(i => i.Id != o)))
                throw BadRequestException.Field("imageOrder", "Choose images of this product, each once.");
            var removed = images.Where(i => !order.Contains(i.Id)).ToList();
            if (removed.Count > 0) { db.ProductImages.RemoveRange(removed); changed.Add(removed.Count == 1 ? "1 image removed" : $"{removed.Count} images removed"); }
            var kept = order.Select(o => images.First(i => i.Id == o)).ToList();
            if (!kept.Select(i => i.Id).SequenceEqual(images.Where(i => order.Contains(i.Id)).Select(i => i.Id))) changed.Add("image order");
            for (var i = 0; i < kept.Count; i++) kept[i].Position = i;
        }
        if (changed.Count == 0) return await ProductDtoAsync(id, ct);

        audit.Log("content.product_edit", nameof(Product), id.ToString(), product.TenantId, before,
            new { name = product.Name, description = product.Description,
                images = (r.ImageOrder ?? images.Select(i => i.Id).ToList()).Select(o => images.First(i => i.Id == o).Url).ToList(), reason, changed });
        await TellOwnerAsync(product.TenantId, Products.WhatsAppOrders, $"your product \"{product.Name}\"", changed, reason,
            $"{urls.Web(Products.WhatsAppOrders)}/dashboard/products/{product.Id}", $"/app/products/{product.Id}", ct);
        await db.SaveChangesAsync(ct);
        return await ProductDtoAsync(id, ct);
    }

    private async Task<ContentStoreDto> ToDtoAsync(Store store, CancellationToken ct)
    {
        var business = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == store.TenantId).Select(t => t.Name).FirstAsync(ct);
        var products = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == store.TenantId).OrderBy(p => p.Position).ThenBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, p.Description }).Take(500).ToListAsync(ct);
        var ids = products.Select(p => p.Id).ToList();
        var images = (await db.ProductImages.IgnoreQueryFilters().AsNoTracking().Where(i => ids.Contains(i.ProductId)).OrderBy(i => i.Position)
            .ToListAsync(ct)).ToLookup(i => i.ProductId);
        return new ContentStoreDto(store.TenantId, business, store.Name, store.Description, store.LogoUrl, store.CoverUrl,
            products.Select(p => new ContentProductDto(p.Id, p.Name, p.Description, images[p.Id].Select(i => new ContentImageDto(i.Id, i.Url, i.Position)).ToList())).ToList());
    }

    private async Task<ContentProductDto> ProductDtoAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Products.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var images = await db.ProductImages.IgnoreQueryFilters().AsNoTracking().Where(i => i.ProductId == id).OrderBy(i => i.Position)
            .Select(i => new ContentImageDto(i.Id, i.Url, i.Position)).ToListAsync(ct);
        return new ContentProductDto(p.Id, p.Name, p.Description, images);
    }

    // ---------- Shared ----------

    /// <summary>404 unless the business exists and is of the given product (a listing editor for a store makes no sense).</summary>
    private async Task BusinessAsync(Guid tenantId, string product, CancellationToken ct)
    {
        if (!await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == tenantId && t.Product == product, ct)) throw new NotFoundException("Business");
    }

    /// <summary>Emails the owner what support changed, who did it and why; OrderLink owners also get it in the app. Saved with the edit.</summary>
    private async Task TellOwnerAsync(Guid tenantId, string product, string what, List<string> changed, string reason, string link, string? inAppLink,
        CancellationToken ct)
    {
        var admin = await db.Users.Where(u => u.Id == audit.ActorId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "LinkSuite support";
        var business = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Name).FirstAsync(ct);
        var owner = await (from m in db.Memberships.IgnoreQueryFilters()
                           join u in db.Users on m.UserId equals u.Id
                           where m.TenantId == tenantId && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active
                           select new { u.Id, u.Email, u.FullName }).FirstOrDefaultAsync(ct);
        if (owner is null) return;
        var summary = string.Join(", ", changed);
        if (owner.Email is not null)
            notifications.Email(owner.Email, "content.edited_by_support", new Dictionary<string, string>
            {
                ["name"] = owner.FullName, ["business"] = business, ["what"] = what, ["changes"] = summary, ["admin"] = admin, ["reason"] = reason,
                ["productName"] = Products.Brand(product), ["link"] = link,
            }, tenantId, owner.Id);
        if (inAppLink is not null)
            feed.Add(owner.Id, product, "content.edited_by_support", $"Support edited {what}", $"{admin} changed: {summary}. Reason: {reason}", inAppLink, tenantId);
    }
}
