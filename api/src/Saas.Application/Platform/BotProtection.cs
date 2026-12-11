using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

public static class BotProtectionRules
{
    public const int MaxKey = 200;
}

/// <summary>The console's view: the secret itself never leaves the server, only whether one is stored.</summary>
public sealed record BotProtectionAdminDto(bool Enabled, string? SiteKey, bool SecretConfigured, DateTimeOffset? UpdatedAt, string? UpdatedByName);

/// <summary>A null or empty <see cref="SecretKey"/> keeps the stored secret.</summary>
public sealed record SaveBotProtectionRequest(bool Enabled, string? SiteKey, string? SecretKey);

/// <summary>What the web apps need to know: whether to render the widget, and with which site key.</summary>
public sealed record PublicBotProtectionDto(bool Enabled, string? SiteKey);

/// <summary>The settings as the bot check uses them. <see cref="Enabled"/> only when switched on with both keys present.</summary>
public sealed record BotProtectionSnapshot(bool Enabled, string? SiteKey, string? Secret)
{
    public static readonly BotProtectionSnapshot Off = new(false, null, null);
}

/// <summary>The settings row, kept <see cref="Ttl"/> per server (every protected request reads it). A save drops it on the saving server.</summary>
public sealed class BotProtectionCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly Lock gate = new();
    private BotProtectionSnapshot? value;
    private long expiresAt;
    private long version;

    public (BotProtectionSnapshot? Value, long Version) Get()
    {
        lock (gate)
            return (value is not null && Environment.TickCount64 < expiresAt ? value : null, version);
    }

    public void Set(BotProtectionSnapshot snapshot, long readVersion)
    {
        lock (gate)
        {
            if (readVersion != version) return;
            value = snapshot;
            expiresAt = Environment.TickCount64 + (long)Ttl.TotalMilliseconds;
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            value = null;
            version++;
        }
    }
}

/// <summary>Reads the bot protection settings (through <see cref="BotProtectionCache"/>), with the secret decrypted for the check.</summary>
public sealed class BotProtectionSettings(IAppDbContext db, BotProtectionCache cache, ISecretProtector secrets)
{
    public async Task<BotProtectionSnapshot> GetAsync(CancellationToken ct)
    {
        var (cached, readVersion) = cache.Get();
        if (cached is not null) return cached;
        var row = await db.PlatformBotProtectionSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == PlatformBotProtectionSettings.SingletonId, ct);
        var snapshot = BotProtectionSnapshot.Off;
        if (row is not null)
        {
            var secret = Unprotect(row.SecretKeyProtected);
            snapshot = new BotProtectionSnapshot(row.Enabled && !string.IsNullOrEmpty(row.SiteKey) && secret is not null, row.SiteKey, secret);
        }
        cache.Set(snapshot, readVersion);
        return snapshot;
    }

    public async Task<PublicBotProtectionDto> PublicAsync(CancellationToken ct)
    {
        var s = await GetAsync(ct);
        return new PublicBotProtectionDto(s.Enabled, s.Enabled ? s.SiteKey : null);
    }

    /// <summary>A secret that no longer decrypts (data-protection keys lost) counts as not set, so the check switches itself off.</summary>
    private string? Unprotect(string? protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return null;
        try
        {
            return secrets.Unprotect(protectedText);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// The admin console's "Bot protection": the Turnstile site key, the secret key (write-only) and the on/off switch. Super admins only;
/// every save is audit-logged without the secret (only whether one was set or replaced).
/// </summary>
public sealed class PlatformBotProtectionService(IAppDbContext db, ISecretProtector secrets, BotProtectionCache cache, PlatformAudit audit,
    TimeProvider clock)
{
    public async Task<BotProtectionAdminDto> GetAsync(CancellationToken ct)
    {
        var row = await db.PlatformBotProtectionSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == PlatformBotProtectionSettings.SingletonId, ct);
        if (row is null) return new BotProtectionAdminDto(false, null, false, null, null);
        var by = row.UpdatedByUserId is { } id ? await db.Users.Where(u => u.Id == id).Select(u => u.FullName).FirstOrDefaultAsync(ct) : null;
        return new BotProtectionAdminDto(row.Enabled, row.SiteKey, !string.IsNullOrEmpty(row.SecretKeyProtected), row.UpdatedAt, by);
    }

    public async Task<BotProtectionAdminDto> UpdateAsync(SaveBotProtectionRequest r, CancellationToken ct)
    {
        var siteKey = Key(r.SiteKey, "siteKey", "site key");
        var newSecret = Key(r.SecretKey, "secretKey", "secret key");

        var row = await db.PlatformBotProtectionSettings.FirstOrDefaultAsync(s => s.Id == PlatformBotProtectionSettings.SingletonId, ct);
        if (row is null)
        {
            row = new PlatformBotProtectionSettings();
            db.PlatformBotProtectionSettings.Add(row);
        }
        if (r.Enabled && siteKey is null)
            throw BadRequestException.Field("siteKey", "Enter the site key before switching the check on.");
        if (r.Enabled && newSecret is null && string.IsNullOrEmpty(row.SecretKeyProtected))
            throw BadRequestException.Field("secretKey", "Enter the secret key before switching the check on.");

        var before = Snapshot(row, secretReplaced: false);
        row.Enabled = r.Enabled;
        row.SiteKey = siteKey;
        if (newSecret is not null) row.SecretKeyProtected = secrets.Protect(newSecret);
        row.UpdatedAt = clock.GetUtcNow();
        row.UpdatedByUserId = audit.ActorId;
        audit.Log("bot_protection.update", nameof(PlatformBotProtectionSettings), PlatformBotProtectionSettings.SingletonId.ToString(),
            before: before, after: Snapshot(row, secretReplaced: newSecret is not null));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
        return await GetAsync(ct);
    }

    private static object Snapshot(PlatformBotProtectionSettings s, bool secretReplaced) => new
    {
        enabled = s.Enabled, siteKey = s.SiteKey, secretConfigured = !string.IsNullOrEmpty(s.SecretKeyProtected), secretReplaced,
    };

    /// <summary>Trimmed; empty = null. Keys are single tokens (no spaces), up to <see cref="BotProtectionRules.MaxKey"/> characters.</summary>
    private static string? Key(string? value, string field, string name)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > BotProtectionRules.MaxKey || v.Any(char.IsWhiteSpace) || v.Any(char.IsControl))
            throw BadRequestException.Field(field, $"Paste the {name} exactly as Cloudflare shows it (one word, up to {BotProtectionRules.MaxKey} characters).");
        return v;
    }
}
