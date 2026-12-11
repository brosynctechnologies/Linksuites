using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Saas.Application.Common;
using Saas.Api.Infrastructure;
using Saas.Application.Platform;
using Saas.Infrastructure.Auth;

namespace Saas.Api.Endpoints;

/// <summary>The platform admin panel (admin-web): sign-in, businesses, users, view-as, money, plans, audit and admins.</summary>
public static class PlatformEndpoints
{
    public static void MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/platform/auth").WithTags("Platform: auth").RequireRateLimiting(RateLimits.Auth);
        auth.MapPost("/login", (PlatformLoginRequest r, PlatformAuthService s, CancellationToken ct) => s.LoginAsync(r, ct));
        auth.MapPost("/verify", (PlatformVerifyRequest r, PlatformAuthService s, CancellationToken ct) => s.VerifyAsync(r, ct));

        app.MapPost("/api/platform/auth/logout", async (ClaimsPrincipal principal, ICurrentUser user, PlatformAuthService s, CancellationToken ct) =>
        {
            if (Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Jti), out var id)) await s.LogoutAsync(id, user.UserId!.Value, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.PlatformSession).WithTags("Platform: auth");

        // Passwords, for every product and the admin console.
        var password = app.MapGroup("/api/auth/password").WithTags("Auth").RequireRateLimiting(RateLimits.Auth);
        // Security pass: only queued (AccountEmailQueue), so the answer takes the same time whether or not the address has an account.
        password.MapPost("/forgot", (ForgotPasswordRequest r, AccountEmailQueue queue) =>
        {
            if (string.IsNullOrWhiteSpace(r.Email)) throw BadRequestException.Field("email", "Enter your email address.");
            queue.EnqueueReset(r);
            return Results.NoContent();
        }).RequireTurnstile();
        password.MapPost("/reset", async (ResetPasswordRequest r, PasswordService s, CancellationToken ct) =>
        {
            await s.ResetAsync(r, ct);
            return Results.NoContent();
        });
        password.MapPost("/change", async (ChangePasswordRequest r, PasswordService s, CancellationToken ct) =>
        {
            await s.ChangeAsync(r, ct);
            return Results.NoContent();
        }).RequireAuthorization();

        // The support view's "End view" button (the only write a support-view token may make).
        app.MapPost("/api/support-view/end", async (ClaimsPrincipal principal, AuthSessions sessions, CancellationToken ct) =>
        {
            if (principal.FindFirstValue(AppClaims.ViewAs) is null || !Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Jti), out var id))
                return Results.Forbid();
            await sessions.EndAsync(id, null, ct);
            return Results.NoContent();
        }).RequireAuthorization().WithTags("Account");

        // Who the admin is, and their own authenticator app: reachable even while every admin must have one and this admin hasn't set it up.
        var self = app.MapGroup("/api/platform").WithTags("Platform").RequireAuthorization(Policies.PlatformSession, Policies.PlatformAdminSetup)
            .RequireRateLimiting(RateLimits.Admin);
        self.MapGet("/me", (ClaimsPrincipal principal, PlatformMeService s, CancellationToken ct) => s.GetAsync(principal, ct));
        var authenticator = self.MapGroup("/account/authenticator");
        authenticator.MapGet("/", (AdminAuthenticatorService s, CancellationToken ct) => s.StatusAsync(ct));
        authenticator.MapPost("/setup", (AdminAuthenticatorService s, CancellationToken ct) => s.SetupAsync(ct));
        // The routes that check a code from the app are also held to the one-time-code limit per IP (guessing with a stolen session).
        authenticator.MapPost("/confirm", (AuthenticatorCodeRequest r, AdminAuthenticatorService s, CancellationToken ct) => s.ConfirmAsync(r, ct))
            .RequireRateLimiting(RateLimits.Otp);
        authenticator.MapPost("/disable", async (AuthenticatorCodeRequest r, AdminAuthenticatorService s, CancellationToken ct) =>
        {
            await s.DisableAsync(r, ct);
            return Results.NoContent();
        }).RequireRateLimiting(RateLimits.Otp);
        authenticator.MapPost("/recovery-codes", (AuthenticatorCodeRequest r, AdminAuthenticatorService s, CancellationToken ct) => s.RegenerateRecoveryCodesAsync(r, ct))
            .RequireRateLimiting(RateLimits.Otp);

        // Every other platform route needs an admin-panel session (password + code) and an active admin role.
        var platform = app.MapGroup("/api/platform").WithTags("Platform").RequireAuthorization(Policies.PlatformSession, Policies.PlatformAdmin)
            .RequireRateLimiting(RateLimits.Admin);
        platform.MapGet("/health", (HealthService s, CancellationToken ct) => s.GetAsync(ct));

        // Console sign-in rules: whether every admin must use an authenticator app (super admins only).
        platform.MapGet("/settings/admin-sign-in", (PlatformSignInSettingsService s, CancellationToken ct) => s.GetAsync(ct))
            .RequireAuthorization(Policies.PlatformSuper);
        platform.MapPut("/settings/admin-sign-in", (SaveSignInSettingsRequest r, PlatformSignInSettingsService s, CancellationToken ct) => s.UpdateAsync(r, ct))
            .RequireAuthorization(Policies.PlatformSuper);
        platform.MapPost("/view-as/{sessionId:guid}/end", async (Guid sessionId, ICurrentUser user, AuthSessions sessions, CancellationToken ct) =>
        {
            return await sessions.EndSupportViewAsync(sessionId, user.UserId, ct) == 0
                ? Results.Problem(statusCode: 404, title: "Not found", detail: "That support view has already ended or doesn't exist.")
                : Results.NoContent();
        }).RequireAuthorization(Policies.PlatformSupport);

        var businesses = platform.MapGroup("/businesses");
        businesses.MapGet("/", (string? q, string? product, Saas.Domain.Core.TenantStatus? status, string? plan, int? page, int? pageSize,
            PlatformBusinessService s, CancellationToken ct) => s.SearchAsync(q, product, status, plan, page ?? 1, pageSize ?? 25, ct))
            .RequireAuthorization(Policies.PlatformSupportOrFinance);
        businesses.MapGet("/{id:guid}", (Guid id, PlatformBusinessService s, CancellationToken ct) => s.DetailAsync(id, ct))
            .RequireAuthorization(Policies.PlatformSupportOrFinance);
        businesses.MapPost("/{id:guid}/suspend", async (Guid id, ReasonRequest r, PlatformBusinessService s, CancellationToken ct) =>
        {
            await s.SuspendAsync(id, r, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.PlatformSupport);
        businesses.MapPost("/{id:guid}/reactivate", async (Guid id, ReasonRequest r, PlatformBusinessService s, CancellationToken ct) =>
        {
            await s.ReactivateAsync(id, r, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.PlatformSupport);

        businesses.MapPost("/{id:guid}/view-as", (Guid id, ReasonRequest r, ViewAsService s, CancellationToken ct) => s.StartAsync(id, r, ct))
            .RequireAuthorization(Policies.PlatformSupport);

        // Any member of a business sees when support viewed it.
        app.MapGet("/api/account/activity", (AccountActivityService s, CancellationToken ct) => s.ListAsync(ct)).RequireAuthorization().WithTags("Account");

        businesses.MapPost("/{id:guid}/comp", async (Guid id, CompRequest r, PlatformPlansService s, CancellationToken ct) =>
        {
            await s.CompAsync(id, r, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.PlatformFinance);

        platform.MapGet("/overview", (PlatformOverviewService s, CancellationToken ct) => s.GetAsync(ct));

        // Pay as you go (SchoolLink, CareLink): the switch, prices, special rates and the businesses on it. Finance and super admins.
        var payg = platform.MapGroup("/payg/{product}").RequireAuthorization(Policies.PlatformFinance);
        payg.MapGet("/", (string product, PlatformPaygService s, CancellationToken ct) => s.GetAsync(product, ct));
        payg.MapPut("/", (string product, SavePaygSettingsRequest r, PlatformPaygService s, CancellationToken ct) => s.SaveAsync(product, r, ct));
        payg.MapPut("/rates/{tenantId:guid}", (string product, Guid tenantId, SavePaygRateRequest r, PlatformPaygService s, CancellationToken ct) =>
            s.SaveRateAsync(product, tenantId, r, ct));
        payg.MapDelete("/rates/{tenantId:guid}", async (string product, Guid tenantId, PlatformPaygService s, CancellationToken ct) =>
        {
            await s.RemoveRateAsync(product, tenantId, ct);
            return Results.NoContent();
        });

        var plans = platform.MapGroup("/plans").RequireAuthorization(Policies.PlatformFinance);
        plans.MapGet("/", (PlatformPlansService s, CancellationToken ct) => s.ListAsync(ct));
        plans.MapPost("/", (SavePlanRequest r, PlatformPlansService s, CancellationToken ct) => s.CreateAsync(r, ct));
        plans.MapPut("/{id:guid}", (Guid id, SavePlanRequest r, PlatformPlansService s, CancellationToken ct) => s.UpdateAsync(id, r, ct));
        // Copies the plan's current limits and feature lines onto its running subscriptions (their price stays what they paid).
        plans.MapPost("/{id:guid}/apply-to-subscribers", (Guid id, ReasonRequest r, PlatformPlansService s, CancellationToken ct) => s.ApplyToSubscribersAsync(id, r, ct));

        platform.MapGet("/payments", (string? product, string? status, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize,
            PlatformMoneyService s, CancellationToken ct) => s.PaymentsAsync(product, status, from, to, page ?? 1, pageSize ?? 50, ct))
            .RequireAuthorization(Policies.PlatformFinance);
        platform.MapGet("/payments.csv", async (string? product, string? status, DateTimeOffset? from, DateTimeOffset? to, PlatformMoneyService s, CancellationToken ct) =>
            Results.File(System.Text.Encoding.UTF8.GetBytes(await s.CsvAsync(product, status, from, to, ct)), "text/csv", "payments.csv"))
            .RequireAuthorization(Policies.PlatformFinance);
        // Wave 4: refund a plan payment (in full or in part, once) through the provider that took it, or by hand for a bank transfer.
        platform.MapPost("/payments/{id:guid}/refund", (Guid id, PlanRefundRequest r, PlatformRefundsService s, CancellationToken ct) => s.RefundAsync(id, r, ct))
            .RequireAuthorization(Policies.PlatformFinance);

        // The online payment switch, plan provider and company bank details. Finance reads them; only a super admin changes where money goes.
        platform.MapGet("/payment-settings", (PlatformPaymentSettingsService s, CancellationToken ct) => s.GetAsync(ct))
            .RequireAuthorization(Policies.PlatformFinance);
        platform.MapPut("/payment-settings", (SavePaymentSettingsRequest r, PlatformPaymentSettingsService s, CancellationToken ct) => s.UpdateAsync(r, ct))
            .RequireAuthorization(Policies.PlatformSuper);

        // Wave 4: feature flags. Support reads them; only a super admin changes who gets a feature.
        var flags = platform.MapGroup("/flags");
        flags.MapGet("/", (PlatformFlagsService s, CancellationToken ct) => s.ListAsync(ct)).RequireAuthorization(Policies.PlatformSupport);
        flags.MapPost("/", (SaveFeatureFlagRequest r, PlatformFlagsService s, CancellationToken ct) => s.CreateAsync(r, ct))
            .RequireAuthorization(Policies.PlatformSuper);
        flags.MapPut("/{key}", (string key, SaveFeatureFlagRequest r, PlatformFlagsService s, CancellationToken ct) => s.UpdateAsync(key, r, ct))
            .RequireAuthorization(Policies.PlatformSuper);
        flags.MapDelete("/{key}", async (string key, PlatformFlagsService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(key, ct);
            return Results.NoContent();
        }).RequireAuthorization(Policies.PlatformSuper);
        // The flags on for the signed-in business, for the product apps (no admin role needed).
        app.MapGet("/api/me/flags", (MyFlagsService s, CancellationToken ct) => s.GetAsync(ct)).RequireAuthorization().WithTags("Account");

        // Feature switches: every feature of every app (FeatureCatalogue). Support reads the rules and asks why a feature is on or off;
        // only a super admin changes who has a feature. The catalogue (with every plan limit key) also feeds Finance's plan editor.
        var features = platform.MapGroup("/features");
        features.MapGet("/", (PlatformFeaturesService s, CancellationToken ct) => s.ListAsync(ct)).RequireAuthorization(Policies.PlatformSupport);
        features.MapGet("/catalogue", (PlatformFeaturesService s, CancellationToken ct) => s.CatalogueAsync(ct))
            .RequireAuthorization(Policies.PlatformSupportOrFinance);
        features.MapGet("/effective", (Guid? businessId, Guid? userId, PlatformFeaturesService s, CancellationToken ct) => s.EffectiveAsync(businessId, userId, ct))
            .RequireAuthorization(Policies.PlatformSupport);
        features.MapGet("/{key}", (string key, PlatformFeaturesService s, CancellationToken ct) => s.GetAsync(key, ct)).RequireAuthorization(Policies.PlatformSupport);
        features.MapPut("/{key}", (string key, SaveFeatureRuleRequest r, PlatformFeaturesService s, CancellationToken ct) => s.UpdateAsync(key, r, ct))
            .RequireAuthorization(Policies.PlatformSuper);
        // The signed-in business's features by state (on, off, upgrade), for the product apps' nav.
        // A parent or portal patient (no business in the token) names the school or clinic it is looking at: ?business={tenantId}.
        app.MapGet("/api/me/features", (Guid? business, MyFeaturesService s, CancellationToken ct) => s.GetAsync(ct, business)).RequireAuthorization().WithTags("Account");

        // Errors seen in production (API crashes and web app crash reports), grouped by kind. Support reads them and marks them fixed.
        var errors = platform.MapGroup("/errors").RequireAuthorization(Policies.PlatformSupport);
        errors.MapGet("/", (string? status, PlatformErrorsService s, CancellationToken ct) => s.ListAsync(status, ct));
        errors.MapPost("/{id:guid}/resolve", (Guid id, PlatformErrorsService s, CancellationToken ct) => s.ResolveAsync(id, ct));

        // Plan payments by bank transfer: checked against the company account, then confirmed or rejected.
        var transfers = platform.MapGroup("/transfers").RequireAuthorization(Policies.PlatformFinance);
        transfers.MapGet("/", (string? status, PlatformTransfersService s, CancellationToken ct) => s.ListAsync(status, ct));
        // Body optional: { anyway: true, note } also confirms a withdrawn or rejected claim (money that arrived after all).
        transfers.MapPost("/{id:guid}/confirm", (Guid id, ConfirmTransferRequest? r, PlatformTransfersService s, CancellationToken ct) => s.ConfirmAsync(id, r, ct));
        transfers.MapPost("/{id:guid}/reject", (Guid id, ReasonRequest r, PlatformTransfersService s, CancellationToken ct) => s.RejectAsync(id, r, ct));

        platform.MapGet("/audit", (Guid? tenantId, Guid? actorId, string? entityType, string? action, string? product, DateTimeOffset? from, DateTimeOffset? to,
            int? page, int? pageSize, PlatformAuditService s, CancellationToken ct) =>
            s.QueryAsync(tenantId, actorId, entityType, action, from, to, page ?? 1, pageSize ?? 50, ct, product)).RequireAuthorization(Policies.PlatformSupport);

        // Demo data: what the demo seeder made, and removing all of it (super admins; seeding runs on the server: `demo seed`).
        var demo = platform.MapGroup("/demo").RequireAuthorization(Policies.PlatformSuper);
        demo.MapGet("/", (Saas.Infrastructure.Demo.DemoDataService s, CancellationToken ct) => s.StatusAsync(ct));
        demo.MapPost("/remove", async (Saas.Infrastructure.Demo.RemoveDemoRequest r, Saas.Infrastructure.Demo.DemoDataService s, CancellationToken ct) =>
        {
            if (!string.Equals(r.Confirm?.Trim(), Saas.Infrastructure.Demo.DemoDataService.ConfirmWord, StringComparison.Ordinal))
                throw BadRequestException.Field("confirm", $"Type {Saas.Infrastructure.Demo.DemoDataService.ConfirmWord} to confirm.");
            return await s.RemoveAsync(string.IsNullOrWhiteSpace(r.Product) ? null : r.Product.Trim().ToLowerInvariant(), ct);
        });

        var admins = platform.MapGroup("/admins").RequireAuthorization(Policies.PlatformSuper);
        admins.MapGet("/", (PlatformAdminsService s, CancellationToken ct) => s.ListAsync(ct));
        admins.MapPost("/", (AddAdminRequest r, PlatformAdminsService s, CancellationToken ct) => s.AddAsync(r, ct));
        admins.MapPut("/{id:guid}", (Guid id, ChangeRoleRequest r, PlatformAdminsService s, CancellationToken ct) => s.ChangeRoleAsync(id, r, ct));
        admins.MapDelete("/{id:guid}", async (Guid id, PlatformAdminsService s, CancellationToken ct) =>
        {
            await s.RemoveAsync(id, ct);
            return Results.NoContent();
        });
        // A lost phone: removes the admin's authenticator app (audited; they're emailed) so they sign in with an emailed code again.
        admins.MapPost("/{id:guid}/reset-authenticator", async (Guid id, AdminAuthenticatorService s, CancellationToken ct) =>
        {
            await s.ResetAsync(id, ct);
            return Results.NoContent();
        });

        // Wave 4 (4e item 5): support edits a business's public content when it asks (reason required, audited, owner emailed).
        var content = platform.MapGroup("/content").RequireAuthorization(Policies.PlatformSupport);
        content.MapGet("/businesses/{id:guid}/listings", (Guid id, ContentEditService s, CancellationToken ct) => s.ListingsAsync(id, ct));
        content.MapGet("/listings/{id:guid}", (Guid id, ContentEditService s, CancellationToken ct) => s.ListingAsync(id, ct));
        content.MapPut("/listings/{id:guid}", (Guid id, EditListingContentRequest r, ContentEditService s, CancellationToken ct) => s.EditListingAsync(id, r, ct));
        content.MapGet("/stores/{id:guid}", (Guid id, ContentEditService s, CancellationToken ct) => s.StoreAsync(id, ct));
        content.MapPut("/stores/{id:guid}", (Guid id, EditStoreContentRequest r, ContentEditService s, CancellationToken ct) => s.EditStoreAsync(id, r, ct));
        content.MapPut("/products/{id:guid}", (Guid id, EditProductContentRequest r, ContentEditService s, CancellationToken ct) => s.EditProductAsync(id, r, ct));

        var users = platform.MapGroup("/users").RequireAuthorization(Policies.PlatformSupport);
        users.MapGet("/", (string? q, PlatformUserService s, CancellationToken ct) => s.SearchAsync(q, ct));
        users.MapGet("/{id:guid}", (Guid id, PlatformUserService s, CancellationToken ct) => s.DetailAsync(id, ct));
        users.MapPost("/{id:guid}/unlock", async (Guid id, PlatformUserService s, CancellationToken ct) =>
        {
            await s.UnlockAsync(id, ct);
            return Results.NoContent();
        });
        users.MapPost("/{id:guid}/send-login-code", async (Guid id, PlatformUserService s, AuthService auth, CancellationToken ct) =>
        {
            await s.SendLoginCodeAsync(id, (email, c) => auth.RequestOtpAsync(new Saas.Application.Auth.OtpRequest(email), c), ct);
            return Results.NoContent();
        });
        users.MapPost("/{id:guid}/send-password-reset", async (Guid id, PlatformUserService s, PasswordService passwords, CancellationToken ct) =>
        {
            await s.SendPasswordResetAsync(id, (email, product, c) => passwords.ForgotAsync(new ForgotPasswordRequest(email, product), c), ct);
            return Results.NoContent();
        });
        users.MapPost("/{id:guid}/sign-out-everywhere", async (Guid id, PlatformUserService s, CancellationToken ct) =>
        {
            await s.SignOutEverywhereAsync(id, ct);
            return Results.NoContent();
        });
    }
}
