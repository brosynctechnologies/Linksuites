using Saas.Domain.Common;

namespace Saas.Domain.Property;

// Wave 4 (4d): partner leads, banner ads and the guides blog.

// Partner leads (global: partners belong to the platform; consents to seekers)

/// <summary>The kinds of offer a seeker can opt in to.</summary>
public enum PartnerCategory { Mortgage, Movers, Interior }

/// <summary>A business the platform has approved to receive leads (a mortgage lender, a moving company, an interior designer).</summary>
public class Partner : Entity
{
    public required string Name { get; set; }
    public List<PartnerCategory> Categories { get; set; } = [];
    /// <summary>Where leads are emailed.</summary>
    public required string ContactEmail { get; set; }
    public string? Website { get; set; }
    public string? Description { get; set; }
    /// <summary>Only active partners receive leads.</summary>
    public bool Active { get; set; } = true;
}

/// <summary>Where the seeker ticked the box.</summary>
public enum ConsentSource { Enquiry, SavedSearch, Profile }

/// <summary>
/// A seeker's explicit opt-in to offers from partners in the chosen categories, with exactly what they agreed to share. Leads are only
/// ever built from one of these; a withdrawn consent sends nothing more, and the partners who had it are asked to delete it.
/// </summary>
public class PartnerConsent : Entity
{
    public Guid UserId { get; set; }
    public List<PartnerCategory> Categories { get; set; } = [];
    public ConsentSource Source { get; set; }
    /// <summary>The enquiry or saved search the box was ticked on.</summary>
    public Guid? SourceId { get; set; }
    // What is shared with partners: a snapshot taken when the seeker ticked the box.
    public required string Name { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public Guid? ListingId { get; set; }
    public string? ListingTitle { get; set; }
    public string? ListingUrl { get; set; }
    public string? Area { get; set; }
    public string? Budget { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
}

/// <summary>One partner's copy of a consent: who received what, and when. Partner name and email are kept as they were when sent.</summary>
public class PartnerLead : Entity
{
    public Guid ConsentId { get; set; }
    public Guid PartnerId { get; set; }
    /// <summary>The seeker, so a partner gets at most one lead per seeker per category in a while.</summary>
    public Guid UserId { get; set; }
    public required string PartnerName { get; set; }
    public required string PartnerEmail { get; set; }
    public List<PartnerCategory> Categories { get; set; } = [];
    /// <summary>When the partner was told the seeker withdrew.</summary>
    public DateTimeOffset? WithdrawalSentAt { get; set; }
}

// Banner ads (tenant-owned: an agency books them)

/// <summary>
/// <c>Pending</c>: waiting for payment (the hold keeps its weeks for a while). <c>InReview</c>: paid, waiting for a moderator.
/// <c>Approved</c>: shown during its weeks. <c>Rejected</c>: a moderator turned it down and the payment was refunded.
/// <c>Cancelled</c>: the agency cancelled it before paying, or the payment arrived after its weeks were taken (refunded).
/// </summary>
public enum BannerStatus { Pending, InReview, Approved, Rejected, Cancelled }

/// <summary>An uploaded banner image, cut to its slot's size by the photo processor (no watermark).</summary>
public class BannerImage : TenantEntity
{
    public required string SlotCode { get; set; }
    public required string OriginalKey { get; set; }
    public string FileName { get; set; } = "";
    public string? Url { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public MediaStatus Status { get; set; } = MediaStatus.Processing;
    public string? Error { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
}

/// <summary>A banner booked for whole weeks (Monday to Sunday, Lagos time) in a slot, paid to the platform like a boost.</summary>
[Audited]
public class BannerBooking : TenantEntity
{
    public required string SlotCode { get; set; }
    /// <summary>The city a city-page banner runs in; null for slots that run everywhere.</summary>
    public Guid? CityId { get; set; }
    /// <summary>A Monday.</summary>
    public DateOnly StartsOn { get; set; }
    public int Weeks { get; set; }
    /// <summary>The Monday after the last week (exclusive).</summary>
    public DateOnly EndsOn { get; set; }
    public Guid ImageId { get; set; }
    public required string ImageUrl { get; set; }
    public required string LinkUrl { get; set; }
    public required string AltText { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "NGN";
    public required string Reference { get; set; }
    /// <summary>The provider that took the payment (<c>paystack</c> or <c>opay</c>); verify, callbacks, re-checks and refunds go to it.</summary>
    public string Provider { get; set; } = "paystack";
    public DateTimeOffset? RecheckedAt { get; set; }
    public Guid? BuyerUserId { get; set; }
    public BannerStatus Status { get; set; } = BannerStatus.Pending;
    /// <summary>An unpaid booking holds its weeks until then.</summary>
    public DateTimeOffset HoldExpiresAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public DateTimeOffset? MismatchAlertedAt { get; set; }
    public string? ModerationNote { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public long RefundMinor { get; set; }
    public int RefundAttempts { get; set; }
    public DateTimeOffset? RefundPendingSince { get; set; }
    public DateTimeOffset? RefundAlertedAt { get; set; }
    /// <summary>
    /// Goes up by one with every change to the image, link or alt text. The moderation queue shows it and a decision names it, so a
    /// moderator approves only the creative they saw.
    /// </summary>
    public int CreativeVersion { get; set; }
}

/// <summary>Daily counters per banner: counts only, no visitor identifiers.</summary>
public class BannerStatDay : TenantEntity
{
    public Guid BookingId { get; set; }
    public DateOnly Day { get; set; }
    public int Impressions { get; set; }
    public int Clicks { get; set; }
}

// Guides (global: written by platform admins)

public enum ArticleStatus { Draft, Published }

/// <summary>An area guide or renting tip, written in the admin console in a small, safe markdown.</summary>
public class Article : Entity
{
    public required string Title { get; set; }
    /// <summary>Globally unique, used in <c>/guides/{slug}</c>.</summary>
    public required string Slug { get; set; }
    public string Summary { get; set; } = "";
    public string Body { get; set; } = "";
    public Guid? CoverImageId { get; set; }
    public string? CoverUrl { get; set; }
    public List<string> Tags { get; set; } = [];
    /// <summary>Locations the guide is about; it is listed on their area pages.</summary>
    public List<Guid> AreaIds { get; set; } = [];
    public ArticleStatus Status { get; set; } = ArticleStatus.Draft;
    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? AuthorUserId { get; set; }
    public string AuthorName { get; set; } = "";
}

/// <summary>An image for guides (a cover or an inline picture), resized to WebP by the photo processor.</summary>
public class ArticleImage : Entity
{
    public required string OriginalKey { get; set; }
    public string FileName { get; set; } = "";
    public string? Url { get; set; }
    public string? CardUrl { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public MediaStatus Status { get; set; } = MediaStatus.Processing;
    public string? Error { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public Guid? UploadedBy { get; set; }
}
