using Saas.Api.Infrastructure;
using Saas.Application.Auth;
using Saas.Application.Branches;
using Saas.Application.Common;
using Saas.Infrastructure.Auth;

namespace Saas.Api.Endpoints;

/// <summary>
/// Wave 4 multi-branch (SchoolLink and CareLink): the proprietor's group of branches and its combined dashboard. Owners only (the token's
/// role); the service also checks memberships in the database and who owns the group. See docs/API.md "Branch groups".
/// </summary>
public static class GroupEndpoints
{
    public static void MapGroupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/group").WithTags("Branches").RequireAuthorization(Policies.Owner);
        group.MapGet("/", (BranchGroupService s, CancellationToken ct) => s.GetAsync(ct));
        group.MapPost("/", (CreateGroupRequest r, BranchGroupService s, CancellationToken ct) => s.CreateAsync(r, ct)).RequireRateLimiting(RateLimits.Admin);
        group.MapPatch("/", (RenameGroupRequest r, BranchGroupService s, CancellationToken ct) => s.RenameAsync(r, ct));
        group.MapDelete("/", async (BranchGroupService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(ct);
            return Results.NoContent();
        });
        group.MapGet("/dashboard", (BranchGroupService s, CancellationToken ct) => s.DashboardAsync(ct));

        // A business the owner already has joins; otherwise a new business is started (as POST /api/me/businesses, on a fresh scope since
        // this request's tenant is the head office) and joined in the same transaction, so the limit holds and nothing is left half made.
        group.MapPost("/branches", async (AddBranchRequest r, BranchGroupService s, ICurrentUser user, ITenantContext tenant,
            IServiceScopeFactory scopes, CancellationToken ct) =>
        {
            if (r.TenantId is { } existing) return await s.AddExistingAsync(existing, ct);
            var ticket = await s.PrepareNewBranchAsync(r, ct);
            using (var scope = scopes.CreateScope())
            {
                var groups = scope.ServiceProvider.GetRequiredService<BranchGroupService>();
                await scope.ServiceProvider.GetRequiredService<AuthService>().AddBranchBusinessAsync(user.UserId!.Value, tenant.TenantId!.Value,
                    new AddBusinessRequest(ticket.Name, Country: r.Country, Slug: r.Slug),
                    branch => groups.AttachNewBranchAsync(ticket, branch, r.CopySetup == true, ct), ct);
            }
            return await s.GetAsync(ct);
        }).RequireRateLimiting(RateLimits.Admin);
        group.MapDelete("/branches/{tenantId:guid}", async (Guid tenantId, BranchGroupService s, CancellationToken ct) =>
        {
            await s.RemoveBranchAsync(tenantId, ct);
            return Results.NoContent();
        });
    }
}
