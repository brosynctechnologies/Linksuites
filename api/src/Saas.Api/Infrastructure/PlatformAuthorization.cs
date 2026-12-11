using Microsoft.AspNetCore.Authorization;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Infrastructure.Auth;

namespace Saas.Api.Infrastructure;

/// <summary>
/// Needs an active platform admin with one of <see cref="Roles"/> (any role when empty). SuperAdmin always passes.
/// <see cref="AllowsSetup"/>: also passes while the admin must still set up an authenticator app (their own security page and "who am I").
/// </summary>
public sealed class PlatformRoleRequirement(params PlatformRole[] roles) : IAuthorizationRequirement
{
    public IReadOnlyCollection<PlatformRole> Roles { get; } = roles;
    public bool AllowsSetup { get; init; }
}

/// <summary>
/// Checks the admin's role in the database on every request, so removing an admin or changing their role takes effect
/// immediately rather than when their token expires. The <c>padm</c> claim only tells the web apps what to show.
/// While every admin must use an authenticator app, an admin without one is refused everything else (403 <c>authenticator_required</c>).
/// </summary>
public sealed class PlatformRoleHandler(PlatformAccess access, ICurrentUser user) : AuthorizationHandler<PlatformRoleRequirement>
{
    public const string AuthenticatorRequired = "authenticator_required";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PlatformRoleRequirement requirement)
    {
        if (user.UserId is not { } userId || context.User.FindFirst(AppClaims.PlatformAdmin) is null) return;
        if (await access.ActiveRoleAsync(userId, CancellationToken.None) is not { } role || !PlatformAccess.Allows(role, requirement.Roles)) return;
        if (!requirement.AllowsSetup && await access.MustSetUpAuthenticatorAsync(userId, CancellationToken.None))
        {
            context.Fail(new AuthorizationFailureReason(this, AuthenticatorRequired));
            return;
        }
        context.Succeed(requirement);
    }
}
