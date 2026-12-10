using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Saas.Api.Infrastructure;

/// <summary>
/// Security pass: a generous per-IP limit on anonymous public reads (store pages, listings, the course catalogue, booking availability,
/// school pages), so scraping is throttled. The web apps' own server-side renders reach the API through the public proxy too, so every
/// visitor of a web app shares that app's IP: a render that carries the shared secret in <see cref="Header"/> (the web container's
/// INTERNAL_RENDER_KEY, the API's InternalRender:Key) is not limited. The secret comes from configuration only, is compared in constant
/// time, and with no secret configured nothing is exempt.
/// </summary>
public sealed class PublicReadLimits
{
    public const string Header = "X-Internal-Render";

    private readonly byte[]? key;
    private readonly int perMinute;

    public PublicReadLimits(IConfiguration config)
    {
        var secret = config["InternalRender:Key"];
        key = string.IsNullOrWhiteSpace(secret) ? null : SHA256.HashData(Encoding.UTF8.GetBytes(secret.Trim()));
        perMinute = config.GetValue("RateLimits:PublicReadsPerMinute", 120);
    }

    /// <summary>True when the request carries the configured internal-render secret (never when none is configured).</summary>
    public bool IsInternalRender(HttpContext c)
    {
        if (key is null || !c.Request.Headers.TryGetValue(Header, out var values) || values.Count != 1 || string.IsNullOrEmpty(values[0])) return false;
        // Both sides hashed to a fixed length first, so the comparison takes the same time whatever was sent.
        return CryptographicOperations.FixedTimeEquals(key, SHA256.HashData(Encoding.UTF8.GetBytes(values[0]!.Trim())));
    }

    /// <summary>The anonymous public read routes the global limit covers.</summary>
    public static bool IsPublicRead(PathString path)
    {
        var p = path.Value ?? "";
        return p.StartsWith("/api/public/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/listings", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/catalog", StringComparison.OrdinalIgnoreCase)
            || (p.StartsWith("/api/school/", StringComparison.OrdinalIgnoreCase) && p.EndsWith("/public", StringComparison.OrdinalIgnoreCase))
            || p.EndsWith("/availability", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The global limiter: anonymous public reads, per client IP; everything else (and internal renders) unlimited here.</summary>
    public RateLimitPartition<string> Partition(HttpContext c)
    {
        if (!IsPublicRead(c.Request.Path) || c.User.Identity?.IsAuthenticated == true || IsInternalRender(c))
            return RateLimitPartition.GetNoLimiter("unlimited");
        return RateLimitPartition.GetFixedWindowLimiter($"public-read:{c.Connection.RemoteIpAddress}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) });
    }
}
