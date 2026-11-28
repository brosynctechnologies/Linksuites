using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;

namespace Saas.Application.Platform;

public static partial class FeatureFlagRules
{
    public const int MaxKey = 60;
    public const int MaxDescription = 300;
    public const int MaxBusinesses = 500;
    /// <summary>The demo flag the apps' flag helpers are documented with; seeded off. No feature reads it.</summary>
    public const string DemoKey = "demo";

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,59}$")]
    public static partial Regex KeyPattern();

    /// <summary>
    /// The business's bucket for a flag, 0-99: the first four bytes of SHA-256("{key}:{tenantId}"). Stable across processes and restarts;
    /// salted with the key, so each flag's percentage picks its own share of businesses. On when the bucket is below the percentage.
    /// </summary>
    public static int Bucket(string key, Guid tenantId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{key}:{tenantId:D}"));
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % 100);
    }

    public static bool IsOn(FeatureFlagSnapshot flag, Guid tenantId) => flag.State switch
    {
        FeatureFlagState.All => true,
        FeatureFlagState.Percentage => Bucket(flag.Key, tenantId) < flag.Percentage,
        FeatureFlagState.Named => flag.BusinessIds.Contains(tenantId),
        _ => false,
    };
}

/// <summary>A flag as the flags service evaluates it.</summary>
public sealed record FeatureFlagSnapshot(string Key, FeatureFlagState State, int Percentage, IReadOnlySet<Guid> BusinessIds);

/// <summary>
/// Whether a feature flag is on for a business. Backed by the platform flags table through <see cref="FeatureFlagCache"/>: a save in the
/// admin console takes effect on this server at once and on any other within <see cref="FeatureFlagCache.Ttl"/>. An unknown flag is off.
/// </summary>
public interface IFeatureFlags
{
    Task<bool> IsEnabledAsync(string key, Guid tenantId, CancellationToken ct);

    /// <summary>The keys of the flags on for <paramref name="tenantId"/>, sorted.</summary>
    Task<IReadOnlyList<string>> EnabledForAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>
/// Keeps every flag for <see cref="Ttl"/> per API process. <see cref="Invalidate"/> drops it at once; a read that started before an
/// invalidation never stores its (possibly old) answer.
/// </summary>
public sealed class FeatureFlagCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly Lock gate = new();
    private IReadOnlyDictionary<string, FeatureFlagSnapshot>? value;
    private long expiresAt;
    private long version;

    public (IReadOnlyDictionary<string, FeatureFlagSnapshot>? Value, long Version) Get()
    {
        lock (gate)
            return (value is not null && Environment.TickCount64 < expiresAt ? value : null, version);
    }

    public void Set(IReadOnlyDictionary<string, FeatureFlagSnapshot> flags, long readVersion)
    {
        lock (gate)
        {
            if (readVersion != version) return;
            value = flags;
            expiresAt = Environment.TickCount64 + (long)Ttl.TotalMilliseconds;
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            version++;
            value = null;
        }
    }
}

public sealed class FeatureFlags(IAppDbContext db, FeatureFlagCache cache) : IFeatureFlags
{
    private async Task<IReadOnlyDictionary<string, FeatureFlagSnapshot>> AllAsync(CancellationToken ct)
    {
        var (cached, version) = cache.Get();
        if (cached is not null) return cached;
        var rows = await db.FeatureFlags.AsNoTracking().ToListAsync(ct);
        var all = rows.ToDictionary(f => f.Key, f => new FeatureFlagSnapshot(f.Key, f.State, f.Percentage, f.BusinessIds.ToHashSet()));
        cache.Set(all, version);
        return all;
    }

    public async Task<bool> IsEnabledAsync(string key, Guid tenantId, CancellationToken ct) =>
        (await AllAsync(ct)).TryGetValue(key, out var flag) && FeatureFlagRules.IsOn(flag, tenantId);

    public async Task<IReadOnlyList<string>> EnabledForAsync(Guid tenantId, CancellationToken ct) =>
        (await AllAsync(ct)).Values.Where(f => FeatureFlagRules.IsOn(f, tenantId)).Select(f => f.Key).Order(StringComparer.Ordinal).ToList();
}

/// <summary>What <c>GET /api/me/flags</c> answers: only the flags on for the business, so flags that are off aren't shown to anyone.</summary>
public sealed record MyFlagsDto(IReadOnlyList<string> Flags);

/// <summary>The current business's flags for the apps; no business (a learner, a parent) has none.</summary>
public sealed class MyFlagsService(IFeatureFlags flags, ITenantContext tenant)
{
    public async Task<MyFlagsDto> GetAsync(CancellationToken ct) =>
        new(tenant.TenantId is { } id ? await flags.EnabledForAsync(id, ct) : []);
}

// The admin console

public sealed record FlagBusinessDto(Guid Id, string Name, string Product);
public sealed record FeatureFlagDto(string Key, string Description, FeatureFlagState State, int Percentage, IReadOnlyList<FlagBusinessDto> Businesses,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? UpdatedByName);
/// <summary><see cref="Key"/> is used on create only (a flag's key never changes).</summary>
public sealed record SaveFeatureFlagRequest(string? Key, string? Description, FeatureFlagState? State, int? Percentage, List<Guid>? BusinessIds);

/// <summary>
/// Feature flags in the admin console: super admins create, change and delete them, Support reads them. Every change is audited with
/// before and after, and drops this server's flag cache.
/// </summary>
public sealed class PlatformFlagsService(IAppDbContext db, FeatureFlagCache cache, PlatformAudit audit, TimeProvider clock)
{
    public async Task<IReadOnlyList<FeatureFlagDto>> ListAsync(CancellationToken ct)
    {
        var rows = await db.FeatureFlags.AsNoTracking().OrderBy(f => f.Key).ToListAsync(ct);
        return await ToDtosAsync(rows, ct);
    }

    public async Task<FeatureFlagDto> CreateAsync(SaveFeatureFlagRequest r, CancellationToken ct)
    {
        var key = NormalKey(r.Key);
        if (!FeatureFlagRules.KeyPattern().IsMatch(key))
            throw BadRequestException.Field("key", "Use 2-60 lowercase letters, digits, dots and dashes, starting with a letter or digit.");
        if (await db.FeatureFlags.AnyAsync(f => f.Key == key, ct)) throw new ConflictException("A flag with that key already exists.");
        var now = clock.GetUtcNow();
        var flag = new FeatureFlag { Key = key, CreatedAt = now };
        await ApplyAsync(flag, r, now, ct);
        db.FeatureFlags.Add(flag);
        audit.Log("flag.create", nameof(FeatureFlag), key, after: Snapshot(flag));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
        return (await ToDtosAsync([flag], ct))[0];
    }

    /// <summary>Keys are stored trimmed and lowercased; the key in a PUT or DELETE path is read the same way.</summary>
    private static string NormalKey(string? key) => key?.Trim().ToLowerInvariant() ?? "";

    public async Task<FeatureFlagDto> UpdateAsync(string key, SaveFeatureFlagRequest r, CancellationToken ct)
    {
        key = NormalKey(key);
        var flag = await db.FeatureFlags.FirstOrDefaultAsync(f => f.Key == key, ct) ?? throw new NotFoundException("Flag");
        var before = Snapshot(flag);
        await ApplyAsync(flag, r, clock.GetUtcNow(), ct);
        audit.Log("flag.update", nameof(FeatureFlag), key, before: before, after: Snapshot(flag));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
        return (await ToDtosAsync([flag], ct))[0];
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        key = NormalKey(key);
        var flag = await db.FeatureFlags.FirstOrDefaultAsync(f => f.Key == key, ct) ?? throw new NotFoundException("Flag");
        db.FeatureFlags.Remove(flag);
        audit.Log("flag.delete", nameof(FeatureFlag), key, before: Snapshot(flag));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();
    }

    private async Task ApplyAsync(FeatureFlag flag, SaveFeatureFlagRequest r, DateTimeOffset now, CancellationToken ct)
    {
        var description = r.Description?.Trim() ?? "";
        if (description.Length is 0 or > FeatureFlagRules.MaxDescription)
            throw BadRequestException.Field("description", $"Say what the flag turns on (up to {FeatureFlagRules.MaxDescription} characters).");
        var state = r.State ?? throw BadRequestException.Field("state", "Choose off, on for all, a percentage or named businesses.");
        var percentage = 0;
        List<Guid> businesses = [];
        if (state == FeatureFlagState.Percentage)
        {
            percentage = r.Percentage ?? -1;
            if (percentage is < 0 or > 100) throw BadRequestException.Field("percentage", "Enter a percentage from 0 to 100.");
        }
        if (state == FeatureFlagState.Named)
        {
            businesses = (r.BusinessIds ?? []).Distinct().ToList();
            if (businesses.Count == 0) throw BadRequestException.Field("businessIds", "Choose at least one business.");
            if (businesses.Count > FeatureFlagRules.MaxBusinesses)
                throw BadRequestException.Field("businessIds", $"Name up to {FeatureFlagRules.MaxBusinesses} businesses; use a percentage for more.");
            var known = await db.Tenants.IgnoreQueryFilters().CountAsync(t => businesses.Contains(t.Id), ct);
            if (known != businesses.Count) throw BadRequestException.Field("businessIds", "One of the businesses doesn't exist.");
        }
        flag.Description = description;
        flag.State = state;
        flag.Percentage = percentage;
        flag.BusinessIds = businesses;
        flag.UpdatedAt = now;
        flag.UpdatedByUserId = audit.ActorId;
    }

    private static object Snapshot(FeatureFlag f) => new
    {
        f.Description, state = f.State.ToString(), f.Percentage, businessIds = f.BusinessIds.ToList(),
    };

    private async Task<List<FeatureFlagDto>> ToDtosAsync(List<FeatureFlag> rows, CancellationToken ct)
    {
        var tenantIds = rows.SelectMany(r => r.BusinessIds).Distinct().ToList();
        var userIds = rows.Where(r => r.UpdatedByUserId is not null).Select(r => r.UpdatedByUserId!.Value).Distinct().ToList();
        var tenants = await db.Tenants.IgnoreQueryFilters().Where(t => tenantIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => new FlagBusinessDto(t.Id, t.Name, t.Product), ct);
        var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(f => new FeatureFlagDto(f.Key, f.Description, f.State, f.Percentage,
            f.BusinessIds.Select(id => tenants.GetValueOrDefault(id) ?? new FlagBusinessDto(id, "", "")).ToList(), f.CreatedAt, f.UpdatedAt,
            f.UpdatedByUserId is { } u ? users.GetValueOrDefault(u) : null)).ToList();
    }
}
