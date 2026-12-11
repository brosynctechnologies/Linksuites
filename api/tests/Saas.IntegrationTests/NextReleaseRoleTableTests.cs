using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Every admin route × every admin role. The table is the intended design (docs/PLATFORM_API.md); a route missing from it fails
/// the test, so a new admin route can't ship without someone deciding who may use it. SuperAdmin may use everything.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed partial class NextReleaseRoleTableTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Any = "any";
    private static readonly PlatformRole Mod = PlatformRole.Moderator, Fin = PlatformRole.Finance, Sup = PlatformRole.Support;

    /// <summary>"METHOD pattern" → roles allowed besides SuperAdmin (null = any admin).</summary>
    private static readonly Dictionary<string, PlatformRole[]?> Table = new()
    {
        ["GET /api/platform/me"] = null,
        ["GET /api/platform/health"] = null,
        // Every admin's own authenticator app (also reachable while the "require it" switch sends them to set one up).
        ["GET /api/platform/account/authenticator/"] = null,
        ["POST /api/platform/account/authenticator/setup"] = null,
        ["POST /api/platform/account/authenticator/confirm"] = null,
        ["POST /api/platform/account/authenticator/disable"] = null,
        ["POST /api/platform/account/authenticator/recovery-codes"] = null,
        ["GET /api/platform/settings/admin-sign-in"] = [], // requiring an authenticator for every admin: super admin only
        ["PUT /api/platform/settings/admin-sign-in"] = [],
        ["POST /api/platform/admins/{id:guid}/reset-authenticator"] = [],
        ["GET /api/platform/overview"] = null,
        ["GET /api/admin/overview"] = null,

        ["GET /api/platform/businesses/"] = [Sup, Fin],
        ["GET /api/platform/businesses/{id:guid}"] = [Sup, Fin],
        ["POST /api/platform/businesses/{id:guid}/suspend"] = [Sup],
        ["POST /api/platform/businesses/{id:guid}/reactivate"] = [Sup],
        ["POST /api/platform/businesses/{id:guid}/view-as"] = [Sup],
        ["POST /api/platform/view-as/{sessionId:guid}/end"] = [Sup],
        ["GET /api/platform/audit"] = [Sup],
        ["GET /api/platform/users/"] = [Sup],
        ["GET /api/platform/users/{id:guid}"] = [Sup],
        ["POST /api/platform/users/{id:guid}/unlock"] = [Sup],
        ["POST /api/platform/users/{id:guid}/send-login-code"] = [Sup],
        ["POST /api/platform/users/{id:guid}/send-password-reset"] = [Sup],
        ["POST /api/platform/users/{id:guid}/sign-out-everywhere"] = [Sup],
        // Wave 4 (4e item 5): editing customer content when the business asks.
        ["GET /api/platform/content/businesses/{id:guid}/listings"] = [Sup],
        ["GET /api/platform/content/listings/{id:guid}"] = [Sup],
        ["PUT /api/platform/content/listings/{id:guid}"] = [Sup],
        ["GET /api/platform/content/stores/{id:guid}"] = [Sup],
        ["PUT /api/platform/content/stores/{id:guid}"] = [Sup],
        ["PUT /api/platform/content/products/{id:guid}"] = [Sup],

        ["POST /api/platform/businesses/{id:guid}/comp"] = [Fin],
        ["GET /api/platform/payments"] = [Fin],
        ["GET /api/platform/payments.csv"] = [Fin],
        ["POST /api/platform/payments/{id:guid}/refund"] = [Fin],
        // Pay as you go (SchoolLink, CareLink): switch, prices, special rates, businesses on it.
        ["GET /api/platform/payg/{product}/"] = [Fin],
        ["PUT /api/platform/payg/{product}/"] = [Fin],
        ["PUT /api/platform/payg/{product}/rates/{tenantId:guid}"] = [Fin],
        ["DELETE /api/platform/payg/{product}/rates/{tenantId:guid}"] = [Fin],
        ["GET /api/platform/plans/"] = [Fin],
        ["POST /api/platform/plans/"] = [Fin],
        ["PUT /api/platform/plans/{id:guid}"] = [Fin],
        ["GET /api/admin/payouts"] = [Fin],
        ["POST /api/admin/payouts/{id:guid}/paid"] = [Fin],
        ["POST /api/admin/payouts/{id:guid}/reject"] = [Fin],
        ["GET /api/admin/payouts/settings"] = [Fin],
        ["POST /api/admin/payouts/{id:guid}/send"] = [Fin],
        ["POST /api/admin/course-orders/{id:guid}/refund"] = [Fin],
        ["POST /api/admin/stays/{id:guid}/refund"] = [Fin],
        ["GET /api/platform/payment-settings"] = [Fin],
        ["PUT /api/platform/payment-settings"] = [], // where money goes: super admin only
        ["GET /api/platform/settings/bot-protection"] = [], // the Turnstile keys: super admin only
        ["PUT /api/platform/settings/bot-protection"] = [],
        ["GET /api/platform/transfers/"] = [Fin],
        ["POST /api/platform/transfers/{id:guid}/confirm"] = [Fin],
        ["POST /api/platform/transfers/{id:guid}/reject"] = [Fin],
        ["GET /api/platform/sms/"] = [Fin],
        ["GET /api/platform/sms/businesses"] = [Fin],
        ["GET /api/platform/sms/businesses/{id:guid}/ledger"] = [Fin],
        ["POST /api/platform/sms/businesses/{id:guid}/adjust"] = [Fin],
        ["GET /api/platform/flags/"] = [Sup],
        ["POST /api/platform/flags/"] = [], // who gets a feature: super admin only
        ["PUT /api/platform/flags/{key}"] = [],
        ["DELETE /api/platform/flags/{key}"] = [],
        // Feature switches: Support reads the rules and why a feature is on or off; only a super admin changes them. The catalogue (with
        // every plan limit key) also feeds Finance's plan editor.
        ["GET /api/platform/features/"] = [Sup],
        ["GET /api/platform/features/catalogue"] = [Sup, Fin],
        ["GET /api/platform/features/effective"] = [Sup],
        ["GET /api/platform/features/{key}"] = [Sup],
        ["PUT /api/platform/features/{key}"] = [],
        ["POST /api/platform/plans/{id:guid}/apply-to-subscribers"] = [Fin],
        ["GET /api/platform/errors/"] = [Sup],
        ["POST /api/platform/errors/{id:guid}/resolve"] = [Sup],

        ["GET /api/admin/categories"] = [Mod],
        ["POST /api/admin/categories"] = [Mod],
        ["PUT /api/admin/categories/{id:guid}"] = [Mod],
        ["GET /api/admin/course-reviews"] = [Mod],
        ["POST /api/admin/course-reviews/{id:guid}"] = [Mod],
        ["GET /api/admin/property/moderation"] = [Mod],
        ["POST /api/admin/property/listings/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/projects"] = [Mod],
        ["POST /api/admin/property/projects/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/locations"] = [Mod],
        ["POST /api/admin/property/locations"] = [Mod],
        ["PUT /api/admin/property/locations/{id:guid}"] = [Mod],
        ["GET /api/admin/property/reports"] = [Mod],
        ["POST /api/admin/property/reports/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/reviews"] = [Mod],
        ["POST /api/admin/property/reviews/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/verifications"] = [Mod],
        ["POST /api/admin/property/verifications/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/verifications/{id:guid}/documents/{index:int}"] = [Mod],
        // Wave 4 (4d): partners, banner moderation and guides.
        ["GET /api/admin/property/partners"] = [Mod],
        ["POST /api/admin/property/partners"] = [Mod],
        ["PUT /api/admin/property/partners/{id:guid}"] = [Mod],
        ["GET /api/admin/property/banners"] = [Mod],
        ["POST /api/admin/property/banners/{id:guid}/decision"] = [Mod],
        ["GET /api/admin/property/articles"] = [Mod],
        ["POST /api/admin/property/articles"] = [Mod],
        ["POST /api/admin/property/articles/preview"] = [Mod],
        ["GET /api/admin/property/articles/{id:guid}"] = [Mod],
        ["PUT /api/admin/property/articles/{id:guid}"] = [Mod],
        ["DELETE /api/admin/property/articles/{id:guid}"] = [Mod],
        ["POST /api/admin/property/articles/{id:guid}/publish"] = [Mod],
        ["POST /api/admin/property/articles/{id:guid}/unpublish"] = [Mod],
        ["POST /api/admin/property/article-images"] = [Mod],
        ["GET /api/admin/property/article-images/{id:guid}"] = [Mod],

        ["GET /api/platform/demo/"] = [],
        ["POST /api/platform/demo/remove"] = [], // super admins only; without the typed REMOVE it answers 400
        ["GET /api/platform/admins/"] = [],
        ["POST /api/platform/admins/"] = [],
        ["PUT /api/platform/admins/{id:guid}"] = [],
        ["DELETE /api/platform/admins/{id:guid}"] = [],

        // Wave 4 (admin console): email campaigns, super admin only.
        ["GET /api/platform/campaigns/"] = [],
        ["POST /api/platform/campaigns/"] = [],
        ["POST /api/platform/campaigns/audience"] = [],
        ["GET /api/platform/campaigns/{id:guid}"] = [],
        ["PUT /api/platform/campaigns/{id:guid}"] = [],
        ["POST /api/platform/campaigns/{id:guid}/test"] = [],
        ["POST /api/platform/campaigns/{id:guid}/send"] = [],
        ["POST /api/platform/campaigns/{id:guid}/cancel"] = [],

        // Wave 4 (admin console): the report builder.
        ["GET /api/platform/reports/"] = [Fin],
        ["POST /api/platform/reports/"] = [Fin],
        ["DELETE /api/platform/reports/{id:guid}"] = [Fin],
        ["POST /api/platform/reports/run"] = [Fin],
        ["POST /api/platform/reports/run.csv"] = [Fin],
    };

    /// <summary>Sign-in routes, not role-gated.</summary>
    private static readonly HashSet<string> Exempt = ["POST /api/platform/auth/login", "POST /api/platform/auth/verify", "POST /api/platform/auth/logout"];

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    private List<(string Method, string Pattern)> AdminRoutes()
    {
        _ = api.CreateClient();
        return api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } p && (p.StartsWith("/api/platform") || p.StartsWith("/api/admin")))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (m, e.RoutePattern.RawText!)))
            .Where(r => !Exempt.Contains($"{r.m} {r.Item2}")).Distinct().ToList();
    }

    [Fact]
    public void Every_admin_route_is_in_the_table()
    {
        var missing = AdminRoutes().Select(r => $"{r.Method} {r.Pattern}").Where(k => !Table.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "Decide who may use: " + string.Join(", ", missing));
    }

    [Fact]
    public async Task Each_role_reaches_exactly_its_routes()
    {
        var clients = new Dictionary<PlatformRole, HttpClient>();
        foreach (var role in Enum.GetValues<PlatformRole>()) clients[role] = (await PlatformAuthTests.PanelAdminAsync(api, role)).Client;
        var (customer, _) = await PlatformRoleTests.AdminWithRoleAsync(api, PlatformRole.Support); // a customer-app token, not a console session
        var failures = new List<string>();

        foreach (var (method, pattern) in AdminRoutes())
        {
            var allowed = Table[$"{method} {pattern}"];
            var path = Parameter().Replace(pattern, m => m.Value.Contains(":int") ? "0" : Guid.NewGuid().ToString());
            foreach (var (role, client) in clients.Append(new(default, customer)).Select((c, i) => (i < clients.Count ? c.Key : (PlatformRole?)null, c.Value)))
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (method is "POST" or "PUT") request.Content = JsonContent.Create(new { });
                var status = (await client.SendAsync(request, Ct)).StatusCode;
                var should = role is { } r && (r == PlatformRole.SuperAdmin || allowed is null || allowed.Contains(r));
                if (should && (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized || (int)status >= 500))
                    failures.Add($"{role} {method} {pattern} → {(int)status}, expected access");
                if (!should && status is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))
                    failures.Add($"{role?.ToString() ?? "customer token"} {method} {pattern} → {(int)status}, expected 403");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
