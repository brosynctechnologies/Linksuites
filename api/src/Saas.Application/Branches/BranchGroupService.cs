using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Branches;

public static class BranchPlanFeatures
{
    /// <summary>The most branches (head office included) the top plans allow; the same as the most businesses one account owns per product.</summary>
    public const long MaxBranches = 10;
    public const string TenBranches = "Up to 10 branches with a group dashboard";
}

public sealed record CreateGroupRequest(string? Name);
public sealed record RenameGroupRequest(string? Name);
/// <summary>
/// Adds a branch: <c>TenantId</c> joins a business the caller already owns; otherwise a new business named <c>Name</c> is started (as
/// <c>POST /api/me/businesses</c> does, without switching to it) and, with <c>CopySetup</c>, gets the head office's setup.
/// </summary>
public sealed record AddBranchRequest(Guid? TenantId, string? Name, string? Slug = null, string? Country = null, bool? CopySetup = null);

public sealed record GroupBranchDto(Guid TenantId, string Name, string Slug, bool Head, bool Current, TenantStatus Status);
public sealed record GroupDto(Guid Id, string Name, string Product, Guid HeadTenantId, bool CanManage, long BranchLimit, IReadOnlyList<GroupBranchDto> Branches);

/// <summary>What a new branch is checked against, taken in the head office's request before the business is started.</summary>
public sealed record NewBranchTicket(Guid GroupId, Guid HeadTenantId, long Limit, string PlanName, string Name);

/// <summary>Copies a branch's setup (no people, no money) from another business of the same product into the current tenant.</summary>
public interface IBranchSetupCopier
{
    string Product { get; }
    /// <summary>Runs as the new branch (the current tenant), reading the source business without the tenant filter.</summary>
    Task CopyAsync(Guid fromTenantId, CancellationToken ct);
}

/// <summary>
/// Wave 4 multi-branch for SchoolLink and CareLink. A proprietor groups businesses of one product they own; each stays its own tenant.
/// <list type="bullet">
/// <item>Seeing the group and its dashboard: the group's owner, or an Owner of every active branch, signed in to one of its branches as an
/// Owner. Everyone else gets 403 (branch staff never see other branches or the group). Support's view-as never does.</item>
/// <item>Changing it (rename, add, remove, delete): the group's owner, from the head office. A business joins only if the caller is its
/// active Owner, it is of the group's product, and it is in no other group.</item>
/// <item>The head office's plan <c>branches</c> limit caps the branches (head office included): 402 past it. Branches keep their own plans.</item>
/// </list>
/// </summary>
public sealed class BranchGroupService(
    IAppDbContext db,
    ITenantContext tenant,
    ICurrentUser user,
    PlanService plans,
    IServiceScopeFactory scopes,
    IDbErrors dbErrors,
    IEnumerable<IBranchSetupCopier> copiers,
    TimeProvider clock)
{
    public const string Refused = "Only the group's proprietor, or an owner of every branch, can see the group.";
    public const string ManageRefused = "Only the group's proprietor can change the group, from the head office.";
    public const string NotYours = "You can only add a business you own.";
    public const string WrongProduct = "Branches are for SchoolLink and CareLink.";
    public const string AlreadyGrouped = "That business is already a branch of a group.";
    public const string HeadStays = "The head office can't leave the group. Delete the group instead.";
    public static readonly HashSet<string> GroupProducts = [Products.School, Products.Care];

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();
    private Guid UserId => user.UserId ?? throw new ForbiddenException();

    /// <summary>One group's lock: adding branches counts and inserts as one step, so the limit holds.</summary>
    public static long LockKey(Guid groupId) => BitConverter.ToInt64(groupId.ToByteArray(), 8) ^ 0x6B_7A_0C_0B_1E;

    private static string CleanName(string? name)
    {
        var clean = name?.Trim() ?? "";
        if (clean.Length is < 2 or > 100) throw BadRequestException.Field("name", "Enter a name of 2 to 100 characters.");
        return clean;
    }

    // ---------- Who may see and change the group ----------

    private sealed record Viewer(BranchGroup Group, List<GroupBranchDto> Branches, HashSet<Guid> Owned, bool IsOwner)
    {
        public bool CanManage(Guid current) => IsOwner && current == Group.HeadTenantId;
    }

    private async Task<BranchGroup> CurrentGroupAsync(CancellationToken ct)
    {
        var current = TenantId;
        var groupId = await db.BranchGroupMembers.AsNoTracking().Where(m => m.TenantId == current).Select(m => (Guid?)m.GroupId).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Group");
        return await db.BranchGroups.AsNoTracking().FirstAsync(g => g.Id == groupId, ct);
    }

    /// <summary>Tenants the caller is an active Owner of, among <paramref name="tenantIds"/>, read from the database (not the token).</summary>
    private async Task<HashSet<Guid>> OwnedAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken ct) =>
        (await db.Memberships.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UserId == UserId && tenantIds.Contains(m.TenantId) && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active)
            .Select(m => m.TenantId).ToListAsync(ct)).ToHashSet();

    private async Task<Viewer> ViewerAsync(CancellationToken ct)
    {
        if (user.IsSupportView) throw new ForbiddenException(Refused);
        var current = TenantId;
        var group = await CurrentGroupAsync(ct);
        var groupId = group.Id;
        var branches = await (from m in db.BranchGroupMembers.AsNoTracking()
                              join t in db.Tenants.AsNoTracking() on m.TenantId equals t.Id
                              where m.GroupId == groupId
                              orderby m.CreatedAt
                              select new { t.Id, t.Name, t.Slug, t.Status }).ToListAsync(ct);
        var owned = await OwnedAsync(branches.Select(b => b.Id).ToList(), ct);
        // An Owner here, by the database: a token minted before a role change doesn't count.
        if (!owned.Contains(current)) throw new ForbiddenException(Refused);
        var isOwner = group.OwnerUserId == UserId;
        if (!isOwner && !branches.Where(b => b.Status == TenantStatus.Active).All(b => owned.Contains(b.Id))) throw new ForbiddenException(Refused);
        var list = branches.Select(b => new GroupBranchDto(b.Id, b.Name, b.Slug, b.Id == group.HeadTenantId, b.Id == current, b.Status))
            .OrderByDescending(b => b.Head).ToList();
        return new Viewer(group, list, owned, isOwner);
    }

    private async Task<Viewer> ManagerAsync(CancellationToken ct)
    {
        var viewer = await ViewerAsync(ct);
        if (!viewer.CanManage(TenantId)) throw new ForbiddenException(ManageRefused);
        return viewer;
    }

    /// <summary>The head office's plan (the group's limit), read as the head office.</summary>
    private async Task<Plan> HeadPlanAsync(BranchGroup group, CancellationToken ct)
    {
        if (TenantId == group.HeadTenantId) return await plans.GetCurrentPlanAsync(ct);
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().SetTenant(group.HeadTenantId);
        return await scope.ServiceProvider.GetRequiredService<PlanService>().GetCurrentPlanAsync(ct);
    }

    private static void EnsureRoom(string planName, long limit, int count)
    {
        if (limit < 0 || count < limit) return;
        throw new PlanLimitException(limit == 0
            ? $"Branches are not included in the {planName} plan. Upgrade to use them."
            : $"The {planName} plan allows up to {limit} branches. Upgrade to add more.");
    }

    // ---------- The group ----------

    public async Task<GroupDto> GetAsync(CancellationToken ct)
    {
        var viewer = await ViewerAsync(ct);
        var plan = await HeadPlanAsync(viewer.Group, ct);
        return new GroupDto(viewer.Group.Id, viewer.Group.Name, viewer.Group.Product, viewer.Group.HeadTenantId, viewer.CanManage(TenantId),
            plan.Limit(LimitKeys.Branches), viewer.Branches);
    }

    /// <summary>Makes a group with the current business as its head office. Owner only (by the database); the plan must include branches.</summary>
    public async Task<GroupDto> CreateAsync(CreateGroupRequest r, CancellationToken ct)
    {
        if (user.IsSupportView) throw new ForbiddenException(ManageRefused);
        var current = TenantId;
        var name = CleanName(r.Name);
        var product = await db.Tenants.Where(t => t.Id == current).Select(t => t.Product).FirstAsync(ct);
        if (!GroupProducts.Contains(product)) throw new BadRequestException(WrongProduct);
        if (!(await OwnedAsync([current], ct)).Contains(current)) throw new ForbiddenException(ManageRefused);
        var plan = await plans.GetCurrentPlanAsync(ct);
        EnsureRoom(plan.Name, plan.Limit(LimitKeys.Branches), 0);
        if (await db.BranchGroupMembers.AnyAsync(m => m.TenantId == current, ct)) throw new ConflictException(AlreadyGrouped, "already_grouped");

        var group = new BranchGroup { Name = name, Product = product, OwnerUserId = UserId, HeadTenantId = current };
        db.BranchGroups.Add(group);
        db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = current, AddedByUserId = UserId });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException(AlreadyGrouped, "already_grouped"); }
        return await GetAsync(ct);
    }

    public async Task<GroupDto> RenameAsync(RenameGroupRequest r, CancellationToken ct)
    {
        var viewer = await ManagerAsync(ct);
        var group = await db.BranchGroups.FirstAsync(g => g.Id == viewer.Group.Id, ct);
        group.Name = CleanName(r.Name);
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>Dissolves the group. Every branch stays a business of its own, with its data, staff and plan.</summary>
    public async Task DeleteAsync(CancellationToken ct)
    {
        var viewer = await ManagerAsync(ct);
        db.BranchGroupMembers.RemoveRange(await db.BranchGroupMembers.Where(m => m.GroupId == viewer.Group.Id).ToListAsync(ct));
        db.BranchGroups.Remove(await db.BranchGroups.FirstAsync(g => g.Id == viewer.Group.Id, ct));
        await db.SaveChangesAsync(ct);
    }

    // ---------- Branches ----------

    /// <summary>Joins a business the caller already owns (of the group's product, in no group) to the group.</summary>
    public async Task<GroupDto> AddExistingAsync(Guid tenantId, CancellationToken ct)
    {
        var viewer = await ManagerAsync(ct);
        if (!(await OwnedAsync([tenantId], ct)).Contains(tenantId)) throw new ForbiddenException(NotYours);
        var target = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => new { t.Product, t.Status }).FirstAsync(ct);
        if (target.Status != TenantStatus.Active) throw new ForbiddenException(NotYours);
        if (target.Product != viewer.Group.Product)
            throw BadRequestException.Field("tenantId", $"A branch must be a {Products.Brand(viewer.Group.Product)} business too.");
        var plan = await plans.GetCurrentPlanAsync(ct); // the manager is at the head office

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(viewer.Group.Id), ct);
        if (await db.BranchGroupMembers.AnyAsync(m => m.TenantId == tenantId, ct)) throw new ConflictException(AlreadyGrouped, "already_grouped");
        EnsureRoom(plan.Name, plan.Limit(LimitKeys.Branches), await db.BranchGroupMembers.CountAsync(m => m.GroupId == viewer.Group.Id, ct));
        db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = viewer.Group.Id, TenantId = tenantId, AddedByUserId = UserId });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException(AlreadyGrouped, "already_grouped"); }
        await tx.CommitAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>
    /// The checks before a new branch business is started, as the head office: the caller manages the group, the name is given, and the
    /// plan has room now (checked again under the group's lock in <see cref="AttachNewBranchAsync"/>).
    /// </summary>
    public async Task<NewBranchTicket> PrepareNewBranchAsync(AddBranchRequest r, CancellationToken ct)
    {
        var viewer = await ManagerAsync(ct);
        var name = r.Name?.Trim() ?? "";
        if (name.Length is < 2 or > 80) throw BadRequestException.Field("name", "Enter the branch name, 2 to 80 characters.");
        if (!string.IsNullOrWhiteSpace(r.Country) && !Countries.IsSupported(r.Country)) throw BadRequestException.Field("country", "Choose a supported country.");
        var plan = await plans.GetCurrentPlanAsync(ct);
        var limit = plan.Limit(LimitKeys.Branches);
        EnsureRoom(plan.Name, limit, viewer.Branches.Count);
        return new NewBranchTicket(viewer.Group.Id, viewer.Group.HeadTenantId, limit, plan.Name, name);
    }

    /// <summary>
    /// Runs inside the new business's sign-up transaction, as the new business (call it on that scope's service): joins it to the group
    /// under the group's lock (402 past the limit, which rolls the new business back) and, when asked, copies the head office's setup.
    /// </summary>
    public async Task AttachNewBranchAsync(NewBranchTicket ticket, Tenant branch, bool copySetup, CancellationToken ct)
    {
        await db.LockAsync(LockKey(ticket.GroupId), ct);
        var group = await db.BranchGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == ticket.GroupId, ct) ?? throw new NotFoundException("Group");
        if (branch.Product != group.Product) throw new BadRequestException(WrongProduct);
        var count = await db.BranchGroupMembers.CountAsync(m => m.GroupId == group.Id, ct);
        EnsureRoom(ticket.PlanName, ticket.Limit, count);
        db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = branch.Id, AddedByUserId = UserId });
        await db.SaveChangesAsync(ct);
        if (copySetup && copiers.FirstOrDefault(c => c.Product == group.Product) is { } copier)
            await copier.CopyAsync(group.HeadTenantId, ct);
    }

    /// <summary>
    /// Takes a branch out of the group; it stays a business of its own. The group's owner does it from the head office; a branch's own
    /// active Owner (say, after it changed hands) may take that branch out, signed in to it. The head office can't leave (delete the group
    /// instead).
    /// </summary>
    public async Task RemoveBranchAsync(Guid tenantId, CancellationToken ct)
    {
        Guid groupId;
        if (await OwnBranchGroupAsync(tenantId, ct) is { } own) groupId = own;
        else
        {
            var viewer = await ManagerAsync(ct);
            if (tenantId == viewer.Group.HeadTenantId) throw new BadRequestException(HeadStays);
            groupId = viewer.Group.Id;
        }
        var member = await db.BranchGroupMembers.FirstOrDefaultAsync(m => m.GroupId == groupId && m.TenantId == tenantId, ct)
            ?? throw new NotFoundException("Branch");
        db.BranchGroupMembers.Remove(member);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The group of <paramref name="tenantId"/> when the caller is signed in to that very branch, is its active Owner (by the database),
    /// and it isn't the head office; null otherwise (the manager rules apply then).
    /// </summary>
    private async Task<Guid?> OwnBranchGroupAsync(Guid tenantId, CancellationToken ct)
    {
        if (user.IsSupportView || tenantId != TenantId) return null;
        var group = await (from m in db.BranchGroupMembers.AsNoTracking()
                           join g in db.BranchGroups.AsNoTracking() on m.GroupId equals g.Id
                           where m.TenantId == tenantId
                           select new { g.Id, g.HeadTenantId }).FirstOrDefaultAsync(ct);
        if (group is null || group.HeadTenantId == tenantId) return null;
        return (await OwnedAsync([tenantId], ct)).Contains(tenantId) ? group.Id : null;
    }

    // ---------- Dashboard ----------

    /// <summary>
    /// The combined dashboard: each active branch the caller owns is read as that branch (its own scope and tenant filter, the same
    /// services its own screens use), then the totals add them up. Branches the caller doesn't own, that the group's owner no longer owns,
    /// or that are suspended, are left out and counted in <c>hiddenBranches</c>.
    /// </summary>
    public async Task<object> DashboardAsync(CancellationToken ct)
    {
        var viewer = await ViewerAsync(ct);
        // The dashboard is the plan's feature: a head office whose plan no longer includes branches gets 402 (the group can still be
        // read, renamed, emptied or deleted).
        var plan = await HeadPlanAsync(viewer.Group, ct);
        if (plan.Limit(LimitKeys.Branches) == 0) EnsureRoom(plan.Name, 0, 0);
        // A branch whose Owner is no longer the group's owner (it changed hands) is left out, whoever looks.
        var ids = viewer.Branches.Select(b => b.TenantId).ToList();
        var ownerId = viewer.Group.OwnerUserId;
        var groupOwned = (await db.Memberships.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UserId == ownerId && ids.Contains(m.TenantId) && m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active)
            .Select(m => m.TenantId).ToListAsync(ct)).ToHashSet();
        var visible = viewer.Branches.Where(b => b.Status == TenantStatus.Active && viewer.Owned.Contains(b.TenantId) && groupOwned.Contains(b.TenantId))
            .ToList();
        var hidden = viewer.Branches.Count - visible.Count;
        return viewer.Group.Product switch
        {
            Products.School => await SchoolAsync(viewer.Group, visible, hidden, ct),
            Products.Care => await CareAsync(viewer.Group, visible, hidden, ct),
            _ => throw new BadRequestException(WrongProduct),
        };
    }

    private async Task<T> AsBranchAsync<T>(Guid tenantId, Func<IServiceProvider, Task<T>> read)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().SetTenant(tenantId);
        return await read(scope.ServiceProvider);
    }

    private async Task<SchoolGroupDashboardDto> SchoolAsync(BranchGroup group, List<GroupBranchDto> branches, int hidden, CancellationToken ct)
    {
        var rows = new List<BranchFiguresDto<SchoolBranchFiguresDto>>();
        foreach (var b in branches)
            rows.Add(new(b.TenantId, b.Name, b.Head, await AsBranchAsync(b.TenantId, sp => sp.GetRequiredService<School.SchoolBranchFigures>().GetAsync(ct))));
        var date = School.SchoolCalendar.Today(clock.GetUtcNow());
        return new SchoolGroupDashboardDto(group.Id, group.Name, group.Product, date, hidden, School.SchoolBranchFigures.Total(rows.Select(r => r.Figures).ToList()), rows);
    }

    private async Task<CareGroupDashboardDto> CareAsync(BranchGroup group, List<GroupBranchDto> branches, int hidden, CancellationToken ct)
    {
        var rows = new List<BranchFiguresDto<CareBranchFiguresDto>>();
        foreach (var b in branches)
            rows.Add(new(b.TenantId, b.Name, b.Head, await AsBranchAsync(b.TenantId, sp => sp.GetRequiredService<Care.CareBranchFigures>().GetAsync(ct))));
        var date = Care.CareCalendar.Today(clock.GetUtcNow());
        return new CareGroupDashboardDto(group.Id, group.Name, group.Product, date, hidden, Care.CareBranchFigures.Total(rows.Select(r => r.Figures).ToList()), rows);
    }
}

public sealed record BranchFiguresDto<T>(Guid TenantId, string Name, bool Head, T Figures);

/// <summary>
/// One school's figures for the group dashboard. Attendance is today's class registers (percent = present and late over marked, as the
/// school's own summary). Fees are the current term's, as the school's finance summary: billed = invoiced (not cancelled), collected =
/// received non-reversed payments on them, outstanding = their balances. <c>Term</c> is null when the school has no current term (fees 0).
/// </summary>
public sealed record SchoolBranchFiguresDto(
    int Students, int Staff, int Classes, int RegistersTaken, int Present, int Absent, int Late, int Excused, double? AttendancePercent,
    string? Term, long FeesBilled, long FeesCollected, long FeesOutstanding);
public sealed record SchoolGroupDashboardDto(
    Guid GroupId, string Name, string Product, DateOnly Date, int HiddenBranches, SchoolBranchFiguresDto Totals,
    IReadOnlyList<BranchFiguresDto<SchoolBranchFiguresDto>> Branches);

/// <summary>
/// One clinic's figures for the group dashboard (Lagos days): patients seen (distinct patients checked in) today and this month,
/// patients admitted now and admissions this month, takings today and this month (net of reversals, as the takings report) and debtors
/// (as the debtors report). Money only, nothing clinical.
/// </summary>
public sealed record CareBranchFiguresDto(
    int PatientsSeenToday, int PatientsSeenThisMonth, int Admitted, int AdmissionsThisMonth, long TakingsToday, long TakingsThisMonth,
    int Debtors, long DebtorsOwedMinor);
public sealed record CareGroupDashboardDto(
    Guid GroupId, string Name, string Product, DateOnly Date, int HiddenBranches, CareBranchFiguresDto Totals,
    IReadOnlyList<BranchFiguresDto<CareBranchFiguresDto>> Branches);
