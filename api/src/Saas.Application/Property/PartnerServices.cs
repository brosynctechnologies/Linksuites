using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Property;

namespace Saas.Application.Property;

// Wave 4 (4d): partner leads. A seeker ticks an unticked box ("send me offers from partners") on an enquiry, a saved search or their
// profile; the approved, active partners in the chosen categories are emailed what the seeker shared. Nothing is ever sent without one.

public sealed record PartnerCategoryDto(PartnerCategory Category, string Name, string Description);
public sealed record PartnerDto(Guid Id, string Name, IReadOnlyList<PartnerCategory> Categories, string ContactEmail, string? Website, string? Description,
    bool Active, int LeadCount, DateTimeOffset? LastLeadAt, DateTimeOffset CreatedAt);
public sealed record SavePartnerRequest(string? Name, IReadOnlyList<PartnerCategory>? Categories, string? ContactEmail, string? Website, string? Description, bool Active = true);

/// <summary>What the seeker shared with partners under one consent.</summary>
public sealed record SharedDetailsDto(string Name, string? Phone, string? Email, string? ListingTitle, string? ListingUrl, string? Area, string? Budget);
public sealed record SharedWithDto(string PartnerName, IReadOnlyList<PartnerCategory> Categories, DateTimeOffset SentAt);
public sealed record PartnerConsentDto(Guid Id, ConsentSource Source, IReadOnlyList<PartnerCategory> Categories, SharedDetailsDto Shared,
    IReadOnlyList<SharedWithDto> SharedWith, DateTimeOffset CreatedAt, DateTimeOffset? WithdrawnAt);
public sealed record PartnerOffersDto(IReadOnlyList<PartnerCategoryDto> Categories, IReadOnlyList<PartnerConsentDto> Consents);
/// <summary>An opt-in from the profile page: the categories, and optionally a phone, the area and the budget to share.</summary>
public sealed record PartnerOptInRequest(IReadOnlyList<PartnerCategory>? Categories, string? Phone, string? Area, string? Budget);

public static class PartnerRules
{
    /// <summary>A partner hears about the same seeker in a category at most once in this window, however many boxes they tick.</summary>
    public static readonly TimeSpan LeadCooldown = TimeSpan.FromDays(30);

    public static readonly IReadOnlyList<PartnerCategoryDto> Categories =
    [
        new(PartnerCategory.Mortgage, "Mortgage", "Mortgage and home-loan offers"),
        new(PartnerCategory.Movers, "Movers", "Moving and relocation quotes"),
        new(PartnerCategory.Interior, "Interior", "Interior design and furnishing offers"),
    ];

    public static string Names(IEnumerable<PartnerCategory> categories) =>
        string.Join(", ", categories.Select(c => Categories.First(x => x.Category == c).Name.ToLowerInvariant()));

    /// <summary>The distinct, known categories chosen; null or empty means no consent was given.</summary>
    public static List<PartnerCategory> Clean(IReadOnlyList<PartnerCategory>? categories, string field)
    {
        var chosen = (categories ?? []).Distinct().ToList();
        if (chosen.Any(c => !Enum.IsDefined(c))) throw BadRequestException.Field(field, "Choose mortgage, movers or interior.");
        return chosen;
    }
}

/// <summary>Seekers' consents: record one, send its leads, list them and withdraw them.</summary>
public sealed partial class PartnerLeadService(IAppDbContext db, ICurrentUser user, NotificationQueue notifications, TimeProvider clock)
{
    [GeneratedRegex(@"^\+?[0-9 ()-]{7,30}$")]
    private static partial Regex PhonePattern();

    private Guid Me => user.UserId ?? throw new ForbiddenException();

    /// <summary>
    /// Records a consent with exactly <paramref name="shared"/> and emails it to each active partner in the chosen categories, except a
    /// partner that already had this seeker in every one of those categories within <see cref="PartnerRules.LeadCooldown"/>. The caller
    /// saves (the consent goes in with the enquiry or saved search it came from). <paramref name="businessId"/> is the agency enquired
    /// with (a listing's or a project's): a demo agency's enquiries make no partner leads.
    /// </summary>
    public async Task<PartnerConsent> ConsentAsync(Guid userId, List<PartnerCategory> categories, ConsentSource source, Guid? sourceId,
        SharedDetailsDto shared, Guid? listingId, Guid? businessId, CancellationToken ct)
    {
        var consent = new PartnerConsent
        {
            UserId = userId, Categories = categories, Source = source, SourceId = sourceId, Name = shared.Name, Phone = shared.Phone, Email = shared.Email,
            ListingId = listingId, ListingTitle = shared.ListingTitle, ListingUrl = shared.ListingUrl, Area = shared.Area, Budget = shared.Budget,
        };
        db.PartnerConsents.Add(consent);
        // A demo business's listing or project (Tenant.IsDemo) never produces partner leads.
        if (businessId is { } business && await db.IsDemoAsync(business, ct)) return consent;
        var partners = (await db.Partners.AsNoTracking().Where(p => p.Active).ToListAsync(ct))
            .Select(p => (Partner: p, Categories: p.Categories.Intersect(categories).ToList())).Where(x => x.Categories.Count > 0).ToList();
        if (partners.Count == 0) return consent;
        var since = clock.GetUtcNow() - PartnerRules.LeadCooldown;
        var ids = partners.Select(p => p.Partner.Id).ToList();
        var recent = (await db.PartnerLeads.AsNoTracking().Where(l => l.UserId == userId && ids.Contains(l.PartnerId) && l.CreatedAt > since)
                .Select(l => new { l.PartnerId, l.Categories }).ToListAsync(ct))
            .GroupBy(l => l.PartnerId).ToDictionary(g => g.Key, g => g.SelectMany(l => l.Categories).ToHashSet());
        foreach (var (partner, matched) in partners)
        {
            var fresh = matched.Where(c => !recent.TryGetValue(partner.Id, out var had) || !had.Contains(c)).ToList();
            if (fresh.Count == 0) continue;
            db.PartnerLeads.Add(new PartnerLead
            {
                ConsentId = consent.Id, PartnerId = partner.Id, UserId = userId, PartnerName = partner.Name, PartnerEmail = partner.ContactEmail, Categories = fresh,
            });
            notifications.Email(partner.ContactEmail, "partner.lead", new()
            {
                ["partner"] = partner.Name, ["categories"] = PartnerRules.Names(fresh), ["name"] = shared.Name, ["phone"] = shared.Phone ?? "",
                ["email"] = shared.Email ?? "", ["listing"] = shared.ListingTitle ?? "", ["listingUrl"] = shared.ListingUrl ?? "",
                ["area"] = shared.Area ?? "", ["budget"] = shared.Budget ?? "",
            });
        }
        return consent;
    }

    public async Task<PartnerOffersDto> MineAsync(CancellationToken ct)
    {
        var me = Me;
        var consents = await db.PartnerConsents.AsNoTracking().Where(c => c.UserId == me).OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync(ct);
        var ids = consents.Select(c => c.Id).ToList();
        var leads = (await db.PartnerLeads.AsNoTracking().Where(l => ids.Contains(l.ConsentId)).OrderBy(l => l.CreatedAt).ToListAsync(ct))
            .ToLookup(l => l.ConsentId);
        return new PartnerOffersDto(PartnerRules.Categories, consents.Select(c => new PartnerConsentDto(c.Id, c.Source, c.Categories,
            new SharedDetailsDto(c.Name, c.Phone, c.Email, c.ListingTitle, c.ListingUrl, c.Area, c.Budget),
            leads[c.Id].Select(l => new SharedWithDto(l.PartnerName, l.Categories, l.CreatedAt)).ToList(), c.CreatedAt, c.WithdrawnAt)).ToList());
    }

    /// <summary>
    /// The contact details a partner may get for a seeker: the account's own name and email, and its phone only when confirmed. Never
    /// details typed on a form, which may be someone else's.
    /// </summary>
    public async Task<(string Name, string? Phone, string? Email)> AccountDetailsAsync(Guid userId, CancellationToken ct)
    {
        var account = await db.Users.Where(u => u.Id == userId).Select(u => new { u.FullName, u.Email, u.PhoneNumber, u.PhoneNumberConfirmed }).FirstAsync(ct);
        return (account.FullName, account.PhoneNumberConfirmed && !string.IsNullOrWhiteSpace(account.PhoneNumber) ? account.PhoneNumber : null, account.Email);
    }

    public const string PhoneNotConfirmed = "Partners only get the phone number confirmed on your account. Leave this blank, or confirm the number in your account first.";

    /// <summary>
    /// An opt-in from the profile page: the account's name, email and confirmed phone, plus the area and budget typed. A typed phone must be
    /// the account's confirmed one (400 otherwise): a number nobody confirmed may be someone else's.
    /// </summary>
    public async Task<PartnerOffersDto> OptInAsync(PartnerOptInRequest r, CancellationToken ct)
    {
        var me = Me;
        var categories = PartnerRules.Clean(r.Categories, "categories");
        if (categories.Count == 0) throw BadRequestException.Field("categories", "Choose at least one kind of offer.");
        var phone = Optional(r.Phone, 30, "phone");
        if (phone is not null && !PhonePattern().IsMatch(phone)) throw BadRequestException.Field("phone", "Enter a phone number we can call.");
        var account = await AccountDetailsAsync(me, ct);
        if (phone is not null && !SamePhone(phone, account.Phone)) throw BadRequestException.Field("phone", PhoneNotConfirmed);
        await ConsentAsync(me, categories, ConsentSource.Profile, null,
            new SharedDetailsDto(account.Name, account.Phone, account.Email, null, null, Optional(r.Area, 100, "area"), Optional(r.Budget, 100, "budget")), null, null, ct);
        await db.SaveChangesAsync(ct);
        return await MineAsync(ct);
    }

    /// <summary>
    /// Withdraws a consent: nothing more is sent under it, and each partner who received it is asked (once) to delete the seeker's
    /// details and not to contact them. Withdrawing twice is harmless.
    /// </summary>
    public async Task<PartnerOffersDto> WithdrawAsync(Guid id, CancellationToken ct)
    {
        var me = Me;
        var consent = await db.PartnerConsents.FirstOrDefaultAsync(c => c.Id == id && c.UserId == me, ct) ?? throw new NotFoundException("Consent");
        var now = clock.GetUtcNow();
        consent.WithdrawnAt ??= now;
        var leads = await db.PartnerLeads.Where(l => l.ConsentId == id && l.WithdrawalSentAt == null).ToListAsync(ct);
        foreach (var lead in leads)
        {
            lead.WithdrawalSentAt = now;
            notifications.Email(lead.PartnerEmail, "partner.withdrawn", new()
            {
                ["partner"] = lead.PartnerName, ["name"] = consent.Name, ["phone"] = consent.Phone ?? "", ["email"] = consent.Email ?? "",
                ["sent"] = lead.CreatedAt.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
            });
        }
        await db.SaveChangesAsync(ct);
        return await MineAsync(ct);
    }

    /// <summary>The same number once spaces, brackets and dashes are dropped.</summary>
    private static bool SamePhone(string typed, string? account) =>
        account is not null && Digits(typed) == Digits(account);

    private static string Digits(string phone) => new(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());

    private static string? Optional(string? value, int max, string field)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > max) throw BadRequestException.Field(field, $"Keep it to {max} characters.");
        return v;
    }
}

/// <summary>Partners in the admin console: add, change, switch off. Every change is audited.</summary>
public sealed class PartnerAdminService(IAppDbContext db, PlatformAudit audit)
{
    public async Task<IReadOnlyList<PartnerDto>> ListAsync(CancellationToken ct)
    {
        var partners = await db.Partners.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var stats = await db.PartnerLeads.AsNoTracking().GroupBy(l => l.PartnerId)
            .Select(g => new { g.Key, Count = g.Count(), Last = g.Max(l => l.CreatedAt) }).ToDictionaryAsync(x => x.Key, ct);
        return partners.Select(p => ToDto(p, stats.TryGetValue(p.Id, out var s) ? s.Count : 0, stats.TryGetValue(p.Id, out var t) ? t.Last : null)).ToList();
    }

    public async Task<PartnerDto> SaveAsync(Guid? id, SavePartnerRequest r, CancellationToken ct)
    {
        var name = r.Name?.Trim() ?? "";
        if (name.Length is < 2 or > 100) throw BadRequestException.Field("name", "Give the partner's name (2 to 100 characters).");
        var categories = PartnerRules.Clean(r.Categories, "categories");
        if (categories.Count == 0) throw BadRequestException.Field("categories", "Choose at least one category.");
        var email = r.ContactEmail?.Trim().ToLowerInvariant() ?? "";
        if (email.Length > 254 || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email) || !email.Contains('.'))
            throw BadRequestException.Field("contactEmail", "Enter the email address leads go to.");
        var website = r.Website?.Trim();
        if (string.IsNullOrEmpty(website)) website = null;
        else if (website.Length > 300 || !Uri.TryCreate(website, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw BadRequestException.Field("website", "Use a full https:// address.");
        var description = r.Description?.Trim();
        if (description?.Length > 500) throw BadRequestException.Field("description", "Keep the description to 500 characters.");

        Partner partner;
        object? before = null;
        if (id is null)
        {
            partner = new Partner { Name = name, ContactEmail = email };
            db.Partners.Add(partner);
        }
        else
        {
            partner = await db.Partners.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Partner");
            before = Snapshot(partner);
        }
        partner.Name = name;
        partner.Categories = categories;
        partner.ContactEmail = email;
        partner.Website = website;
        partner.Description = string.IsNullOrEmpty(description) ? null : description;
        partner.Active = r.Active;
        audit.Log(id is null ? "partner.create" : "partner.update", nameof(Partner), partner.Id.ToString(), before: before, after: Snapshot(partner));
        await db.SaveChangesAsync(ct);
        return (await ListAsync(ct)).First(p => p.Id == partner.Id);
    }

    private static object Snapshot(Partner p) => new
    {
        p.Name, categories = p.Categories.Select(c => c.ToString()).ToList(), p.ContactEmail, p.Website, p.Description, p.Active,
    };

    private static PartnerDto ToDto(Partner p, int count, DateTimeOffset? last) =>
        new(p.Id, p.Name, p.Categories, p.ContactEmail, p.Website, p.Description, p.Active, count, last, p.CreatedAt);
}
