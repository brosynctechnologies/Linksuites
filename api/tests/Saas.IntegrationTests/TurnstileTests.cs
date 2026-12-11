using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Saas.Application.Billing;
using Saas.Application.Orders;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// The security tests get their own API and database (a third <see cref="ApiFixture"/>): they switch the platform-wide bot check on and off
/// and create database roles, which must never meet the main suite. Like the demo collection, it runs alone.
/// </summary>
[CollectionDefinition(nameof(SecurityCollection), DisableParallelization = true)]
public sealed class SecurityCollection : ICollectionFixture<ApiFixture>;

/// <summary>Stands in for Cloudflare's siteverify endpoint, shared by every host of the fixture.</summary>
public sealed class FakeTurnstile : HttpMessageHandler
{
    /// <summary>A token Cloudflare accepts, issued on one of LinkSuite's hosts (the tests' AppUrls are on localhost).</summary>
    public const string Pass = "pass-token";
    /// <summary>A token Cloudflare accepts but that was issued for a widget on someone else's site.</summary>
    public const string WrongHost = "wrong-host-token";

    public ConcurrentQueue<Dictionary<string, string>> Calls { get; } = new();
    /// <summary>Cloudflare can't be reached (the call throws as a network failure would).</summary>
    public bool Down { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1].Replace('+', ' ') : ""));
        form["_url"] = request.RequestUri!.ToString();
        Calls.Enqueue(form);
        if (Down) throw new HttpRequestException("No route to host");
        var token = form.GetValueOrDefault("response");
        object body = token switch
        {
            Pass => new { success = true, hostname = "localhost", challenge_ts = DateTimeOffset.UtcNow },
            WrongHost => new { success = true, hostname = "evil.example", challenge_ts = DateTimeOffset.UtcNow },
            _ => new { success = false, hostname = "", error_codes = new[] { "invalid-input-response" } },
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }
}

/// <summary>Keeps every log line written on a host, so a test can see a warning.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, string Category, string Message)> Lines { get; } = new();
    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
    public void Dispose() { }

    private sealed class Logger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Lines.Enqueue((logLevel, category, formatter(state, exception)));
    }
}

[Collection(nameof(SecurityCollection))]
public sealed class TurnstileTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Secret = "0x4AAAAAAA-test-secret-never-shown";
    private const string SiteKey = "0x4AAAAAAA-site-key";
    private const string Settings = "/api/platform/settings/bot-protection";

    private static int ipCounter;
    /// <summary>A client with its own address (the API trusts X-Forwarded-For), so failed logins of one test never flag another's.</summary>
    private HttpClient Client(string? token = null, string? origin = null)
    {
        var c = api.CreateClient();
        c.DefaultRequestHeaders.Add("X-Forwarded-For", $"203.0.113.{Interlocked.Increment(ref ipCounter) % 250 + 1}");
        if (token is not null) c.DefaultRequestHeaders.Add("X-Turnstile-Token", token);
        if (origin is not null) c.DefaultRequestHeaders.Add("Origin", origin);
        return c;
    }

    private HttpClient? super;
    private async Task<HttpClient> SuperAsync() => super ??= (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin)).Client;

    private async Task EnableAsync(bool on = true)
    {
        var r = await (await SuperAsync()).PutAsJsonAsync(Settings, new { enabled = on, siteKey = SiteKey, secretKey = Secret }, Ct);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync(Ct));
    }

    private Task DisableAsync() => EnableAsync(false);

    private async Task WithProtectionAsync(Func<Task> test)
    {
        await EnableAsync();
        try { await test(); }
        finally
        {
            await DisableAsync();
            api.Turnstile.Down = false;
        }
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static async Task AssertBotCheckFailed(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{(int)r.StatusCode}: {text}");
        var problem = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("bot_check_failed", problem.GetProperty("code").GetString());
        Assert.Equal("Please complete the check and try again.", problem.GetProperty("detail").GetString());
    }

    private static string Email(string name) => $"{name}-{Guid.NewGuid():N}@example.com";

    private static object BusinessSignup(string email) => new
    {
        fullName = "Bot Check", email, password = "orchid-lantern-73", country = "NG", product = "invoices", businessName = "Bot Check Studio",
    };

    private static object DemoRequest() => new { schoolName = "Bot Check School", contactName = "Ada", email = Email("demo"), phone = "08031234567", students = 200 };

    [Fact]
    public async Task Switched_off_every_form_works_without_a_token_and_cloudflare_is_never_called()
    {
        await DisableAsync();
        var before = api.Turnstile.Calls.Count;

        var config = await Json(await Client().GetAsync("/api/public/bot-protection", Ct));
        Assert.False(config.GetProperty("enabled").GetBoolean());

        await Json(await Client().PostAsJsonAsync("/api/auth/signup", BusinessSignup(Email("off")), Ct));
        await Json(await Client().PostAsJsonAsync("/api/auth/learner/signup", new { fullName = "Learner", email = Email("off-learner"), password = "orchid-lantern-73" }, Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await Client().PostAsJsonAsync("/api/auth/otp/request", new { email = Email("off-otp") }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client().PostAsJsonAsync("/api/auth/password/forgot", new { email = Email("off-forgot") }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Client().PostAsJsonAsync("/api/school-demo-requests", DemoRequest(), Ct)).StatusCode);
        Assert.Equal(before, api.Turnstile.Calls.Count);
    }

    [Fact]
    public async Task Switched_on_a_valid_token_passes_and_is_checked_with_the_secret()
    {
        await WithProtectionAsync(async () =>
        {
            var config = await Json(await Client().GetAsync("/api/public/bot-protection", Ct));
            Assert.True(config.GetProperty("enabled").GetBoolean());
            Assert.Equal(SiteKey, config.GetProperty("siteKey").GetString());

            var before = api.Turnstile.Calls.Count;
            var pending = await Json(await Client(FakeTurnstile.Pass).PostAsJsonAsync("/api/auth/signup", BusinessSignup(Email("on")), Ct));
            Assert.True(pending.GetProperty("confirmationRequired").GetBoolean());
            Assert.Equal(HttpStatusCode.Accepted, (await Client(FakeTurnstile.Pass).PostAsJsonAsync("/api/school-demo-requests", DemoRequest(), Ct)).StatusCode);

            var call = api.Turnstile.Calls.Skip(before).First();
            Assert.Equal("https://challenges.cloudflare.com/turnstile/v0/siteverify", call["_url"]);
            Assert.Equal(Secret, call["secret"]);
            Assert.Equal(FakeTurnstile.Pass, call["response"]);
            Assert.StartsWith("203.0.113.", call["remoteip"]);

            // The token may come in the body instead of the header.
            Assert.Equal(HttpStatusCode.NoContent,
                (await Client().PostAsJsonAsync("/api/auth/otp/request", new { email = Email("body"), turnstileToken = FakeTurnstile.Pass }, Ct)).StatusCode);
        });
    }

    [Fact]
    public async Task Switched_on_a_missing_or_rejected_token_is_refused_with_bot_check_failed()
    {
        await WithProtectionAsync(async () =>
        {
            foreach (var token in new string?[] { null, "forged-token" })
            {
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/auth/signup", BusinessSignup(Email("refused")), Ct));
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/auth/learner/signup",
                    new { fullName = "Learner", email = Email("refused-learner"), password = "orchid-lantern-73" }, Ct));
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/auth/parent/signup",
                    new { fullName = "Parent", email = Email("refused-parent"), password = "orchid-lantern-73" }, Ct));
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/auth/otp/request", new { email = Email("refused-otp") }, Ct));
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/auth/password/forgot", new { email = Email("refused-forgot") }, Ct));
                await AssertBotCheckFailed(await Client(token).PostAsJsonAsync("/api/school-demo-requests", DemoRequest(), Ct));
            }
            // Nothing was sent: no code email for the refused addresses.
            Assert.False(await api.WithDbAsync(db => db.Notifications.AnyAsync(n => n.Recipient.StartsWith("refused-otp-"), Ct)));
        });
    }

    [Fact]
    public async Task A_token_issued_on_another_site_is_refused()
    {
        await WithProtectionAsync(async () =>
            await AssertBotCheckFailed(await Client(FakeTurnstile.WrongHost).PostAsJsonAsync("/api/auth/signup", BusinessSignup(Email("host")), Ct)));
    }

    [Fact]
    public async Task When_cloudflare_cannot_be_reached_the_request_is_allowed_and_a_warning_is_logged()
    {
        var logs = new CapturingLoggerProvider();
        // The API logs through Serilog, so the filter's logger is replaced to see the warning.
        var host = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILogger<Saas.Api.Infrastructure.TurnstileFilter>>(
            new Logger<Saas.Api.Infrastructure.TurnstileFilter>(new LoggerFactory([logs])))));
        await WithProtectionAsync(async () =>
        {
            api.Turnstile.Down = true;
            var client = host.CreateClient();
            client.DefaultRequestHeaders.Add("X-Turnstile-Token", "any-token");
            await Json(await client.PostAsJsonAsync("/api/auth/signup", BusinessSignup(Email("down")), Ct));
            Assert.Contains(logs.Lines, l => l.Level == LogLevel.Warning && l.Message.Contains("Turnstile", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public async Task Login_needs_the_check_only_after_a_failed_attempt()
    {
        var email = Email("login");
        await api.SignupInvoicesAsync("Login", email); // made while the check is off
        await WithProtectionAsync(async () =>
        {
            // A first attempt (right password, no token) just works.
            await Json(await Client().PostAsJsonAsync("/api/auth/login", new { email, password = "orchid-lantern-73" }, Ct));

            var browser = Client();
            var failed = await browser.PostAsJsonAsync("/api/auth/login", new { email, password = "wrong-password" }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
            var problem = JsonSerializer.Deserialize<JsonElement>(await failed.Content.ReadAsStringAsync(Ct));
            Assert.True(problem.GetProperty("botCheckRequired").GetBoolean());
            Assert.NotEqual("bot_check_failed", problem.GetProperty("code").GetString());

            // Now this email needs the check, from any address, and so does that address for any email.
            await AssertBotCheckFailed(await Client().PostAsJsonAsync("/api/auth/login", new { email, password = "orchid-lantern-73" }, Ct));
            var addressRetry = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = Email("other"), password = "x-password" }) };
            addressRetry.Headers.Add("X-Forwarded-For", browser.DefaultRequestHeaders.GetValues("X-Forwarded-For").Single());
            await AssertBotCheckFailed(await api.CreateClient().SendAsync(addressRetry, Ct));

            await Json(await Client(FakeTurnstile.Pass).PostAsJsonAsync("/api/auth/login", new { email, password = "orchid-lantern-73" }, Ct));

            // Customer logins behave the same.
            var learner = Email("learner-login");
            await DisableAsync();
            (await api.SignUpAsync(api.CreateClient(), "/api/auth/learner/signup", new { fullName = "Learner", email = learner, password = "orchid-lantern-73" }, Ct)).EnsureSuccessStatusCode();
            await EnableAsync();
            var bad = await Client().PostAsJsonAsync("/api/auth/learner/login", new { email = learner, password = "nope-nope" }, Ct);
            Assert.True(JsonSerializer.Deserialize<JsonElement>(await bad.Content.ReadAsStringAsync(Ct)).GetProperty("botCheckRequired").GetBoolean());
            await AssertBotCheckFailed(await Client().PostAsJsonAsync("/api/auth/learner/login", new { email = learner, password = "orchid-lantern-73" }, Ct));
            await Json(await Client(FakeTurnstile.Pass).PostAsJsonAsync("/api/auth/learner/login", new { email = learner, password = "orchid-lantern-73" }, Ct));
        });
    }

    [Fact]
    public async Task Order_placement_from_a_live_custom_domain_skips_the_check_but_not_from_anywhere_else()
    {
        await DisableAsync();
        var (seller, auth) = await api.SignupAsync("TurnstileShop");
        var tenantId = auth.GetProperty("tenant").GetProperty("id").GetGuid();
        var slug = auth.GetProperty("tenant").GetProperty("slug").GetString()!;
        await api.MakeProAsync(tenantId, Products.WhatsAppOrders);
        var rice = await Json(await seller.PostAsJsonAsync("/api/products", new { name = "Rice", priceMinor = 300_000, inStock = true, isActive = true }, Ct));
        var domain = $"shop-{Guid.NewGuid():N}"[..20] + ".example.com";
        await api.WithDbAsync(db => db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.CustomDomain, domain).SetProperty(t => t.CustomDomainStatus, CustomDomainStatus.Live), Ct));
        api.Services.GetRequiredService<CustomDomainCache>().Invalidate();

        object Order() => new
        {
            items = new[] { new { productId = rice.GetProperty("id").GetGuid(), quantity = 1 } },
            fulfilment = "Pickup", customerName = "Bola", phone = "0803 000 0000",
        };

        await WithProtectionAsync(async () =>
        {
            await Json(await Client(origin: $"https://{domain}").PostAsJsonAsync($"/api/public/stores/{slug}/orders", Order(), Ct));
            await AssertBotCheckFailed(await Client().PostAsJsonAsync($"/api/public/stores/{slug}/orders", Order(), Ct));
            await AssertBotCheckFailed(await Client(origin: "https://not-a-store.example.com").PostAsJsonAsync($"/api/public/stores/{slug}/orders", Order(), Ct));
            await Json(await Client(FakeTurnstile.Pass).PostAsJsonAsync($"/api/public/stores/{slug}/orders", Order(), Ct));

            // The custom domain only skips the check for its own store.
            var (_, otherAuth) = await SignupWhileOffAsync();
            var otherSlug = otherAuth.GetProperty("tenant").GetProperty("slug").GetString()!;
            await AssertBotCheckFailed(await Client(origin: $"https://{domain}").PostAsJsonAsync($"/api/public/stores/{otherSlug}/orders", Order(), Ct));
        });
    }

    private async Task<(HttpClient, JsonElement)> SignupWhileOffAsync()
    {
        await DisableAsync();
        try { return await api.SignupAsync("OtherShop"); }
        finally { await EnableAsync(); }
    }

    [Fact]
    public async Task The_secret_is_stored_encrypted_and_never_returned()
    {
        var superClient = await SuperAsync();
        await WithProtectionAsync(async () =>
        {
            var get = await superClient.GetAsync(Settings, Ct);
            var text = await get.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(Secret, text);
            var dto = JsonSerializer.Deserialize<JsonElement>(text);
            Assert.True(dto.GetProperty("secretConfigured").GetBoolean());
            Assert.Equal(SiteKey, dto.GetProperty("siteKey").GetString());
            Assert.False(dto.TryGetProperty("secretKey", out _));

            // Saving without a new secret keeps the stored one.
            var kept = await superClient.PutAsJsonAsync(Settings, new { enabled = true, siteKey = SiteKey, secretKey = (string?)null }, Ct);
            var keptText = await kept.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(Secret, keptText);
            Assert.True(JsonSerializer.Deserialize<JsonElement>(keptText).GetProperty("secretConfigured").GetBoolean());

            Assert.DoesNotContain(Secret, await (await Client().GetAsync("/api/public/bot-protection", Ct)).Content.ReadAsStringAsync(Ct));
            Assert.DoesNotContain(Secret, await (await superClient.GetAsync("/api/platform/audit?action=bot_protection", Ct)).Content.ReadAsStringAsync(Ct));

            var row = await api.WithDbAsync(db => db.PlatformBotProtectionSettings.AsNoTracking().SingleAsync(Ct));
            Assert.NotNull(row.SecretKeyProtected);
            Assert.DoesNotContain(Secret, row.SecretKeyProtected);
            var audits = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.Action == "bot_protection.update").Select(a => new { a.BeforeJson, a.AfterJson }).ToListAsync(Ct));
            Assert.NotEmpty(audits);
            Assert.All(audits, a => Assert.DoesNotContain(Secret, a.BeforeJson + a.AfterJson));
        });
    }

    [Fact]
    public async Task Only_a_super_admin_changes_the_settings_and_switching_on_needs_both_keys()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync(Settings, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.PutAsJsonAsync(Settings, new { enabled = false, siteKey = SiteKey, secretKey = Secret }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync(Settings, Ct)).StatusCode);

        var superClient = await SuperAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await superClient.PutAsJsonAsync(Settings, new { enabled = true, siteKey = "", secretKey = Secret }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await superClient.PutAsJsonAsync(Settings, new { enabled = false, siteKey = "has spaces in it", secretKey = (string?)null }, Ct)).StatusCode);
    }

    [Fact]
    public void Every_public_form_route_carries_the_check()
    {
        var protectedRoutes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Saas.Api.Infrastructure.TurnstileMetadata>() is not null)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .ToHashSet();
        string[] expected =
        [
            "/api/auth/signup", "/api/auth/learner/signup", "/api/auth/parent/signup", "/api/auth/patient/signup", "/api/auth/seeker/signup",
            "/api/auth/login", "/api/auth/learner/login", "/api/auth/parent/login", "/api/auth/patient/login", "/api/auth/seeker/login",
            "/api/school/{slug}/student-login",
            "/api/auth/otp/request", "/api/auth/password/forgot",
            "/api/public/book/{slug}/bookings", "/api/public/bookings/{token}/review", "/api/public/stores/{slug}/orders",
            "/api/listings/{id:guid}/report", "/api/listings/{id:guid}/enquiries", "/api/projects/{id:guid}/enquiries",
            "/api/school-demo-requests",
        ];
        Assert.All(expected, route => Assert.Contains(route, protectedRoutes));
    }
}
