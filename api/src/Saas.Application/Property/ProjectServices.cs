using System.Linq.Expressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.Property;

namespace Saas.Application.Property;

// Developer project pages (wave 4, 4d.2): one page per estate, with phases, house types, payment plans, a progress gallery and a
// brochure. Projects are moderated like listings and limited by the plan's "projects" key.

public static class PropertyPlanFeatures
{
    public const string OneProject = "1 developer project page";
    public const string TenProjects = "Up to 10 developer project pages";
}

public static class ProjectRules
{
    /// <summary>Projects that count toward the plan: live, waiting for a moderator, or hidden.</summary>
    public static readonly Expression<Func<DevelopmentProject, bool>> Counted =
        p => p.Status == ProjectStatus.Active || p.Status == ProjectStatus.Pending || p.Status == ProjectStatus.Hidden;

    /// <summary>The lowest house-type price, the "from" price on cards and pages.</summary>
    public static long? FromPrice(IEnumerable<ProjectHouseType> types) =>
        types.Where(t => t.PriceMinor > 0).Select(t => (long?)t.PriceMinor).Min();
}

// Requests and DTOs

public sealed record PhaseDto(string Name, PhaseStatus Status, string? Completion, string? Description);
public sealed record HouseTypeDto(string Name, int Bedrooms, int? SizeSqm, long PriceMinor, int? UnitsAvailable);
public sealed record PaymentPlanDto(string Name, int DepositPercent, int Months, string? Note);

public sealed record SaveProjectRequest(string Name, string? Description, Guid LocationId, string? Address, double? Lat, double? Lng, ProjectStage Stage,
    IReadOnlyList<PhaseDto>? Phases, IReadOnlyList<HouseTypeDto>? HouseTypes, IReadOnlyList<PaymentPlanDto>? PaymentPlans, Guid? AgentProfileId = null);

public sealed record ProjectMediaDto(Guid Id, string FileName, string? Caption, string? ThumbUrl, string? CardUrl, string? FullUrl, MediaStatus Status,
    int Position, string? Error);

public sealed record StudioProjectDto(Guid Id, string Name, string Slug, string Description, Guid LocationId, string Address, double? Lat, double? Lng,
    ProjectStage Stage, string Currency, IReadOnlyList<PhaseDto> Phases, IReadOnlyList<HouseTypeDto> HouseTypes, IReadOnlyList<PaymentPlanDto> PaymentPlans,
    string? BrochureUrl, string? BrochureFileName, ProjectStatus Status, string? ModerationNote, DateTimeOffset? PublishedAt, Guid AgentProfileId,
    string PublicUrl, IReadOnlyList<ProjectMediaDto> Media, int ListingCount, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt);

public sealed record StudioProjectSummaryDto(Guid Id, string Name, string Slug, ProjectStatus Status, ProjectStage Stage, string AreaName, string? CoverUrl,
    int HouseTypeCount, long? FromPriceMinor, string Currency, int ListingCount, DateTimeOffset UpdatedAt);

public sealed record ProjectPhotoDto(string? ThumbUrl, string? CardUrl, string? FullUrl, int Width, int Height, string? Caption);

public sealed record ProjectCardDto(Guid Id, string Name, string Slug, string AgencySlug, string AgencyName, bool Verified, ProjectStage Stage,
    string AreaName, string? CityName, string? CoverUrl, long? FromPriceMinor, string Currency, int HouseTypeCount, int? MinBedrooms, int? MaxBedrooms,
    DateTimeOffset? PublishedAt, DateTimeOffset UpdatedAt);

public sealed record ProjectDetailDto(Guid Id, string Name, string Slug, string Description, ProjectStage Stage, IReadOnlyList<LocationDto> Breadcrumb,
    string Address, double? Lat, double? Lng, string Currency, long? FromPriceMinor, IReadOnlyList<PhaseDto> Phases, IReadOnlyList<HouseTypeDto> HouseTypes,
    IReadOnlyList<PaymentPlanDto> PaymentPlans, IReadOnlyList<ProjectPhotoDto> Photos, string? BrochureUrl, AgentCardDto Agent, AgencyCardDto Agency,
    IReadOnlyList<ListingCardDto> Listings, DateTimeOffset? PublishedAt, DateTimeOffset UpdatedAt);

public sealed record ProjectModerationItemDto(Guid ProjectId, string Name, ProjectStatus Status, string? Note, string AgencyName, string AgencySlug,
    bool AgencyVerified, string AreaName, string Description, ProjectStage Stage, int HouseTypeCount, long? FromPriceMinor, string Currency,
    string? BrochureUrl, IReadOnlyList<string> Photos, DateTimeOffset SubmittedAt, string PublicUrl);

public sealed record ProjectDecisionRequest(bool Approve, string? Note);

public sealed class SaveProjectRequestValidator : AbstractValidator<SaveProjectRequest>
{
    public SaveProjectRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Description).MaximumLength(8000);
        RuleFor(x => x.Address).MaximumLength(200);
        RuleFor(x => x.Lat).InclusiveBetween(4, 14).When(x => x.Lat is not null).WithMessage("Drop the pin on the estate's location in Nigeria.");
        RuleFor(x => x.Lng).InclusiveBetween(2, 15).When(x => x.Lng is not null).WithMessage("Drop the pin on the estate's location in Nigeria.");
        RuleFor(x => x.Lng).NotNull().When(x => x.Lat is not null).WithMessage("Drop the pin on the map.");
        RuleFor(x => x.Lat).NotNull().When(x => x.Lng is not null).WithMessage("Drop the pin on the map.");
        RuleFor(x => x.Phases).Must(p => p is null || p.Count <= 12).WithMessage("Add up to 12 phases.");
        RuleForEach(x => x.Phases).ChildRules(p =>
        {
            p.RuleFor(x => x.Name).NotEmpty().MaximumLength(60);
            p.RuleFor(x => x.Completion).MaximumLength(40);
            p.RuleFor(x => x.Description).MaximumLength(500);
        });
        RuleFor(x => x.HouseTypes).Must(t => t is null || t.Count <= 20).WithMessage("Add up to 20 house types.");
        RuleForEach(x => x.HouseTypes).ChildRules(t =>
        {
            t.RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
            t.RuleFor(x => x.Bedrooms).InclusiveBetween(0, 20);
            t.RuleFor(x => x.SizeSqm).InclusiveBetween(1, 100_000).When(x => x.SizeSqm is not null);
            t.RuleFor(x => x.PriceMinor).GreaterThan(0).WithMessage("Enter the price.");
            t.RuleFor(x => x.UnitsAvailable).InclusiveBetween(0, 100_000).When(x => x.UnitsAvailable is not null);
        });
        RuleFor(x => x.PaymentPlans).Must(p => p is null || p.Count <= 10).WithMessage("Add up to 10 payment plans.");
        RuleForEach(x => x.PaymentPlans).ChildRules(p =>
        {
            p.RuleFor(x => x.Name).NotEmpty().MaximumLength(60);
            p.RuleFor(x => x.DepositPercent).InclusiveBetween(0, 100).WithMessage("The deposit is 0 to 100 percent.");
            p.RuleFor(x => x.Months).InclusiveBetween(0, 120).WithMessage("Spread payments over up to 120 months.");
            p.RuleFor(x => x.Note).MaximumLength(200);
        });
    }
}

/// <summary>A developer's own project pages: create, edit, submit for review, the progress gallery and the brochure.</summary>
public sealed class ProjectService(IAppDbContext db, ITenantContext tenant, PropertyCore core, PlanService plans, IFileStorage storage, LocationTree locations)
{
    public const long MaxPhotoBytes = ListingMediaService.MaxBytes;
    public const int MaxPhotos = 40;
    public const long MaxBrochureBytes = 20 * 1024 * 1024;

    public async Task<IReadOnlyList<StudioProjectSummaryDto>> ListAsync(CancellationToken ct)
    {
        var projects = await db.DevelopmentProjects.AsNoTracking().OrderByDescending(p => p.UpdatedAt ?? p.CreatedAt).Take(200).ToListAsync(ct);
        var ids = projects.Select(p => p.Id).ToList();
        var tree = await locations.GetAsync(ct);
        var covers = (await db.ProjectMedia.Where(m => ids.Contains(m.ProjectId) && m.Status == MediaStatus.Ready)
                .Select(m => new { m.ProjectId, m.Position, m.ThumbUrl }).ToListAsync(ct))
            .GroupBy(m => m.ProjectId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Position).First().ThumbUrl);
        var listings = await db.Listings.Where(l => l.ProjectId != null && ids.Contains(l.ProjectId.Value))
            .GroupBy(l => l.ProjectId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return projects.Select(p => new StudioProjectSummaryDto(p.Id, p.Name, p.Slug, p.Status, p.Stage, tree.Find(p.LocationId)?.Name ?? "",
            covers.GetValueOrDefault(p.Id), p.HouseTypes.Count, ProjectRules.FromPrice(p.HouseTypes), p.Currency, listings.GetValueOrDefault(p.Id),
            p.UpdatedAt ?? p.CreatedAt)).ToList();
    }

    public async Task<StudioProjectDto> GetAsync(Guid id, CancellationToken ct) => await ToDtoAsync(await LoadAsync(id, ct), ct);

    /// <summary>A 402 on plans without project pages; drafts are otherwise free, and the plan's count is checked when a project goes out.</summary>
    public async Task<StudioProjectDto> CreateAsync(SaveProjectRequest r, CancellationToken ct)
    {
        await plans.EnsureCanAddAsync(LimitKeys.Projects, 0, "Project pages", ct);
        await CheckReferencesAsync(r, ct);
        var agency = await core.AgencyAsync(ct);
        var agent = r.AgentProfileId is { } agentId
            ? await db.AgentProfiles.FirstOrDefaultAsync(a => a.Id == agentId, ct) ?? throw BadRequestException.Field("agentProfileId", "Choose an agent from your team.")
            : await core.MyAgentAsync(ct);
        var project = new DevelopmentProject { Name = r.Name.Trim(), Slug = await UniqueSlugAsync(r.Name, null, ct), AgentProfileId = agent.Id, Currency = agency.Currency };
        Apply(project, r);
        db.DevelopmentProjects.Add(project);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(project, ct);
    }

    public async Task<StudioProjectDto> UpdateAsync(Guid id, SaveProjectRequest r, CancellationToken ct)
    {
        var project = await LoadAsync(id, ct);
        await CheckReferencesAsync(r, ct);
        if (r.AgentProfileId is { } agentId && agentId != project.AgentProfileId)
        {
            if (!await db.AgentProfiles.AnyAsync(a => a.Id == agentId, ct)) throw BadRequestException.Field("agentProfileId", "Choose an agent from your team.");
            project.AgentProfileId = agentId;
        }
        project.Name = r.Name.Trim();
        Apply(project, r);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(project, ct);
    }

    /// <summary>Deletes the project, its photos and brochure. Its listings stay, unlinked; its leads stay in the inbox history only by id.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var project = await LoadAsync(id, ct);
        var media = await db.ProjectMedia.Where(m => m.ProjectId == id).ToListAsync(ct);
        await db.Listings.Where(l => l.ProjectId == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.ProjectId, (Guid?)null), ct);
        db.DevelopmentProjects.Remove(project);
        await db.SaveChangesAsync(ct);
        foreach (var key in media.SelectMany(ProjectMediaKeys)) await storage.DeleteAsync(key, ct);
        if (project.BrochureKey is { } brochure) await storage.DeleteAsync(brochure, ct);
    }

    /// <summary>
    /// Puts a project out. Like a listing: it goes live at once when the agency is verified, otherwise it waits for a moderator.
    /// Live, waiting and hidden projects count toward the plan (402 over it). Every photo must be processed first.
    /// </summary>
    public async Task<StudioProjectDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        var project = await LoadAsync(id, ct);
        if (project.Status is not (ProjectStatus.Draft or ProjectStatus.Rejected))
            throw new ConflictException(project.Status == ProjectStatus.Hidden ? "A moderator is reviewing this project." : "This project was already submitted.");
        var counted = await db.DevelopmentProjects.Where(ProjectRules.Counted).CountAsync(p => p.Id != id, ct);
        await plans.EnsureCanAddAsync(LimitKeys.Projects, counted, "Project pages", ct);
        var media = await db.ProjectMedia.Where(m => m.ProjectId == id).ToListAsync(ct);
        if (media.FirstOrDefault(m => m.Status != MediaStatus.Ready) is { } notReady)
            throw BadRequestException.Field("media", notReady.Status == MediaStatus.Failed
                ? $"Photo \"{notReady.FileName}\" couldn't be processed. Remove it or upload it again."
                : $"Photo \"{notReady.FileName}\" is still processing. Try again in a moment.");

        var agency = await core.AgencyAsync(ct);
        if (agency.VerifiedAt is not null) Activate(project, core.Now);
        else
        {
            project.Status = ProjectStatus.Pending;
            project.SubmittedAt = core.Now;
            project.ModerationNote = null;
        }
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(project, ct);
    }

    /// <summary>Takes a live or waiting project back to draft (off the public site).</summary>
    public async Task<StudioProjectDto> UnpublishAsync(Guid id, CancellationToken ct)
    {
        var project = await LoadAsync(id, ct);
        if (project.Status is ProjectStatus.Hidden) throw new ConflictException("A moderator is reviewing this project.");
        project.Status = ProjectStatus.Draft;
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(project, ct);
    }

    /// <summary>The one way a project goes live: auto-publish for a verified agency, a moderator's approval, or verification. Saved by the caller.</summary>
    public static void Activate(DevelopmentProject project, DateTimeOffset now)
    {
        project.Status = ProjectStatus.Active;
        project.ModerationNote = null;
        project.PublishedAt ??= now;
    }

    // Gallery

    public async Task<ProjectMediaDto> UploadPhotoAsync(Guid projectId, Upload file, string? caption, CancellationToken ct)
    {
        var project = await LoadAsync(projectId, ct);
        if (file.Length == 0) throw BadRequestException.Field("file", "That file is empty.");
        if (file.Length > MaxPhotoBytes) throw BadRequestException.Field("file", "Photos can be up to 15 MB.");
        if (caption is { Length: > 140 }) throw BadRequestException.Field("caption", "Keep the caption to 140 characters.");
        var head = new byte[12];
        var read = await file.Content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        var ext = ListingMediaService.Sniff(head.AsSpan(0, read)) ?? throw BadRequestException.Field("file",
            "Upload a JPEG, PNG or WebP photo. On iPhone, set Camera > Formats to Most Compatible, or share the photo as JPEG.");
        var count = await db.ProjectMedia.CountAsync(m => m.ProjectId == projectId, ct);
        if (count >= MaxPhotos) throw BadRequestException.Field("file", $"A project can have up to {MaxPhotos} photos.");

        var media = new ProjectMedia { ProjectId = project.Id, FileName = Path.GetFileName(file.FileName), Position = count, OriginalKey = "", Caption = Clean(caption) };
        media.OriginalKey = $"property/{tenant.TenantId}/projects/{project.Id}/{media.Id:N}-original.{ext}";
        await using var content = new MemoryStream();
        await content.WriteAsync(head.AsMemory(0, read), ct);
        await file.Content.CopyToAsync(content, ct);
        content.Position = 0;
        await storage.SaveAsync(media.OriginalKey, content, ListingMediaService.ContentTypeFor(ext), ct);
        db.ProjectMedia.Add(media);
        await db.SaveChangesAsync(ct);
        return ToDto(media);
    }

    public async Task ReorderPhotosAsync(Guid projectId, ReorderRequest r, CancellationToken ct)
    {
        await LoadAsync(projectId, ct);
        var media = await db.ProjectMedia.Where(m => m.ProjectId == projectId).ToListAsync(ct);
        if (r.Ids.Count != media.Count || r.Ids.Distinct().Count() != media.Count || media.Any(m => !r.Ids.Contains(m.Id)))
            throw BadRequestException.Field("ids", "Send every photo of this project once.");
        for (var i = 0; i < r.Ids.Count; i++) media.First(m => m.Id == r.Ids[i]).Position = i;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeletePhotoAsync(Guid projectId, Guid mediaId, CancellationToken ct)
    {
        var media = await db.ProjectMedia.FirstOrDefaultAsync(m => m.Id == mediaId && m.ProjectId == projectId, ct) ?? throw new NotFoundException("Photo");
        db.ProjectMedia.Remove(media);
        await db.SaveChangesAsync(ct);
        foreach (var key in ProjectMediaKeys(media)) await storage.DeleteAsync(key, ct);
    }

    /// <summary>
    /// The brochure: a PDF (checked by its header, not its name) of up to 20 MB. It is a public file (a sales brochure is made to be
    /// handed out), linked from the project page once the project is live. A new upload replaces the old file.
    /// </summary>
    public async Task<StudioProjectDto> UploadBrochureAsync(Guid projectId, Upload file, CancellationToken ct)
    {
        var project = await LoadAsync(projectId, ct);
        if (file.Length == 0 || file.Length > MaxBrochureBytes) throw BadRequestException.Field("file", "Upload a PDF of up to 20 MB.");
        await using var buffer = new MemoryStream();
        await file.Content.CopyToAsync(buffer, ct);
        if (buffer.Length is 0 or > MaxBrochureBytes || !buffer.GetBuffer().AsSpan(0, (int)Math.Min(5, buffer.Length)).SequenceEqual("%PDF-"u8))
            throw BadRequestException.Field("file", "Upload the brochure as a PDF.");
        buffer.Position = 0;
        var old = project.BrochureKey;
        var key = $"property/{tenant.TenantId}/projects/{project.Id}/brochure-{Guid.NewGuid():N}.pdf";
        project.BrochureUrl = await storage.SaveAsync(key, buffer, "application/pdf", ct);
        project.BrochureKey = key;
        var name = Path.GetFileName(file.FileName);
        project.BrochureFileName = string.IsNullOrWhiteSpace(name) ? "brochure.pdf" : name.Length > 120 ? name[^120..] : name;
        await db.SaveChangesAsync(ct);
        if (old is not null) await storage.DeleteAsync(old, ct);
        return await ToDtoAsync(project, ct);
    }

    public async Task<StudioProjectDto> DeleteBrochureAsync(Guid projectId, CancellationToken ct)
    {
        var project = await LoadAsync(projectId, ct);
        var old = project.BrochureKey;
        (project.BrochureKey, project.BrochureUrl, project.BrochureFileName) = (null, null, null);
        await db.SaveChangesAsync(ct);
        if (old is not null) await storage.DeleteAsync(old, ct);
        return await ToDtoAsync(project, ct);
    }

    /// <summary>Storage keys a gallery photo may occupy: the original (until processed) and the three sizes.</summary>
    public static IEnumerable<string> ProjectMediaKeys(ProjectMedia m)
    {
        yield return m.OriginalKey;
        foreach (var width in PhotoSizes.Widths) yield return SizeKey(m, width);
    }

    public static string SizeKey(ProjectMedia m, int width) => $"property/{m.TenantId}/projects/{m.ProjectId}/{m.Id:N}-{width}.webp";

    // Helpers

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private async Task<DevelopmentProject> LoadAsync(Guid id, CancellationToken ct) =>
        await db.DevelopmentProjects.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Project");

    private async Task CheckReferencesAsync(SaveProjectRequest r, CancellationToken ct)
    {
        if (!await db.Locations.AnyAsync(l => l.Id == r.LocationId && l.Kind == LocationKind.Area, ct))
            throw BadRequestException.Field("locationId", "Choose the area the estate is in.");
    }

    private static void Apply(DevelopmentProject p, SaveProjectRequest r)
    {
        p.Description = r.Description?.Trim() ?? "";
        p.LocationId = r.LocationId;
        p.Address = r.Address?.Trim() ?? "";
        p.Point = r.Lat is { } lat && r.Lng is { } lng ? ListingStudioService.PointAt(lat, lng) : null;
        p.Stage = r.Stage;
        p.Phases = (r.Phases ?? []).Select(x => new ProjectPhase { Name = x.Name.Trim(), Status = x.Status, Completion = Clean(x.Completion), Description = Clean(x.Description) }).ToList();
        p.HouseTypes = (r.HouseTypes ?? []).Select(x => new ProjectHouseType
        {
            Name = x.Name.Trim(), Bedrooms = x.Bedrooms, SizeSqm = x.SizeSqm, PriceMinor = x.PriceMinor, UnitsAvailable = x.UnitsAvailable,
        }).ToList();
        p.PaymentPlans = (r.PaymentPlans ?? []).Select(x => new ProjectPaymentPlan { Name = x.Name.Trim(), DepositPercent = x.DepositPercent, Months = x.Months, Note = Clean(x.Note) }).ToList();
    }

    private async Task<string> UniqueSlugAsync(string name, Guid? except, CancellationToken ct)
    {
        var baseSlug = Slugs.From(name);
        if (baseSlug.Length < 3) baseSlug = "project";
        if (baseSlug.Length > 70) baseSlug = baseSlug[..70].TrimEnd('-');
        var slug = baseSlug;
        for (var i = 2; await db.DevelopmentProjects.AnyAsync(p => p.Slug == slug && p.Id != except, ct); i++) slug = $"{baseSlug}-{i}";
        return slug;
    }

    public static ProjectMediaDto ToDto(ProjectMedia m) => new(m.Id, m.FileName, m.Caption, m.ThumbUrl, m.CardUrl, m.FullUrl, m.Status, m.Position, m.Error);

    public static IReadOnlyList<PhaseDto> Phases(DevelopmentProject p) => p.Phases.Select(x => new PhaseDto(x.Name, x.Status, x.Completion, x.Description)).ToList();
    public static IReadOnlyList<HouseTypeDto> HouseTypes(DevelopmentProject p) =>
        p.HouseTypes.Select(x => new HouseTypeDto(x.Name, x.Bedrooms, x.SizeSqm, x.PriceMinor, x.UnitsAvailable)).ToList();
    public static IReadOnlyList<PaymentPlanDto> PaymentPlans(DevelopmentProject p) =>
        p.PaymentPlans.Select(x => new PaymentPlanDto(x.Name, x.DepositPercent, x.Months, x.Note)).ToList();

    private async Task<StudioProjectDto> ToDtoAsync(DevelopmentProject p, CancellationToken ct)
    {
        var agency = await core.AgencyAsync(ct);
        var media = await db.ProjectMedia.AsNoTracking().Where(m => m.ProjectId == p.Id).OrderBy(m => m.Position).ToListAsync(ct);
        var listings = await db.Listings.CountAsync(l => l.ProjectId == p.Id, ct);
        return new StudioProjectDto(p.Id, p.Name, p.Slug, p.Description, p.LocationId, p.Address, p.Point?.Y, p.Point?.X, p.Stage, p.Currency,
            Phases(p), HouseTypes(p), PaymentPlans(p), p.BrochureUrl, p.BrochureFileName, p.Status, p.ModerationNote, p.PublishedAt, p.AgentProfileId,
            core.ProjectUrl(agency.Slug, p.Slug), media.Select(ToDto).ToList(), listings, p.CreatedAt, p.UpdatedAt);
    }
}

/// <summary>Public, cross-tenant reads of live projects (active agency, project approved), and the moderators' queue.</summary>
public sealed class PublicProjectService(IAppDbContext db, LocationTree locations, PropertySearchService search, PropertyCore core, PlanService plans,
    NotificationQueue notifications, Platform.DemoVisibility demo)
{
    private sealed class Row
    {
        public required DevelopmentProject P { get; init; }
        public required AgencyProfile A { get; init; }
    }

    private IQueryable<Row> Live() =>
        from p in db.DevelopmentProjects.IgnoreQueryFilters().AsNoTracking()
        join a in db.AgencyProfiles.IgnoreQueryFilters().AsNoTracking() on p.TenantId equals a.TenantId
        where p.Status == ProjectStatus.Active && db.Tenants.Any(t => t.Id == p.TenantId && t.Status == TenantStatus.Active)
        select new Row { P = p, A = a };

    /// <summary>
    /// Live projects, newest first, optionally in a place (a state, city or area and everything under it). Without the demo agencies the
    /// caller may not see (<see cref="Platform.DemoVisibility"/>); a demo project's own page still opens.
    /// </summary>
    public async Task<Paged<ProjectCardDto>> ListAsync(string? location, int page, int pageSize, CancellationToken ct)
    {
        var tree = await locations.GetAsync(ct);
        var hidden = await demo.HiddenTenantsAsync(ct);
        var rows = Live().Where(x => !hidden.Contains(x.P.TenantId));
        if (!string.IsNullOrWhiteSpace(location))
        {
            var node = tree.Find(location) ?? throw new NotFoundException("Location");
            var subtree = tree.Subtree(node.Id);
            rows = rows.Where(x => subtree.Contains(x.P.LocationId));
        }
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 48);
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(x => x.A.VerifiedAt != null).ThenByDescending(x => x.P.PublishedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var ids = items.Select(x => x.P.Id).ToList();
        var covers = (await db.ProjectMedia.IgnoreQueryFilters().AsNoTracking().Where(m => ids.Contains(m.ProjectId) && m.Status == MediaStatus.Ready)
                .Select(m => new { m.ProjectId, m.Position, m.CardUrl }).ToListAsync(ct))
            .GroupBy(m => m.ProjectId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Position).First().CardUrl);
        return new Paged<ProjectCardDto>(items.Select(x =>
        {
            var area = tree.Find(x.P.LocationId);
            var city = area?.ParentId is { } c ? tree.Find(c) : null;
            var beds = x.P.HouseTypes.Select(t => t.Bedrooms).ToList();
            return new ProjectCardDto(x.P.Id, x.P.Name, x.P.Slug, x.A.Slug, x.A.Name, x.A.VerifiedAt is not null, x.P.Stage, area?.Name ?? "", city?.Name,
                covers.GetValueOrDefault(x.P.Id), ProjectRules.FromPrice(x.P.HouseTypes), x.P.Currency, x.P.HouseTypes.Count,
                beds.Count > 0 ? beds.Min() : null, beds.Count > 0 ? beds.Max() : null, x.P.PublishedAt, x.P.UpdatedAt ?? x.P.CreatedAt);
        }).ToList(), page, pageSize, total);
    }

    public async Task<ProjectDetailDto> GetAsync(string agencySlug, string projectSlug, CancellationToken ct)
    {
        var row = await Live().FirstOrDefaultAsync(x => x.A.Slug == agencySlug && x.P.Slug == projectSlug, ct) ?? throw new NotFoundException("Project");
        var p = row.P;
        var tree = await locations.GetAsync(ct);
        var photos = await db.ProjectMedia.IgnoreQueryFilters().AsNoTracking().Where(m => m.ProjectId == p.Id && m.Status == MediaStatus.Ready)
            .OrderBy(m => m.Position).Select(m => new ProjectPhotoDto(m.ThumbUrl, m.CardUrl, m.FullUrl, m.Width, m.Height, m.Caption)).ToListAsync(ct);
        var agent = await db.AgentProfiles.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == p.AgentProfileId, ct);
        return new ProjectDetailDto(p.Id, p.Name, p.Slug, p.Description, p.Stage, tree.Breadcrumb(p.LocationId).Select(n => PropertySearchService.ToDto(n, tree)).ToList(),
            p.Address, p.Point?.Y, p.Point?.X, p.Currency, ProjectRules.FromPrice(p.HouseTypes), ProjectService.Phases(p), ProjectService.HouseTypes(p),
            ProjectService.PaymentPlans(p), photos, p.BrochureUrl, PropertySearchService.ToCard(agent), PropertySearchService.ToCard(row.A),
            await search.ProjectListingsAsync(p.Id, ct), p.PublishedAt, p.UpdatedAt ?? p.CreatedAt);
    }

    // Moderation

    public async Task<IReadOnlyList<ProjectModerationItemDto>> ModerationAsync(CancellationToken ct)
    {
        var rows = await (
            from p in db.DevelopmentProjects.IgnoreQueryFilters().AsNoTracking()
            join a in db.AgencyProfiles.IgnoreQueryFilters().AsNoTracking() on p.TenantId equals a.TenantId
            where p.Status == ProjectStatus.Pending || p.Status == ProjectStatus.Hidden
            orderby p.SubmittedAt ?? p.UpdatedAt ?? p.CreatedAt
            select new { P = p, A = a }).Take(200).ToListAsync(ct);
        var ids = rows.Select(r => r.P.Id).ToList();
        var media = await db.ProjectMedia.IgnoreQueryFilters().AsNoTracking().Where(m => ids.Contains(m.ProjectId) && m.Status == MediaStatus.Ready)
            .OrderBy(m => m.Position).Select(m => new { m.ProjectId, Url = m.FullUrl ?? m.CardUrl }).ToListAsync(ct);
        var tree = await locations.GetAsync(ct);
        return rows.Select(r => new ProjectModerationItemDto(r.P.Id, r.P.Name, r.P.Status, r.P.ModerationNote, r.A.Name, r.A.Slug, r.A.VerifiedAt is not null,
            tree.Find(r.P.LocationId)?.Name ?? "", r.P.Description, r.P.Stage, r.P.HouseTypes.Count, ProjectRules.FromPrice(r.P.HouseTypes), r.P.Currency,
            r.P.BrochureUrl, media.Where(m => m.ProjectId == r.P.Id).Select(m => m.Url).OfType<string>().ToList(),
            r.P.SubmittedAt ?? r.P.UpdatedAt ?? r.P.CreatedAt, core.ProjectUrl(r.A.Slug, r.P.Slug))).ToList();
    }

    /// <summary>Approving makes the project live (if the plan still allows it); rejecting needs a note, which the developer sees.</summary>
    public async Task DecideAsync(Guid id, ProjectDecisionRequest r, CancellationToken ct)
    {
        if (!r.Approve && string.IsNullOrWhiteSpace(r.Note)) throw BadRequestException.Field("note", "Tell the developer what to change.");
        var tenantId = await db.DevelopmentProjects.IgnoreQueryFilters().Where(p => p.Id == id).Select(p => (Guid?)p.TenantId).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Project");
        core.UseTenantOf(tenantId);
        var project = await db.DevelopmentProjects.FirstAsync(p => p.Id == id, ct);
        if (project.Status is not (ProjectStatus.Pending or ProjectStatus.Hidden)) throw new ConflictException("This project isn't waiting for a decision.");
        if (r.Approve)
        {
            var others = await db.DevelopmentProjects.Where(ProjectRules.Counted).CountAsync(p => p.Id != id, ct);
            try { await plans.EnsureCanAddAsync(LimitKeys.Projects, others, "Project pages", ct); }
            catch (PlanLimitException)
            {
                throw new ConflictException("This developer is at its plan's project limit, so approving would put it over. Reject with a note instead.");
            }
            ProjectService.Activate(project, core.Now);
        }
        else
        {
            project.Status = ProjectStatus.Rejected;
            project.ModerationNote = r.Note!.Trim();
        }
        if (await core.OwnerEmailAsync(tenantId, ct) is { } owner)
            notifications.Email(owner, r.Approve ? "project.approved" : "project.rejected", new()
            {
                ["project"] = project.Name, ["note"] = project.ModerationNote ?? "", ["link"] = $"{core.Web}/studio/projects/{project.Id}",
            }, tenantId);
        await db.SaveChangesAsync(ct);
    }
}
