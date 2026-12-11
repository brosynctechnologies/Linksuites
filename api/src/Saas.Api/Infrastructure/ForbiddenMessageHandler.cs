using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Saas.Domain.Core;

namespace Saas.Api.Infrastructure;

/// <summary>A 403 from a role check says which role is needed ("You need the Finance role for this."), for admins and business members.</summary>
public sealed class ForbiddenMessageHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _fallback = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden && result.AuthorizationFailure is { } failure)
        {
            // Every admin must use an authenticator app and this one hasn't set one up: the console sends them to set-up.
            if (failure.FailureReasons.Any(r => r.Message == PlatformRoleHandler.AuthenticatorRequired))
            {
                await WriteAsync(context, "Set up an authenticator app on your Security page before using the admin console.", PlatformRoleHandler.AuthenticatorRequired);
                return;
            }
            if (NeededRole(failure) is { } needed)
            {
                await WriteAsync(context, $"You need {needed} for this.", "forbidden");
                return;
            }
        }
        await _fallback.HandleAsync(next, context, policy, result);
    }

    private static async Task WriteAsync(HttpContext context, string detail, string code)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        var problem = new ProblemDetails { Status = 403, Title = "Forbidden", Detail = detail };
        problem.Extensions["code"] = code;
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    private static string? NeededRole(AuthorizationFailure failure)
    {
        foreach (var requirement in failure.FailedRequirements)
        {
            switch (requirement)
            {
                case PlatformRoleRequirement { Roles.Count: 0 }:
                    return "a platform admin role";
                case PlatformRoleRequirement p:
                    return $"the {string.Join(" or ", p.Roles.Select(Name))} role";
                case RolesAuthorizationRequirement r:
                    return $"the {string.Join(" or ", r.AllowedRoles)} role";
            }
        }
        return null;
    }

    private static string Name(PlatformRole role) => role == PlatformRole.SuperAdmin ? "Super admin" : role.ToString();
}
