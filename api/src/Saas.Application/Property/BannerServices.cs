using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Domain.Property;

namespace Saas.Application.Property;

// Wave 4 (4d): self-serve banner ads on search and city pages, booked by the week and paid to the platform like a boost.

public sealed record BannerSlotDto(string Code, string Name, string Description, int Width, int Height, int Capacity, long WeeklyPriceMinor,
    string Currency, bool NeedsCity);
public sealed record BannerCityDto(string Slug, string Name);
public sealed record BannerOptionsDto(IReadOnlyList<BannerSlotDto> Slots, IReadOnlyList<BannerCityDto> Cities);
public sealed record BannerWeekDto(DateOnly StartsOn, int Remaining);
public sealed record BannerImageDto(Guid Id, string SlotCode, MediaStatus Status, string? Url, int Width, int Height, string? Error);
public sealed record BookBannerRequest(string? Slot, string? City, DateOnly StartsOn, int Weeks, Guid ImageId, string? LinkUrl, string? AltText);
public sealed record BannerPurchaseDto(Guid BannerId, string AuthorizationUrl, long AmountMinor, DateTimeOffset HoldExpiresAt);
public sealed record VerifyBannerRequest(string Reference);
public sealed record BannerCreativeRequest(Guid? ImageId, string? LinkUrl, string? AltText);
/// <summary><c>Status</c> is the stored status, or <c>Expired</c> for an unpaid booking whose hold ran out.</summary>
public sealed record BannerBookingDto(Guid Id, string SlotCode, string SlotName, string? CitySlug, string? CityName, DateOnly StartsOn, DateOnly EndsOn,
    int Weeks, Guid ImageId, string ImageUrl, string LinkUrl, string AltText, long AmountMinor, string Currency, string Status, string? ModerationNote,
    DateTimeOffset HoldExpiresAt, DateTimeOffset? PaidAt, long RefundMinor, bool RefundPending, int Impressions, int Clicks, DateTimeOffset CreatedAt);
public sealed record AdminBannerDto(Guid Id, string BusinessName, string SlotCode, string SlotName, int Width, int Height, string? CityName,
    DateOnly StartsOn, DateOnly EndsOn, int Weeks, string ImageUrl, string LinkUrl, string AltText, long AmountMinor, string Currency, string Status,
    string? ModerationNote, DateTimeOffset? PaidAt, long RefundMinor, bool RefundPending, int Impressions, int Clicks, DateTimeOffset CreatedAt,
    int CreativeVersion);
/// <param name="CreativeVersion">The creative version the moderator looked at (from the queue). Required to approve; a decision on an older version is 409.</param>
public sealed record BannerDecisionRequest(bool Approve, string? Note, int? CreativeVersion = null);
/// <summary>A live banner for a public page. The page labels it "Ad".</summary>
public sealed record AdDto(Guid Id, string SlotCode, int Width, int Height, string ImageUrl, string LinkUrl, string AltText, string Advertiser);
public sealed record AdEventRequest(string? Kind);

public static class BannerRules
{
    /// <summary>
    /// The slots. <c>search-top</c> runs across the top of every search results page; <c>city-top</c> runs on one city's area guide and
    /// its search pages (the city and its areas). Capacity is how many banners share a slot in a week (they take turns).
    /// </summary>
    public static readonly IReadOnlyList<BannerSlotDto> Slots =
    [
        new("search-top", "Search results banner", "Across the top of every rent, buy and short-let search results page.", 1200, 200, 3, 2_000_000, "NGN", false),
        new("city-top", "City page banner", "On one city's area guide and on searches in that city and its areas.", 970, 250, 2, 1_000_000, "NGN", true),
    ];

    public static BannerSlotDto? Slot(string? code) => Slots.FirstOrDefault(s => s.Code == code?.Trim().ToLowerInvariant());

    /// <summary>An unpaid booking holds its weeks this long.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMinutes(30);
    public const int MaxWeeks = 8;
    /// <summary>The first week can start up to this many weeks ahead.</summary>
    public const int WeeksAhead = 12;
    public const long MaxImageBytes = 15 * 1024 * 1024;
    /// <summary>An image's shape may differ from the slot's by this much; it is then cropped to fit exactly.</summary>
    public const double AspectTolerance = 0.05;

    /// <summary>One lock for every booking change: bookings are few, and the capacity check must see every other booking.</summary>
    public const long LockKey = 0x0BA4_4E12_0001;

    public static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>The Monday after <paramref name="today"/> (Lagos); a week already running can't be booked.</summary>
    public static DateOnly FirstBookable(DateOnly today) => Monday(today).AddDays(7);

    public static string? CheckLink(string? link)
    {
        var l = link?.Trim() ?? "";
        if (l.Length is 0 or > 500 || !Uri.TryCreate(l, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !uri.Host.Contains('.'))
            return null;
        return uri.AbsoluteUri;
    }
}

/// <summary>Agencies book, pay for and track banners; the public pages fetch live ones and count impressions and clicks.</summary>
public sealed class BannerService(IAppDbContext db, ITenantContext tenant, ICurrentUser user, PropertyCore core, SalesGateways gateways,
    LocationTree locations, IFileStorage storage, NotificationQueue notifications, Auth.PlatformOptions platform, ILogger<BannerService> logger,
    IMemoryCache cache, DemoVisibility demo)
{
    private DateOnly Today => StayService.Today(core.Now);

    public async Task<BannerOptionsDto> OptionsAsync(CancellationToken ct)
    {
        var tree = await locations.GetAsync(ct);
        return new BannerOptionsDto(BannerRules.Slots, tree.All.Where(n => n.Kind == LocationKind.City).OrderBy(n => n.Name)
            .Select(n => new BannerCityDto(n.Slug, n.Name)).ToList());
    }

    /// <summary>Weeks still free in a slot (and city), from next Monday for <see cref="BannerRules.WeeksAhead"/> weeks.</summary>
    public async Task<IReadOnlyList<BannerWeekDto>> AvailabilityAsync(string code, string? city, CancellationToken ct)
    {
        var slot = BannerRules.Slot(code) ?? throw new NotFoundException("Slot");
        var cityId = await CityAsync(slot, city, ct);
        var first = BannerRules.FirstBookable(Today);
        var weeks = Enumerable.Range(0, BannerRules.WeeksAhead).Select(i => first.AddDays(7 * i)).ToList();
        var taken = await HoldingAsync(slot.Code, cityId, first, weeks[^1].AddDays(7), null, ct);
        return weeks.Select(w => new BannerWeekDto(w, Math.Max(0, slot.Capacity - taken.Count(b => b.StartsOn <= w && b.EndsOn > w)))).ToList();
    }

    private async Task<Guid?> CityAsync(BannerSlotDto slot, string? city, CancellationToken ct)
    {
        if (!slot.NeedsCity) return null;
        var tree = await locations.GetAsync(ct);
        var node = string.IsNullOrWhiteSpace(city) ? null : tree.Find(city);
        if (node is not { Kind: LocationKind.City }) throw BadRequestException.Field("city", "Choose the city the banner runs in.");
        return node.Id;
    }

    /// <summary>Bookings that take a place in the slot between the dates: paid ones, and unpaid ones whose hold hasn't run out.</summary>
    private async Task<List<(DateOnly StartsOn, DateOnly EndsOn)>> HoldingAsync(string slot, Guid? cityId, DateOnly from, DateOnly to, Guid? except,
        CancellationToken ct)
    {
        var now = core.Now;
        var rows = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.SlotCode == slot && b.CityId == cityId && b.StartsOn < to && b.EndsOn > from && b.Id != except
                        && (b.Status == BannerStatus.InReview || b.Status == BannerStatus.Approved || (b.Status == BannerStatus.Pending && b.HoldExpiresAt > now)))
            .Select(b => new { b.StartsOn, b.EndsOn }).ToListAsync(ct);
        return rows.Select(r => (r.StartsOn, r.EndsOn)).ToList();
    }

    /// <summary>The first full week between the dates, or null when every week has room.</summary>
    private async Task<DateOnly?> FullWeekAsync(BannerSlotDto slot, Guid? cityId, DateOnly startsOn, int weeks, Guid? except, CancellationToken ct)
    {
        var taken = await HoldingAsync(slot.Code, cityId, startsOn, startsOn.AddDays(7 * weeks), except, ct);
        for (var i = 0; i < weeks; i++)
        {
            var w = startsOn.AddDays(7 * i);
            if (taken.Count(b => b.StartsOn <= w && b.EndsOn > w) >= slot.Capacity) return w;
        }
        return null;
    }

    public async Task<BannerImageDto> UploadImageAsync(string? slotCode, Upload file, CancellationToken ct)
    {
        var slot = BannerRules.Slot(slotCode) ?? throw BadRequestException.Field("slot", "Choose a banner slot.");
        if (file.Length == 0) throw BadRequestException.Field("file", "That file is empty.");
        if (file.Length > BannerRules.MaxImageBytes) throw BadRequestException.Field("file", "Images can be up to 15 MB.");
        var head = new byte[12];
        var read = await file.Content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        var ext = ListingMediaService.Sniff(head.AsSpan(0, read)) ?? throw BadRequestException.Field("file", "Upload a JPEG, PNG or WebP image.");
        var tenantId = tenant.TenantId ?? throw new ForbiddenException();
        var image = new BannerImage { SlotCode = slot.Code, FileName = Path.GetFileName(file.FileName), OriginalKey = "" };
        image.OriginalKey = $"banners/{tenantId}/{image.Id:N}-original.{ext}";
        using (var content = new MemoryStream(file.Length > 0 ? (int)Math.Min(file.Length, BannerRules.MaxImageBytes) : 0))
        {
            content.Write(head, 0, read);
            await file.Content.CopyToAsync(content, ct);
            content.Position = 0;
            await storage.SaveAsync(image.OriginalKey, content, ListingMediaService.ContentTypeFor(ext), ct);
        }
        db.BannerImages.Add(image);
        await db.SaveChangesAsync(ct);
        return ToDto(image);
    }

    public async Task<BannerImageDto> ImageAsync(Guid id, CancellationToken ct) =>
        ToDto(await db.BannerImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Image"));

    public static string SizeKey(BannerImage i) => $"banners/{i.TenantId}/{i.Id:N}.webp";

    private static BannerImageDto ToDto(BannerImage i) => new(i.Id, i.SlotCode, i.Status, i.Url, i.Width, i.Height, i.Error);

    private async Task<BannerImage> ReadyImageAsync(Guid imageId, BannerSlotDto slot, CancellationToken ct)
    {
        var image = await db.BannerImages.AsNoTracking().FirstOrDefaultAsync(i => i.Id == imageId, ct);
        if (image is null || image.SlotCode != slot.Code) throw BadRequestException.Field("imageId", $"Upload an image for the {slot.Name.ToLowerInvariant()}.");
        if (image.Status != MediaStatus.Ready)
            throw BadRequestException.Field("imageId", image.Status == MediaStatus.Failed ? image.Error ?? "That image couldn't be used." : "The image is still processing. Try again in a moment.");
        return image;
    }

    private static (string Link, string Alt) Creative(string? link, string? alt)
    {
        var checkedLink = BannerRules.CheckLink(link) ?? throw BadRequestException.Field("linkUrl", "Use a full https:// address for where the banner goes.");
        var a = alt?.Trim() ?? "";
        if (a.Length is < 3 or > 150) throw BadRequestException.Field("altText", "Describe the banner in 3 to 150 characters, for people who can't see it.");
        return (checkedLink, a);
    }

    public async Task<BannerPurchaseDto> BookAsync(BookBannerRequest r, CancellationToken ct)
    {
        // A demo agency books nothing it would pay for (409 demo_business).
        if (tenant.TenantId is { } current && await db.IsDemoAsync(current, ct)) throw new ConflictException(DemoRules.PaymentRefused, "demo_business");
        var slot = BannerRules.Slot(r.Slot) ?? throw BadRequestException.Field("slot", "Choose a banner slot.");
        var cityId = await CityAsync(slot, r.City, ct);
        var first = BannerRules.FirstBookable(Today);
        if (r.StartsOn.DayOfWeek != DayOfWeek.Monday || r.StartsOn < first || r.StartsOn > first.AddDays(7 * (BannerRules.WeeksAhead - 1)))
            throw BadRequestException.Field("startsOn", $"Start on a Monday from {first:d MMM} to {first.AddDays(7 * (BannerRules.WeeksAhead - 1)):d MMM}.");
        if (r.Weeks is < 1 or > BannerRules.MaxWeeks) throw BadRequestException.Field("weeks", $"Book 1 to {BannerRules.MaxWeeks} weeks.");
        var image = await ReadyImageAsync(r.ImageId, slot, ct);
        var (link, alt) = Creative(r.LinkUrl, r.AltText);
        var gateway = await gateways.ForCheckoutAsync(ct);
        var me = user.UserId ?? throw new ForbiddenException();
        var tenantId = tenant.TenantId ?? throw new ForbiddenException();

        BannerBooking booking;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockAsync(BannerRules.LockKey, ct);
            var now = core.Now;
            var endsOn = r.StartsOn.AddDays(7 * r.Weeks);
            // This agency's own unpaid holds on these weeks are released: booking again replaces them (a late payment for one is refunded).
            await db.BannerBookings.Where(b => b.SlotCode == slot.Code && b.CityId == cityId && b.Status == BannerStatus.Pending && b.HoldExpiresAt > now
                                               && b.StartsOn < endsOn && b.EndsOn > r.StartsOn)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Cancelled).SetProperty(b => b.CancelledAt, (DateTimeOffset?)now), ct);
            if (await FullWeekAsync(slot, cityId, r.StartsOn, r.Weeks, null, ct) is { } full)
                throw new ConflictException($"The {slot.Name.ToLowerInvariant()} is fully booked for the week of {full:d MMM}. Choose other weeks.");
            booking = new BannerBooking
            {
                SlotCode = slot.Code, CityId = cityId, StartsOn = r.StartsOn, Weeks = r.Weeks, EndsOn = endsOn, ImageId = image.Id, ImageUrl = image.Url!,
                LinkUrl = link, AltText = alt, AmountMinor = slot.WeeklyPriceMinor * r.Weeks, Currency = slot.Currency, Reference = "",
                Provider = gateway.Name, BuyerUserId = me, HoldExpiresAt = now + BannerRules.Hold, TenantId = tenantId,
            };
            booking.Reference = $"ban_{booking.Id:N}";
            db.BannerBookings.Add(booking);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        var email = await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstAsync(ct);
        var url = await gateway.InitializeAsync(new PaymentInit(email!, booking.AmountMinor, booking.Currency, booking.Reference,
            SalesGateways.ReturnUrl(gateway, $"{core.Web}/studio/banners/{booking.Id}", booking.Reference),
            new()
            {
                ["banner"] = slot.Name, ["weeks"] = r.Weeks.ToString(System.Globalization.CultureInfo.InvariantCulture), ["tenantId"] = tenantId.ToString(),
                ["productName"] = $"PropertyLink {slot.Name}", ["productDescription"] = $"{r.Weeks} week(s) from {r.StartsOn:d MMM yyyy}",
            }), ct);
        return new BannerPurchaseDto(booking.Id, url, booking.AmountMinor, booking.HoldExpiresAt);
    }

    public async Task<BannerBookingDto> VerifyAsync(Guid id, VerifyBannerRequest r, CancellationToken ct)
    {
        var booking = await db.BannerBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Banner");
        if (booking.PaidAt is null && booking.Status is BannerStatus.Pending or BannerStatus.Cancelled && r.Reference == booking.Reference
            && await gateways.PaidAsync(booking.Provider, booking.Reference, ct) is { } charge)
            await ConfirmAsync(charge.Reference, charge.AmountMinor, charge.Currency, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// A paid booking (return page, webhook or re-check; safe to run twice). The amount and currency must match. A payment that lands after
    /// the hold ran out still counts if its weeks have room; otherwise, or when the agency cancelled the booking meanwhile, it is refunded.
    /// </summary>
    public async Task ConfirmAsync(string reference, long amountMinor, string currency, CancellationToken ct)
    {
        var booking = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Reference == reference, ct);
        if (booking is null || booking.PaidAt is not null || booking.RefundMinor != 0 || booking.Status is not (BannerStatus.Pending or BannerStatus.Cancelled)) return;
        if (amountMinor != booking.AmountMinor || !string.Equals(currency, booking.Currency, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Banner {Reference}: paid {Amount} {Currency}, expected {Total} {Expected}", reference, amountMinor, currency, booking.AmountMinor, booking.Currency);
            await AlertMismatchAsync(booking, amountMinor, currency, ct);
            return;
        }
        core.UseTenantOf(booking.TenantId);
        var slot = BannerRules.Slot(booking.SlotCode)!;
        bool confirmed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockAsync(BannerRules.LockKey, ct);
            var now = core.Now;
            confirmed = booking.Status == BannerStatus.Pending
                        && await FullWeekAsync(slot, booking.CityId, booking.StartsOn, booking.Weeks, booking.Id, ct) is null
                        && await db.BannerBookings.Where(b => b.Id == booking.Id && b.Status == BannerStatus.Pending && b.PaidAt == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.InReview).SetProperty(b => b.PaidAt, (DateTimeOffset?)now), ct) == 1;
            if (confirmed) await tx.CommitAsync(ct);
        }
        if (confirmed) return;
        await RefundLatePaymentAsync(booking, amountMinor, ct);
    }

    /// <summary>Gives back a payment for weeks that are no longer available (or a booking cancelled before the payment arrived), once.</summary>
    private async Task RefundLatePaymentAsync(BannerBooking booking, long amountMinor, CancellationToken ct)
    {
        var now = core.Now;
        var attempts = booking.RefundAttempts;
        var claimed = await db.BannerBookings.Where(b => b.Id == booking.Id && b.PaidAt == null && b.RefundMinor == 0 && b.RefundAttempts == attempts
                                                         && (b.Status == BannerStatus.Pending || b.Status == BannerStatus.Cancelled))
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Cancelled).SetProperty(b => b.CancelledAt, b => (DateTimeOffset?)(b.CancelledAt ?? now))
                .SetProperty(b => b.PaidAt, (DateTimeOffset?)now).SetProperty(b => b.RefundMinor, amountMinor).SetProperty(b => b.RefundAttempts, attempts + 1), ct);
        if (claimed == 0) return;
        bool sent;
        try
        {
            sent = await gateways.RefundAsync(booking.Provider, booking.Reference, amountMinor, attempts + 1, ct);
        }
        catch (RefundRefusedException)
        {
            // Definitely not refunded: unclaim it, so the re-check (or the next callback) tries again with a new attempt.
            await db.BannerBookings.Where(b => b.Id == booking.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.PaidAt, (DateTimeOffset?)null)
                .SetProperty(b => b.RefundMinor, 0L), CancellationToken.None);
            throw;
        }
        ct = CancellationToken.None;
        if (!sent) await db.BannerBookings.Where(b => b.Id == booking.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.RefundPendingSince, (DateTimeOffset?)now), ct);
        logger.LogInformation("Banner {Reference}: payment arrived after its weeks were taken or it was cancelled; refunded {Amount}", booking.Reference, amountMinor);
        await EmailBuyerAsync(booking, "banner.refunded", new()
        {
            ["amount"] = Money.Format(amountMinor, booking.Currency),
            ["reason"] = booking.Status == BannerStatus.Cancelled
                ? "The booking was cancelled before your payment reached us"
                : "Your payment arrived after the hold on these weeks ran out, and they were booked by others",
        }, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task EmailBuyerAsync(BannerBooking b, string template, Dictionary<string, string> extra, CancellationToken ct)
    {
        var email = b.BuyerUserId is { } buyer ? await db.Users.Where(u => u.Id == buyer).Select(u => u.Email).FirstOrDefaultAsync(ct) : null;
        email ??= await core.OwnerEmailAsync(b.TenantId, ct);
        if (email is null) return;
        var slot = BannerRules.Slot(b.SlotCode);
        var payload = new Dictionary<string, string>
        {
            ["banner"] = slot?.Name ?? "Banner", ["dates"] = $"{b.StartsOn:d MMM} to {b.EndsOn.AddDays(-1):d MMM yyyy}", ["reference"] = b.Reference,
            ["link"] = $"{core.Web}/studio/banners/{b.Id}",
        };
        foreach (var (k, v) in extra) payload[k] = v;
        notifications.Email(email, template, payload, b.TenantId, b.BuyerUserId);
    }

    private async Task AlertMismatchAsync(BannerBooking booking, long paidMinor, string paidCurrency, CancellationToken ct)
    {
        var now = core.Now;
        var claimed = await db.BannerBookings.IgnoreQueryFilters().Where(b => b.Id == booking.Id && b.MismatchAlertedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.MismatchAlertedAt, now), ct);
        if (claimed == 0) return;
        var paid = Money.Format(paidMinor, paidCurrency.ToUpperInvariant());
        var expected = Money.Format(booking.AmountMinor, booking.Currency);
        await EmailBuyerAsync(booking, "banner.payment_mismatch", new() { ["paid"] = paid, ["expected"] = expected }, ct);
        var finance = await (from a in db.PlatformAdmins join u in db.Users on a.UserId equals u.Id
                             where a.RemovedAt == null && (a.Role == PlatformRole.Finance || a.Role == PlatformRole.SuperAdmin) && u.Email != null
                             select u.Email!).Distinct().ToListAsync(ct);
        if (finance.Count == 0) finance = platform.AdminEmails.Select(e => e.Trim()).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var email in finance)
            notifications.Email(email, "payments.mismatch", new()
            {
                ["kind"] = "Banner ad", ["listing"] = BannerRules.Slot(booking.SlotCode)?.Name ?? "a banner", ["paid"] = paid, ["expected"] = expected,
                ["reference"] = booking.Reference,
            });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The agency cancels a booking it hasn't paid for; its weeks are free again at once.</summary>
    public async Task<BannerBookingDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var now = core.Now;
        var changed = await db.BannerBookings.Where(b => b.Id == id && b.Status == BannerStatus.Pending && b.PaidAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Cancelled).SetProperty(b => b.CancelledAt, (DateTimeOffset?)now), ct);
        if (changed == 0)
        {
            _ = await db.BannerBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Banner");
            throw new ConflictException("Only a booking that isn't paid yet can be cancelled.");
        }
        return await GetAsync(id, ct);
    }

    public const string NotEditable = "Only a banner waiting for payment or review can be changed.";

    /// <summary>
    /// Changes the image, link or alt text while the booking waits for payment or review. Every change is a new creative version; a paid
    /// banner stays in review, and a moderator's decision on an earlier version is refused. An approved (or rejected) banner is final: the
    /// change is conditional on the status, so one racing an approval can't land on the approved banner.
    /// </summary>
    public async Task<BannerBookingDto> UpdateCreativeAsync(Guid id, BannerCreativeRequest r, CancellationToken ct)
    {
        var current = await db.BannerBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Banner");
        if (current.Status is not (BannerStatus.Pending or BannerStatus.InReview)) throw new ConflictException(NotEditable);
        var slot = BannerRules.Slot(current.SlotCode)!;
        var (link, alt) = Creative(r.LinkUrl, r.AltText);
        var image = r.ImageId is { } imageId && imageId != current.ImageId ? await ReadyImageAsync(imageId, slot, ct) : null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Claims the next version only while the banner is still editable and nobody changed it since it was read; this also holds the row
        // until the commit, so an approval of the old version waits and then finds the version moved on.
        var version = current.CreativeVersion;
        if (await db.BannerBookings.Where(b => b.Id == id && (b.Status == BannerStatus.Pending || b.Status == BannerStatus.InReview) && b.CreativeVersion == version)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.CreativeVersion, version + 1), ct) == 0)
            throw new ConflictException("This banner was approved, rejected or changed meanwhile. Reload it and try again.");
        var booking = await db.BannerBookings.FirstAsync(b => b.Id == id, ct);
        if (image is not null)
        {
            booking.ImageId = image.Id;
            booking.ImageUrl = image.Url!;
        }
        booking.LinkUrl = link;
        booking.AltText = alt;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<BannerBookingDto>> ListAsync(CancellationToken ct)
    {
        var rows = await db.BannerBookings.AsNoTracking().OrderByDescending(b => b.CreatedAt).Take(200).ToListAsync(ct);
        return await ToDtosAsync(rows, ct);
    }

    public async Task<BannerBookingDto> GetAsync(Guid id, CancellationToken ct) =>
        (await ToDtosAsync([await db.BannerBookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Banner")], ct))[0];

    public static string StatusOf(BannerBooking b, DateTimeOffset now) =>
        b.Status == BannerStatus.Pending && b.PaidAt == null && b.HoldExpiresAt <= now ? "Expired" : b.Status.ToString();

    private async Task<List<BannerBookingDto>> ToDtosAsync(List<BannerBooking> rows, CancellationToken ct)
    {
        var tree = await locations.GetAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var stats = await db.BannerStats.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.BookingId)).GroupBy(s => s.BookingId)
            .Select(g => new { g.Key, Impressions = g.Sum(s => s.Impressions), Clicks = g.Sum(s => s.Clicks) }).ToDictionaryAsync(x => x.Key, ct);
        var now = core.Now;
        return rows.Select(b =>
        {
            var city = b.CityId is { } c ? tree.Find(c) : null;
            var s = stats.GetValueOrDefault(b.Id);
            return new BannerBookingDto(b.Id, b.SlotCode, BannerRules.Slot(b.SlotCode)?.Name ?? b.SlotCode, city?.Slug, city?.Name, b.StartsOn, b.EndsOn,
                b.Weeks, b.ImageId, b.ImageUrl, b.LinkUrl, b.AltText, b.AmountMinor, b.Currency, StatusOf(b, now), b.ModerationNote, b.HoldExpiresAt,
                b.PaidAt, b.RefundMinor, b.RefundPendingSince is not null, s?.Impressions ?? 0, s?.Clicks ?? 0, b.CreatedAt);
        }).ToList();
    }

    // Public

    /// <summary>
    /// Live banners for a public page, at most one per slot, picked at random from those running this week (they take turns).
    /// <paramref name="page"/> is <c>search</c> (every search page; plus the city banner when <paramref name="location"/> is in a city)
    /// or <c>city</c> (an area guide: the city banner only).
    /// </summary>
    public async Task<IReadOnlyList<AdDto>> LiveAsync(string? page, string? location, CancellationToken ct)
    {
        var codes = new List<(string Code, Guid? CityId)>();
        Guid? cityId = null;
        if (!string.IsNullOrWhiteSpace(location))
        {
            var tree = await locations.GetAsync(ct);
            if (tree.Find(location) is { } node) cityId = tree.Breadcrumb(node.Id).FirstOrDefault(n => n.Kind == LocationKind.City)?.Id;
        }
        if (page == "search") codes.Add(("search-top", null));
        if (page is "search" or "city" && cityId is not null) codes.Add(("city-top", cityId));
        var today = Today;
        var ads = new List<AdDto>();
        // A demo agency's banner (the seeder makes none live, and a demo agency can't pay for one) never shows to the public.
        var hidden = codes.Count == 0 ? null : await demo.HiddenTenantsAsync(ct);
        foreach (var (code, city) in codes)
        {
            var slot = BannerRules.Slot(code)!;
            var row = await (from b in db.BannerBookings.IgnoreQueryFilters().AsNoTracking()
                             join a in db.AgencyProfiles.IgnoreQueryFilters() on b.TenantId equals a.TenantId
                             where b.SlotCode == code && b.CityId == city && b.Status == BannerStatus.Approved && b.StartsOn <= today && b.EndsOn > today
                                   && db.Tenants.Any(t => t.Id == b.TenantId && t.Status == TenantStatus.Active) && !hidden!.Contains(b.TenantId)
                             orderby EF.Functions.Random()
                             select new { b.Id, b.ImageUrl, b.LinkUrl, b.AltText, a.Name }).FirstOrDefaultAsync(ct);
            if (row is not null) ads.Add(new AdDto(row.Id, code, slot.Width, slot.Height, row.ImageUrl, row.LinkUrl, row.AltText, row.Name));
        }
        return ads;
    }

    /// <summary>Per-process salt for the in-memory duplicate check, so even the memory holds no plain IP.</summary>
    private static readonly byte[] EventSalt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// Counts an impression or a click on a live banner, once per visitor (IP) per banner per kind per Lagos day: repeats are answered the
    /// same (204) and not counted. The duplicate check lives in this server's memory only, under a salted hash of the IP, for up to a day;
    /// only the count is stored: no IP, cookie or visitor id.
    /// </summary>
    public async Task RecordAsync(Guid id, AdEventRequest r, CancellationToken ct)
    {
        var click = r.Kind switch
        {
            "Click" or "click" => true,
            "Impression" or "impression" => false,
            _ => throw BadRequestException.Field("kind", "Send Impression or Click."),
        };
        var today = Today;
        var booking = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.Id == id && b.Status == BannerStatus.Approved && b.StartsOn <= today && b.EndsOn > today)
            .Select(b => new { b.TenantId }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Banner");
        var visitor = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(EventSalt,
            System.Text.Encoding.UTF8.GetBytes(user.IpAddress ?? "unknown")))[..32];
        var key = $"ad-event:{id:N}:{today:yyyyMMdd}:{(click ? "c" : "i")}:{visitor}";
        if (cache.TryGetValue(key, out _)) return;
        cache.Set(key, true, TimeSpan.FromHours(25));
        await db.AddBannerStatAsync(booking.TenantId, id, today, click, ct);
    }
}

/// <summary>Banner moderation in the admin console. Rejecting refunds the payment in full through the provider that took it.</summary>
public sealed class BannerAdminService(IAppDbContext db, PropertyCore core, SalesGateways gateways, PlatformAudit audit, LocationTree locations,
    NotificationQueue notifications, ILogger<BannerAdminService> logger)
{
    public async Task<IReadOnlyList<AdminBannerDto>> ListAsync(string? status, CancellationToken ct)
    {
        var q = db.BannerBookings.IgnoreQueryFilters().AsNoTracking();
        if (Enum.TryParse<BannerStatus>(status, true, out var s)) q = q.Where(b => b.Status == s);
        else q = q.Where(b => (b.Status != BannerStatus.Pending && b.Status != BannerStatus.Cancelled) || b.PaidAt != null); // unpaid bookings aren't moderators' business
        var rows = await (from b in q
                          join t in db.Tenants.IgnoreQueryFilters() on b.TenantId equals t.Id
                          orderby b.Status == BannerStatus.InReview descending, b.PaidAt
                          select new { B = b, t.Name }).Take(300).ToListAsync(ct);
        var ids = rows.Select(r => r.B.Id).ToList();
        var stats = await db.BannerStats.IgnoreQueryFilters().AsNoTracking().Where(x => ids.Contains(x.BookingId)).GroupBy(x => x.BookingId)
            .Select(g => new { g.Key, Impressions = g.Sum(x => x.Impressions), Clicks = g.Sum(x => x.Clicks) }).ToDictionaryAsync(x => x.Key, ct);
        var tree = await locations.GetAsync(ct);
        var now = core.Now;
        return rows.Select(r =>
        {
            var b = r.B;
            var slot = BannerRules.Slot(b.SlotCode);
            var st = stats.GetValueOrDefault(b.Id);
            return new AdminBannerDto(b.Id, r.Name, b.SlotCode, slot?.Name ?? b.SlotCode, slot?.Width ?? 0, slot?.Height ?? 0,
                b.CityId is { } c ? tree.Find(c)?.Name : null, b.StartsOn, b.EndsOn, b.Weeks, b.ImageUrl, b.LinkUrl, b.AltText, b.AmountMinor, b.Currency,
                BannerService.StatusOf(b, now), b.ModerationNote, b.PaidAt, b.RefundMinor, b.RefundPendingSince is not null, st?.Impressions ?? 0,
                st?.Clicks ?? 0, b.CreatedAt, b.CreativeVersion);
        }).ToList();
    }

    public async Task DecideAsync(Guid id, BannerDecisionRequest r, CancellationToken ct)
    {
        var booking = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Banner");
        if (r.Approve && r.CreativeVersion is null)
            throw BadRequestException.Field("creativeVersion", "Send the creative version you reviewed (reload the queue).");
        if (booking.Status != BannerStatus.InReview) throw new ConflictException("Only a paid banner waiting for review can be approved or rejected.");
        // A decision is on the creative the moderator saw: the agency may have changed it since the queue was loaded.
        var seen = r.CreativeVersion ?? booking.CreativeVersion;
        if (seen != booking.CreativeVersion) throw new ConflictException(Changed, "banner_changed");
        var now = core.Now;
        var me = audit.ActorId;
        core.UseTenantOf(booking.TenantId);
        if (r.Approve)
        {
            if (await db.BannerBookings.Where(b => b.Id == id && b.Status == BannerStatus.InReview && b.CreativeVersion == seen)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Approved).SetProperty(b => b.ReviewedAt, (DateTimeOffset?)now)
                        .SetProperty(b => b.ReviewedBy, (Guid?)me).SetProperty(b => b.ModerationNote, (string?)null), ct) == 0)
                throw await LostAsync(id, seen, ct);
            booking = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking().FirstAsync(b => b.Id == id, ct);
            audit.Log("banner.approve", nameof(BannerBooking), id.ToString(), booking.TenantId);
            await EmailAsync(booking, "banner.approved", new(), ct);
            await db.SaveChangesAsync(ct);
            return;
        }
        var note = r.Note?.Trim() ?? "";
        if (note.Length is < 3 or > 500) throw BadRequestException.Field("note", "Tell the agency why (3 to 500 characters).");
        var attempts = booking.RefundAttempts;
        if (await db.BannerBookings.Where(b => b.Id == id && b.Status == BannerStatus.InReview && b.RefundAttempts == attempts && b.CreativeVersion == seen)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.Rejected).SetProperty(b => b.ModerationNote, note)
                    .SetProperty(b => b.ReviewedAt, (DateTimeOffset?)now).SetProperty(b => b.ReviewedBy, (Guid?)me)
                    .SetProperty(b => b.RefundMinor, booking.AmountMinor).SetProperty(b => b.RefundAttempts, attempts + 1), ct) == 0)
            throw await LostAsync(id, seen, ct);
        bool sent;
        try
        {
            sent = await gateways.RefundAsync(booking.Provider, booking.Reference, booking.AmountMinor, attempts + 1, ct);
        }
        catch (RefundRefusedException)
        {
            // Not refunded: back in the queue as it was, so the moderator can try again.
            await db.BannerBookings.Where(b => b.Id == id).ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BannerStatus.InReview)
                .SetProperty(b => b.ModerationNote, (string?)null).SetProperty(b => b.ReviewedAt, (DateTimeOffset?)null)
                .SetProperty(b => b.ReviewedBy, (Guid?)null).SetProperty(b => b.RefundMinor, 0L), CancellationToken.None);
            throw;
        }
        ct = CancellationToken.None;
        if (!sent) await db.BannerBookings.Where(b => b.Id == id).ExecuteUpdateAsync(s => s.SetProperty(b => b.RefundPendingSince, (DateTimeOffset?)now), ct);
        logger.LogInformation("Banner {Reference} rejected; refunded {Amount}", booking.Reference, booking.AmountMinor);
        audit.Log("banner.reject", nameof(BannerBooking), id.ToString(), booking.TenantId, after: new { note, refundMinor = booking.AmountMinor });
        await EmailAsync(booking, "banner.rejected", new() { ["note"] = note, ["amount"] = Money.Format(booking.AmountMinor, booking.Currency) }, ct);
        await db.SaveChangesAsync(ct);
    }

    public const string Changed = "The agency changed this banner after you opened it. Look at it again before deciding.";

    /// <summary>Why a conditional decision changed nothing: the creative moved on, or someone else decided first.</summary>
    private async Task<ConflictException> LostAsync(Guid id, int seen, CancellationToken ct)
    {
        var now = await db.BannerBookings.IgnoreQueryFilters().AsNoTracking().Where(b => b.Id == id).Select(b => new { b.Status, b.CreativeVersion }).FirstAsync(ct);
        return now.Status == BannerStatus.InReview && now.CreativeVersion != seen
            ? new ConflictException(Changed, "banner_changed")
            : new ConflictException("Someone else decided this banner first.");
    }

    private async Task EmailAsync(BannerBooking b, string template, Dictionary<string, string> extra, CancellationToken ct)
    {
        var email = b.BuyerUserId is { } buyer ? await db.Users.Where(u => u.Id == buyer).Select(u => u.Email).FirstOrDefaultAsync(ct) : null;
        email ??= await core.OwnerEmailAsync(b.TenantId, ct);
        if (email is null) return;
        var payload = new Dictionary<string, string>
        {
            ["banner"] = BannerRules.Slot(b.SlotCode)?.Name ?? "Banner", ["dates"] = $"{b.StartsOn:d MMM} to {b.EndsOn.AddDays(-1):d MMM yyyy}",
            ["reference"] = b.Reference, ["link"] = $"{core.Web}/studio/banners/{b.Id}",
        };
        foreach (var (k, v) in extra) payload[k] = v;
        notifications.Email(email, template, payload, b.TenantId, b.BuyerUserId);
    }
}
