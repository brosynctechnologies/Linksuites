using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;

namespace Saas.Application.Platform;

/// <summary>The catalogue features gating the current API route (none outside a request). The API reads them from the endpoint.</summary>
public interface IRouteFeatures
{
    IReadOnlyList<string> Keys { get; }
}

public sealed class NoRouteFeatures : IRouteFeatures
{
    public IReadOnlyList<string> Keys => [];
}

/// <summary>
/// Feature switches for the portals whose tokens carry no business: the parent app, the patient portal and the class device. Their
/// access services (<c>ParentAccess</c>, <c>PatientPortalAccess</c>, <c>ClassDeviceService</c>) find the school or clinic a request is for,
/// then call <see cref="EnsureAsync"/>: the route's own features and the portal's feature are decided for that business and the signed-in
/// account (a user override applies), so a feature that is off answers 403 <c>feature_off</c> there as it does in the business's own app.
/// Checked once per business per request.
/// </summary>
public sealed class PortalFeatureGate(FeatureGate gate, IRouteFeatures route)
{
    private readonly HashSet<(Guid, string)> checkedFor = [];

    public async Task EnsureAsync(Guid tenantId, string portalFeature, Guid? userId, CancellationToken ct)
    {
        if (!checkedFor.Add((tenantId, portalFeature))) return;
        if (await gate.ProductAsync(tenantId, ct) is not { } product) return;
        await gate.EnsureRouteAsync(route.Keys.Append(portalFeature).Distinct(), tenantId, product, userId, ct);
    }

    /// <summary>True when an admin turned <paramref name="key"/> off for the business (or the user), for portal screens that hide it.</summary>
    public async Task<bool> IsOffAsync(Guid tenantId, string key, Guid? userId, CancellationToken ct)
    {
        if (FeatureCatalogue.Find(key) is not { } f || await gate.ProductAsync(tenantId, ct) is not { } product) return false;
        return (await gate.DecideAsync(f, tenantId, product, userId, ct)).State == FeatureState.Off;
    }
}

/// <summary>Which businesses a customer account (parent, portal patient, student) may ask <c>GET /api/me/features?business=</c> about.</summary>
public static class PortalLinks
{
    public static async Task<bool> IsLinkedAsync(IAppDbContext db, Guid userId, Guid tenantId, CancellationToken ct) =>
        await db.Guardians.IgnoreQueryFilters().Where(g => g.UserId == userId && g.TenantId == tenantId)
            .AnyAsync(g => db.StudentGuardians.IgnoreQueryFilters().Any(l => l.GuardianId == g.Id && l.TenantId == tenantId), ct)
        || await db.PatientLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == userId && l.TenantId == tenantId && l.Active, ct)
        || await db.Students.IgnoreQueryFilters().AnyAsync(s => s.UserId == userId && s.TenantId == tenantId, ct);
}
