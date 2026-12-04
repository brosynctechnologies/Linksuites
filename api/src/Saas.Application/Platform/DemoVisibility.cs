using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

/// <summary>
/// Demo businesses (<see cref="Tenant.IsDemo"/>) run on production, so their content is left out of every cross-business public list
/// (search, featured and home rows, area guides, the course marketplace, sitemap lists, banners, search alerts) for the public. A demo
/// account (<see cref="AppUser.IsDemo"/>) and a platform admin see every demo business there; a member of a demo business (its owner)
/// sees that one. A business's own pages (a listing, course, store or booking page by its slug) stay open to everyone, so the owner can
/// test them by link.
/// </summary>
public sealed class DemoVisibility(IAppDbContext db, ICurrentUser user)
{
    private (bool All, Guid[] Own)? scope;

    /// <summary>
    /// The demo businesses the caller may not see in a cross-business list, as a query to compose into it
    /// (<c>.Where(x =&gt; !hidden.Contains(x.TenantId))</c>): every demo business for the public, none for a demo account or a platform
    /// admin, all but their own for a member of a demo business.
    /// </summary>
    public async Task<IQueryable<Guid>> HiddenTenantsAsync(CancellationToken ct)
    {
        var (all, own) = scope ??= await LoadAsync(ct);
        if (all) return db.Tenants.IgnoreQueryFilters().Where(t => false).Select(t => t.Id);
        return db.Tenants.IgnoreQueryFilters().Where(t => t.IsDemo && !own.Contains(t.Id)).Select(t => t.Id);
    }

    private async Task<(bool All, Guid[] Own)> LoadAsync(CancellationToken ct)
    {
        if (user.UserId is not { } id) return (false, []);
        var all = await db.Users.AnyAsync(u => u.Id == id && u.IsDemo, ct)
            || await db.PlatformAdmins.AnyAsync(a => a.UserId == id && a.RemovedAt == null, ct);
        if (all) return (true, []);
        var own = await db.Memberships.IgnoreQueryFilters()
            .Where(m => m.UserId == id && m.Status == MembershipStatus.Active && db.Tenants.IgnoreQueryFilters().Any(t => t.Id == m.TenantId && t.IsDemo))
            .Select(m => m.TenantId).ToArrayAsync(ct);
        return (false, own);
    }

    /// <summary>
    /// For background jobs that mail cross-business content (search alerts and digests) to <paramref name="userIds"/>: who may see which
    /// demo business, by the same rule as <see cref="HiddenTenantsAsync"/>.
    /// </summary>
    public static async Task<DemoViewers> ViewersAsync(IAppDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var demo = (await db.Tenants.IgnoreQueryFilters().Where(t => t.IsDemo).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        if (demo.Count == 0 || userIds.Count == 0) return new DemoViewers(demo, [], []);
        var ids = userIds.Distinct().ToArray();
        var all = (await db.Users.Where(u => ids.Contains(u.Id) && u.IsDemo).Select(u => u.Id).ToListAsync(ct))
            .Concat(await db.PlatformAdmins.Where(a => ids.Contains(a.UserId) && a.RemovedAt == null).Select(a => a.UserId).ToListAsync(ct)).ToHashSet();
        var demoIds = demo.ToArray();
        var members = (await db.Memberships.IgnoreQueryFilters()
                .Where(m => ids.Contains(m.UserId) && m.Status == MembershipStatus.Active && demoIds.Contains(m.TenantId))
                .Select(m => new { m.UserId, m.TenantId }).ToListAsync(ct))
            .Select(m => (m.UserId, m.TenantId)).ToHashSet();
        return new DemoViewers(demo, all, members);
    }
}

/// <summary>Who may see which demo business's content (see <see cref="DemoVisibility.ViewersAsync"/>).</summary>
public sealed class DemoViewers(HashSet<Guid> demoTenants, HashSet<Guid> seeAll, HashSet<(Guid UserId, Guid TenantId)> members)
{
    public bool IsDemo(Guid tenantId) => demoTenants.Contains(tenantId);

    public bool Sees(Guid userId, Guid tenantId) =>
        !demoTenants.Contains(tenantId) || seeAll.Contains(userId) || members.Contains((userId, tenantId));
}
