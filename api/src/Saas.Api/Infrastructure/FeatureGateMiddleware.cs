using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Infrastructure.Auth;

namespace Saas.Api.Infrastructure;

/// <summary>Endpoint metadata: the route needs these catalogue features (added by <see cref="FeatureGateExtensions.RequireFeature{TBuilder}"/>).</summary>
public sealed class RequiresFeatureMetadata(string key)
{
    public string Key { get; } = key;
}

public static class FeatureGateExtensions
{
    /// <summary>
    /// Gates the endpoint (or every endpoint of a group) on a feature of <see cref="FeatureCatalogue"/>: off for the business or user means
    /// 403 <c>feature_off</c>. The catalogue's own route list gates the same way; this marks a group explicitly.
    /// </summary>
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, string key) where TBuilder : IEndpointConventionBuilder
    {
        if (FeatureCatalogue.Find(key) is null) throw new InvalidOperationException($"Unknown feature '{key}': add it to FeatureCatalogue.");
        builder.Add(b => b.Metadata.Add(new RequiresFeatureMetadata(key)));
        return builder;
    }
}

/// <summary>
/// The one feature check for API routes, after authorization: the features gating the endpoint (its <see cref="RequiresFeatureMetadata"/>
/// and every catalogue feature whose routes cover its template) are decided for the token's business and user by <see cref="FeatureGate"/>.
/// A student-portal token carries no business, so its school is looked up from the student record. The parent app, the patient portal
/// and the class device are gated by their access services once they know the school or clinic (<see cref="PortalFeatureGate"/>, with
/// this endpoint's features); public pages are not gated.
/// </summary>
public sealed class FeatureGateMiddleware(RequestDelegate next)
{
    private static readonly ConcurrentDictionary<Endpoint, string[]> KeysByEndpoint = new();

    public static string[] KeysFor(Endpoint endpoint) => KeysByEndpoint.GetOrAdd(endpoint, e =>
    {
        var keys = e.Metadata.GetOrderedMetadata<RequiresFeatureMetadata>().Select(m => m.Key);
        if (e is RouteEndpoint { RoutePattern.RawText: { } template }) keys = keys.Concat(FeatureCatalogue.KeysForRoute(template));
        return keys.Distinct().ToArray();
    });

    public async Task InvokeAsync(HttpContext context, ITenantContext tenant, ICurrentUser user, FeatureGate gate, IAppDbContext db)
    {
        if (context.GetEndpoint() is { } endpoint && context.User.Identity?.IsAuthenticated == true && KeysFor(endpoint) is { Length: > 0 } keys)
        {
            var ct = context.RequestAborted;
            var tenantId = tenant.TenantId;
            if (tenantId is null && user.UserId is { } studentUser && context.Request.Path.StartsWithSegments("/api/student"))
                tenantId = await db.Students.IgnoreQueryFilters().Where(s => s.UserId == studentUser).Select(s => (Guid?)s.TenantId).FirstOrDefaultAsync(ct);
            if (tenantId is { } id && await gate.ProductAsync(id, ct) is { } product)
                await gate.EnsureRouteAsync(keys, id, product, user.UserId, ct);
        }
        await next(context);
    }
}

/// <summary>The features gating the endpoint of the current request, for the portals' own checks (<see cref="PortalFeatureGate"/>).</summary>
public sealed class HttpRouteFeatures(IHttpContextAccessor accessor) : IRouteFeatures
{
    public IReadOnlyList<string> Keys => accessor.HttpContext?.GetEndpoint() is { } e ? FeatureGateMiddleware.KeysFor(e) : [];
}

/// <summary>The signed-in user, for the feature rules of the business their token is for (never a customer on a business's public page).</summary>
public sealed class HttpFeatureActor(IHttpContextAccessor accessor) : IFeatureActor
{
    public Guid? UserIdFor(Guid tenantId)
    {
        var principal = accessor.HttpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true) return null;
        return Guid.TryParse(principal.FindFirstValue(AppClaims.Tenant), out var tid) && tid == tenantId
            && Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId) ? userId : null;
    }
}
