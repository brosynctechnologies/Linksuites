using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Platform;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 admin console: platform feature flags. A flag is off, on for all businesses, on for a percentage of them (a stable hash of the
/// business id) or on for named businesses. Super admins edit them, Support reads them, every change is audited, and the apps read the
/// flags on for their business from <c>GET /api/me/flags</c> (cached briefly; a save drops the cache).
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class FeatureFlagTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static string NewKey() => $"test-{Guid.NewGuid():N}"[..20];

    private async Task<HttpClient> SuperAsync() => (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin)).Client;

    private async Task<(HttpClient Owner, Guid TenantId)> BusinessAsync(string name)
    {
        var (owner, auth) = await api.SignupAsync(name);
        return (owner, auth.GetProperty("tenant").GetProperty("id").GetGuid());
    }

    private static async Task<List<string>> FlagsAsync(HttpClient client) =>
        (await Json(await client.GetAsync("/api/me/flags", Ct))).GetProperty("flags").EnumerateArray().Select(f => f.GetString()!).ToList();

    [Fact]
    public async Task A_flag_turned_on_for_everyone_reaches_every_business_at_once_and_every_change_is_audited()
    {
        var super = await SuperAsync();
        var (owner, _) = await BusinessAsync("FlagAll");
        var key = NewKey();

        var created = await Json(await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "A new screen being tried out.", state = "Off" }, Ct));
        Assert.Equal(("Off", key), (created.GetProperty("state").GetString(), created.GetProperty("key").GetString()));
        Assert.DoesNotContain(key, await FlagsAsync(owner)); // also fills the cache

        await Json(await super.PutAsJsonAsync($"/api/platform/flags/{key}", new { description = "A new screen being tried out.", state = "All" }, Ct));
        Assert.Contains(key, await FlagsAsync(owner)); // the save dropped the cache

        var list = await Json(await super.GetAsync("/api/platform/flags", Ct));
        var row = list.EnumerateArray().Single(f => f.GetProperty("key").GetString() == key);
        Assert.Equal("All", row.GetProperty("state").GetString());
        Assert.False(string.IsNullOrEmpty(row.GetProperty("updatedByName").GetString()));

        var actions = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.EntityType == "FeatureFlag" && a.EntityId == key).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["flag.create", "flag.update"], actions.Order().ToList());

        Assert.Equal(HttpStatusCode.NoContent, (await super.DeleteAsync($"/api/platform/flags/{key}", Ct)).StatusCode);
        Assert.DoesNotContain(key, await FlagsAsync(owner));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "flag.delete" && a.EntityId == key, Ct)));
        Assert.Equal(HttpStatusCode.NotFound, (await super.DeleteAsync($"/api/platform/flags/{key}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_flag_for_named_businesses_reaches_only_them()
    {
        var super = await SuperAsync();
        var (named, namedId) = await BusinessAsync("FlagNamed");
        var (other, _) = await BusinessAsync("FlagOther");
        var key = NewKey();

        var created = await Json(await super.PostAsJsonAsync("/api/platform/flags",
            new { key, description = "Pilot with one clinic.", state = "Named", businessIds = new[] { namedId } }, Ct));

        Assert.Equal(namedId, created.GetProperty("businesses")[0].GetProperty("id").GetGuid());
        Assert.Contains(key, await FlagsAsync(named));
        Assert.DoesNotContain(key, await FlagsAsync(other));
    }

    [Fact]
    public async Task A_percentage_flag_picks_a_stable_share_of_businesses()
    {
        var super = await SuperAsync();
        var key = NewKey();
        await Json(await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "Half of businesses.", state = "Percentage", percentage = 50 }, Ct));

        using var scope = api.Services.CreateScope();
        var flags = scope.ServiceProvider.GetRequiredService<IFeatureFlags>();
        var tenants = Enumerable.Range(0, 1000).Select(_ => Guid.NewGuid()).ToList();
        var on = new List<bool>();
        foreach (var t in tenants) on.Add(await flags.IsEnabledAsync(key, t, Ct));
        Assert.InRange(on.Count(x => x), 400, 600);
        for (var i = 0; i < 50; i++) Assert.Equal(on[i], await flags.IsEnabledAsync(key, tenants[i], Ct)); // the same business, the same answer
        Assert.Equal(FeatureFlagRules.Bucket(key, tenants[0]) < 50, on[0]);
        Assert.False(await flags.IsEnabledAsync("no-such-flag", tenants[0], Ct));

        await Json(await super.PutAsJsonAsync($"/api/platform/flags/{key}", new { description = "Everyone.", state = "Percentage", percentage = 100 }, Ct));
        Assert.True(await flags.IsEnabledAsync(key, tenants[1], Ct));
    }

    [Fact]
    public async Task Super_admins_edit_support_reads_and_others_are_refused()
    {
        var super = await SuperAsync();
        var support = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support)).Client;
        var finance = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance)).Client;
        var key = NewKey();
        await Json(await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "Role check.", state = "Off" }, Ct));

        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/platform/flags", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsJsonAsync($"/api/platform/flags/{key}", new { description = "x", state = "All" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/platform/flags", new { key = NewKey(), description = "x", state = "All" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/platform/flags", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/me/flags", Ct)).StatusCode);
    }

    [Fact]
    public async Task Flags_are_checked()
    {
        var super = await SuperAsync();
        var key = NewKey();
        await Json(await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "Taken.", state = "Off" }, Ct));

        Assert.Equal(HttpStatusCode.Conflict, (await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "Again.", state = "Off" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/flags", new { key = "Bad Key!", description = "x", state = "Off" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/flags", new { key = NewKey(), description = "x", state = "Percentage", percentage = 101 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/flags", new { key = NewKey(), description = "x", state = "Named" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await super.PostAsJsonAsync("/api/platform/flags",
            new { key = NewKey(), description = "x", state = "Named", businessIds = new[] { Guid.NewGuid() } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await super.PutAsJsonAsync($"/api/platform/flags/{NewKey()}", new { description = "x", state = "All" }, Ct)).StatusCode);

        // The key in the path is read as create stores it: trimmed and lowercased.
        var loud = Uri.EscapeDataString($" {key.ToUpperInvariant()} ");
        var changed = await Json(await super.PutAsJsonAsync($"/api/platform/flags/{loud}", new { description = "Shouted.", state = "All" }, Ct));
        Assert.Equal((key, "Shouted."), (changed.GetProperty("key").GetString(), changed.GetProperty("description").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await super.DeleteAsync($"/api/platform/flags/{loud}", Ct)).StatusCode);
        Assert.False(await api.WithDbAsync(db => db.FeatureFlags.AnyAsync(f => f.Key == key, Ct)));
    }

    [Fact]
    public async Task A_support_view_reads_the_business_flags()
    {
        var super = await SuperAsync();
        var (_, tenantId) = await BusinessAsync("FlagViewed");
        var key = NewKey();
        await Json(await super.PostAsJsonAsync("/api/platform/flags", new { key, description = "Seen in support view.", state = "Named", businessIds = new[] { tenantId } }, Ct));
        var support = (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Support)).Client;
        var viewAs = await Json(await support.PostAsJsonAsync($"/api/platform/businesses/{tenantId}/view-as", new { reason = "Customer says a screen is missing." }, Ct));
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", viewAs.GetProperty("token").GetString());

        Assert.Contains(key, await FlagsAsync(client));
    }

    [Fact]
    public async Task The_demo_flag_ships_off()
    {
        var demo = await api.WithDbAsync(db => db.FeatureFlags.AsNoTracking().SingleAsync(f => f.Key == FeatureFlagRules.DemoKey, Ct));
        Assert.Equal(FeatureFlagState.Off, demo.State);
    }
}
