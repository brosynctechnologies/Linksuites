using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Saas.Api.Endpoints;
using Saas.Application.Auth;
using Saas.Application.Common;
using Saas.Application.Orders;
using Saas.Application.Platform;
using Saas.Infrastructure.Schools;

namespace Saas.Api.Infrastructure;

// Cloudflare Turnstile: the admin console's "Bot protection". Off until a super admin saves both keys and switches it on.

/// <summary>When a route asks for the check.</summary>
public enum TurnstileMode
{
    /// <summary>Every request, while the check is on.</summary>
    Always,
    /// <summary>Logins: only after a failed attempt for the same email (or student login) or from the same address in the last 15 minutes.</summary>
    AfterFailedLogin,
    /// <summary>OrderLink order placement: skipped for a request whose Origin is the store's own live custom domain (a widget registered
    /// for LinkSuite's hosts can't run there); the public-write rate limit still applies.</summary>
    ExceptOwnCustomDomain,
}

/// <summary>Endpoint metadata: this route runs the bot check (<see cref="TurnstileExtensions.RequireTurnstile"/>).</summary>
public sealed record TurnstileMetadata(TurnstileMode Mode);

public sealed class BotCheckFailedException() : AppException(Message, 400, "bot_check_failed")
{
    public new const string Message = "Please complete the check and try again.";
}

public sealed record TurnstileResult(bool Success, string? Hostname, bool Unreachable, string? Problem);

/// <summary>Cloudflare's siteverify. A typed client, so tests fake Cloudflare at the HTTP level. Never caches: a token is single-use.</summary>
public sealed class TurnstileClient(HttpClient http)
{
    public const string VerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private sealed record Answer(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("hostname")] string? Hostname,
        [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);

    public async Task<TurnstileResult> VerifyAsync(string secret, string token, string? remoteIp, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Timeout);
        var form = new Dictionary<string, string> { ["secret"] = secret, ["response"] = token };
        if (!string.IsNullOrEmpty(remoteIp)) form["remoteip"] = remoteIp;
        try
        {
            using var response = await http.PostAsync(VerifyUrl, new FormUrlEncodedContent(form), budget.Token);
            if (!response.IsSuccessStatusCode) return new TurnstileResult(false, null, true, $"HTTP {(int)response.StatusCode}");
            var answer = await response.Content.ReadFromJsonAsync<Answer>(budget.Token);
            return new TurnstileResult(answer?.Success == true, answer?.Hostname, false,
                answer?.ErrorCodes is { Length: > 0 } codes ? string.Join(",", codes) : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TurnstileResult(false, null, true, "timed out");
        }
        catch (HttpRequestException e)
        {
            return new TurnstileResult(false, null, true, e.Message);
        }
        catch (JsonException)
        {
            return new TurnstileResult(false, null, true, "unreadable answer");
        }
    }
}

/// <summary>
/// The hostnames a token may have been issued on: <c>App:PublicHosts</c> (each also covers its subdomains, so "linksuite.brosync.ng" covers
/// every product's site), else the hosts of the web app URLs in <see cref="AppUrls"/>.
/// </summary>
public sealed class TurnstileHosts
{
    private readonly string[] hosts;

    public TurnstileHosts(IConfiguration config, AppUrls urls)
    {
        var configured = config.GetSection("App:PublicHosts").Get<string[]>()?.Select(h => h.Trim().TrimStart('.').ToLowerInvariant())
            .Where(h => h.Length > 0).ToArray();
        hosts = configured is { Length: > 0 }
            ? configured
            : new[] { urls.WebBaseUrl }.Concat(urls.ProductWebUrls?.Values ?? [])
                .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : null)
                .OfType<string>().Distinct().ToArray();
    }

    public IReadOnlyList<string> Hosts => hosts;

    public bool Allows(string? hostname)
    {
        if (string.IsNullOrWhiteSpace(hostname)) return false;
        var h = hostname.Trim().TrimEnd('.').ToLowerInvariant();
        return hosts.Any(allowed => h == allowed || h.EndsWith("." + allowed, StringComparison.Ordinal));
    }
}

/// <summary>Failed logins of the last 15 minutes, per email (or student login) and per address, on this server.</summary>
public sealed class LoginFailures(TimeProvider clock) : IDisposable
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 200_000 });

    public bool Any(IEnumerable<string> keys) => keys.Any(k => cache.TryGetValue(k, out DateTimeOffset at) && clock.GetUtcNow() - at < Window);

    public void Record(IEnumerable<string> keys)
    {
        foreach (var k in keys)
            cache.Set(k, clock.GetUtcNow(), new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Window, Size = 1 });
    }

    public void Dispose() => cache.Dispose();
}

/// <summary>The check itself (see <see cref="TurnstileMode"/>). Reads <c>X-Turnstile-Token</c>, else the body's <c>turnstileToken</c>.</summary>
public sealed class TurnstileFilter(TurnstileMode mode) : IEndpointFilter
{
    public const string Header = "X-Turnstile-Token";
    public const string BodyField = "turnstileToken";
    /// <summary>Cloudflare's tokens are at most 2048 characters.</summary>
    public const int MaxToken = 2048;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var services = http.RequestServices;
        var settings = await services.GetRequiredService<BotProtectionSettings>().GetAsync(http.RequestAborted);
        if (!settings.Enabled) return await next(ctx);

        if (mode == TurnstileMode.ExceptOwnCustomDomain && await FromOwnCustomDomainAsync(http)) return await next(ctx);

        if (mode != TurnstileMode.AfterFailedLogin)
        {
            await VerifyAsync(http, settings.Secret!);
            return await next(ctx);
        }

        var failures = services.GetRequiredService<LoginFailures>();
        var keys = LoginKeys(ctx);
        if (failures.Any(keys)) await VerifyAsync(http, settings.Secret!);
        try
        {
            return await next(ctx);
        }
        catch (BadRequestException e) when (e.Code == "bad_request")
        {
            // Wrong password, unknown email or locked out: from now on this email and this address need the check. The client renders
            // the widget when it sees botCheckRequired.
            failures.Record(keys);
            var extensions = new Dictionary<string, object?>(e.Extensions ?? new Dictionary<string, object?>()) { ["botCheckRequired"] = true };
            throw new BadRequestException(e.Message, e.Errors) { Extensions = extensions };
        }
    }

    private static List<string> LoginKeys(EndpointFilterInvocationContext ctx)
    {
        var keys = new List<string>();
        foreach (var argument in ctx.Arguments)
        {
            if (argument is LoginRequest login && !string.IsNullOrWhiteSpace(login.Email))
                keys.Add("email:" + login.Email.Trim().ToLowerInvariant());
            else if (argument is StudentLoginRequest student && !string.IsNullOrWhiteSpace(student.AdmissionNo))
                keys.Add($"student:{ctx.HttpContext.Request.RouteValues["slug"]}:{student.AdmissionNo.Trim().ToLowerInvariant()}");
        }
        if (ctx.HttpContext.Connection.RemoteIpAddress is { } ip) keys.Add("ip:" + ip);
        return keys;
    }

    private static async Task<bool> FromOwnCustomDomainAsync(HttpContext http)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort || uri.AbsolutePath != "/")
            return false;
        var slug = await http.RequestServices.GetRequiredService<CustomDomainCache>().SlugForAsync(uri.Host, http.RequestAborted);
        return slug is not null && string.Equals(slug, http.Request.RouteValues["slug"] as string, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task VerifyAsync(HttpContext http, string secret)
    {
        var token = await TokenAsync(http);
        if (string.IsNullOrEmpty(token) || token.Length > MaxToken) throw new BotCheckFailedException();
        var services = http.RequestServices;
        var ip = http.Connection.RemoteIpAddress?.ToString();
        var result = await services.GetRequiredService<TurnstileClient>().VerifyAsync(secret, token, ip, http.RequestAborted);
        if (result.Unreachable)
        {
            // Fail open: an outage at Cloudflare must never lock people out. The rate limits still apply.
            services.GetRequiredService<ILogger<TurnstileFilter>>().LogWarning(
                "Turnstile siteverify could not be reached ({Problem}); allowing {Method} {Path} without the bot check.",
                result.Problem, http.Request.Method, http.Request.Path.Value);
            return;
        }
        if (!result.Success || !services.GetRequiredService<TurnstileHosts>().Allows(result.Hostname))
            throw new BotCheckFailedException();
    }

    private static async Task<string?> TokenAsync(HttpContext http)
    {
        var header = http.Request.Headers[Header].ToString().Trim();
        if (header.Length > 0) return header;
        // The body was buffered by TurnstileBodyBuffering, so it can be read again after binding.
        var request = http.Request;
        if (!request.Body.CanSeek || request.HasFormContentType || request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true
            || request.Body.Length is 0 or > 256 * 1024)
            return null;
        request.Body.Position = 0;
        try
        {
            using var doc = await JsonDocument.ParseAsync(request.Body, cancellationToken: http.RequestAborted);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (string.Equals(p.Name, BodyField, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString()?.Trim();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            request.Body.Position = 0;
        }
    }
}

/// <summary>Lets the check read a <c>turnstileToken</c> body field after model binding (only on protected routes without the header).</summary>
public sealed class TurnstileBodyBuffering(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<TurnstileMetadata>() is not null
            && !context.Request.Headers.ContainsKey(TurnstileFilter.Header))
            context.Request.EnableBuffering();
        return next(context);
    }
}

public static class TurnstileExtensions
{
    /// <summary>Runs the Cloudflare Turnstile bot check on this route while it is switched on (admin console, Bot protection).</summary>
    public static RouteHandlerBuilder RequireTurnstile(this RouteHandlerBuilder builder, TurnstileMode mode = TurnstileMode.Always) =>
        builder.WithMetadata(new TurnstileMetadata(mode)).AddEndpointFilter(new TurnstileFilter(mode));

    public static IServiceCollection AddTurnstile(this IServiceCollection services)
    {
        services.AddHttpClient<TurnstileClient>(c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddSingleton<TurnstileHosts>();
        services.AddSingleton<LoginFailures>();
        return services;
    }

    /// <summary>The public config the web apps read, and the super admin's settings.</summary>
    public static void MapBotProtectionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/public/bot-protection", async (HttpContext http, BotProtectionSettings s, CancellationToken ct) =>
        {
            var dto = await s.PublicAsync(ct);
            http.Response.Headers.CacheControl = "public, max-age=300";
            return dto;
        }).RequireRateLimiting(RateLimits.Preview).WithTags("Bot protection");

        var settings = app.MapGroup("/api/platform/settings").WithTags("Platform")
            .RequireAuthorization(Policies.PlatformSession, Policies.PlatformAdmin, Policies.PlatformSuper).RequireRateLimiting(RateLimits.Admin);
        settings.MapGet("/bot-protection", (PlatformBotProtectionService s, CancellationToken ct) => s.GetAsync(ct));
        settings.MapPut("/bot-protection", (SaveBotProtectionRequest r, PlatformBotProtectionService s, CancellationToken ct) => s.UpdateAsync(r, ct));
    }
}
