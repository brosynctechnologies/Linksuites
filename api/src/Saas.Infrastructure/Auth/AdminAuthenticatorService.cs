using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Auth;

public sealed record AuthenticatorStatusDto(bool Enabled, DateTimeOffset? EnabledAt, int RecoveryCodesLeft, bool Required);
/// <summary>Shown once, while setting up: the key to type in, the <c>otpauth://</c> link and the same link drawn as a QR code (SVG).</summary>
public sealed record AuthenticatorSetupDto(string Secret, string OtpauthUri, string QrSvg);
public sealed record AuthenticatorCodeRequest(string? Code);
/// <summary>Shown once: only their hashes are kept.</summary>
public sealed record RecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);

/// <summary>
/// A platform admin's authenticator app (TOTP) for the console's second sign-in step: set-up (secret shown once with a QR code, switched on
/// by a code from the app), one-time recovery codes, turning it off, a super admin's reset, and the check at sign-in. The secret is stored
/// encrypted (<see cref="ISecretProtector"/>), is never returned after set-up and never goes into the audit log or a log line.
/// </summary>
public sealed class AdminAuthenticatorService(AppDbContext db, ICurrentUser currentUser, ISecretProtector secrets, IKeyedHash keyedHash, TotpClock totpClock,
    TimeProvider clock, PlatformAudit audit, NotificationQueue notifications, AppUrls urls)
{
    public const string Issuer = "LinkSuite Admin";
    public const int RecoveryCodeCount = 10;
    /// <summary>No 0/o, 1/l/i: easy to read back off paper. 10 characters of 31 is about 49 bits.</summary>
    private const string RecoveryAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int RecoveryLength = 10;

    private static BadRequestException WrongCode() =>
        BadRequestException.Field("code", "That code isn't right. Enter the 6-digit code your authenticator app shows now.");

    private Guid Me => currentUser.UserId ?? throw new ForbiddenException();

    // ---------- The signed-in admin's own ----------

    public async Task<AuthenticatorStatusDto> StatusAsync(CancellationToken ct)
    {
        var me = Me;
        var enabledAt = await db.AdminAuthenticators.Where(a => a.UserId == me && a.EnabledAt != null).Select(a => a.EnabledAt).FirstOrDefaultAsync(ct);
        var left = enabledAt is null ? 0 : await db.AdminRecoveryCodes.CountAsync(c => c.UserId == me && c.UsedAt == null, ct);
        return new AuthenticatorStatusDto(enabledAt is not null, enabledAt, left, await RequiredAsync(ct));
    }

    /// <summary>Starts (or restarts) set-up with a new secret. Not used for sign-in until <see cref="ConfirmAsync"/>.</summary>
    public async Task<AuthenticatorSetupDto> SetupAsync(CancellationToken ct)
    {
        var me = Me;
        var email = await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstAsync(ct) ?? "";
        var row = await db.AdminAuthenticators.FirstOrDefaultAsync(a => a.UserId == me, ct);
        if (row is { EnabledAt: not null })
            throw new ConflictException("Your authenticator app is already set up. Turn it off first to move it to another app.");
        var secret = Totp.ToBase32(Totp.NewSecret());
        if (row is null) db.AdminAuthenticators.Add(new AdminAuthenticator { UserId = me, SecretProtected = secrets.Protect(secret) });
        else
        {
            row.SecretProtected = secrets.Protect(secret);
            row.LastUsedStep = 0;
        }
        await db.SaveChangesAsync(ct);
        var uri = Totp.SetupUri(Issuer, email, secret);
        return new AuthenticatorSetupDto(secret, uri, QrSvg(uri));
    }

    /// <summary>Switches it on with a current code from the app, and issues the first recovery codes.</summary>
    public async Task<RecoveryCodesDto> ConfirmAsync(AuthenticatorCodeRequest r, CancellationToken ct)
    {
        var me = Me;
        var code = RequireCode(r);
        var row = await db.AdminAuthenticators.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == me, ct)
            ?? throw new ConflictException("Start setting up your authenticator app first.");
        if (row.EnabledAt is not null) throw new ConflictException("Your authenticator app is already set up.");
        if (Match(row, code) is not { } step) throw WrongCode();
        var now = clock.GetUtcNow();
        if (await db.AdminAuthenticators.Where(a => a.Id == row.Id && a.EnabledAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.EnabledAt, now).SetProperty(a => a.LastUsedStep, step), ct) == 0)
            throw new ConflictException("Your authenticator app is already set up.");
        var codes = NewRecoveryCodes(me);
        audit.Log("admin.totp_enabled", nameof(PlatformAdmin), me.ToString());
        await db.SaveChangesAsync(ct);
        return new RecoveryCodesDto(codes);
    }

    /// <summary>Turns it off with a current code (not a recovery code). Refused while every admin must have one.</summary>
    public async Task DisableAsync(AuthenticatorCodeRequest r, CancellationToken ct)
    {
        var me = Me;
        var code = RequireCode(r);
        if (await RequiredAsync(ct))
            throw new ConflictException("Every admin must use an authenticator app, so it can't be turned off. To move to another app, ask a super admin to reset it.");
        await RequireCurrentCodeAsync(me, code, ct);
        await RemoveAsync(db, me, ct);
        audit.Log("admin.totp_disabled", nameof(PlatformAdmin), me.ToString());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>New recovery codes (the old ones stop working), with a current code from the app.</summary>
    public async Task<RecoveryCodesDto> RegenerateRecoveryCodesAsync(AuthenticatorCodeRequest r, CancellationToken ct)
    {
        var me = Me;
        var code = RequireCode(r);
        await RequireCurrentCodeAsync(me, code, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.AdminRecoveryCodes.Where(c => c.UserId == me).ExecuteDeleteAsync(ct);
        var codes = NewRecoveryCodes(me);
        audit.Log("admin.totp_recovery_regenerated", nameof(PlatformAdmin), me.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new RecoveryCodesDto(codes);
    }

    // ---------- A super admin's reset ----------

    /// <summary>
    /// Removes another admin's authenticator (a lost phone): they sign in with an emailed code again (and, if every admin must have one, set
    /// up a new one straight away). Audited; the admin is emailed. Never leaves the console without a super admin who can sign in.
    /// </summary>
    public async Task ResetAsync(Guid adminId, CancellationToken ct)
    {
        var actor = Me;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(PlatformAdminsService.SuperAdminLock, ct);
        var row = await db.PlatformAdmins.AsNoTracking().FirstOrDefaultAsync(a => a.Id == adminId && a.RemovedAt == null, ct) ?? throw new NotFoundException("Admin");
        if (row.UserId == actor)
            throw new BadRequestException("You can't reset your own authenticator app here. Turn it off on your Security page (it needs a code from the app).");
        if (!await db.AdminAuthenticators.AnyAsync(a => a.UserId == row.UserId, ct))
            throw new ConflictException("They don't have an authenticator app set up.");
        // While every admin must have one, keep at least one other super admin who has one (so someone can always sign in and reach set-up).
        if (await RequiredAsync(ct) && !await db.PlatformAdmins.AnyAsync(a => a.UserId != row.UserId && a.Role == PlatformRole.SuperAdmin && a.RemovedAt == null
                && db.AdminAuthenticators.Any(x => x.UserId == a.UserId && x.EnabledAt != null), ct))
            throw new ConflictException("No other super admin has an authenticator app, so this reset could leave nobody able to manage the console.");
        await RemoveAsync(db, row.UserId, ct);
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == row.UserId, ct);
        audit.Log("admin.totp_reset", nameof(PlatformAdmin), row.UserId.ToString());
        notifications.Email(user.Email!, "admin.totp_reset", new() { ["name"] = user.FullName, ["link"] = urls.Web("admin") }, userId: user.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ---------- Sign-in ----------

    public Task<bool> IsEnabledAsync(Guid userId, CancellationToken ct) =>
        db.AdminAuthenticators.AnyAsync(a => a.UserId == userId && a.EnabledAt != null, ct);

    /// <summary>
    /// Checks a sign-in code: the app's current code (each step once) or an unused recovery code (spent here, and audited). False when neither.
    /// </summary>
    public async Task<bool> UseForSignInAsync(Guid userId, string typed, CancellationToken ct)
    {
        var row = await db.AdminAuthenticators.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId && a.EnabledAt != null, ct);
        if (row is null) return false;
        var code = string.Concat(typed.Where(c => !char.IsWhiteSpace(c)));
        if (code.Length == Totp.Digits && code.All(char.IsAsciiDigit)) return await UseStepAsync(row, code, ct);

        var normalized = NormalizeRecovery(code);
        if (normalized.Length != RecoveryLength) return false;
        var hash = RecoveryHash(userId, normalized);
        var now = clock.GetUtcNow();
        if (await db.AdminRecoveryCodes.Where(c => c.UserId == userId && c.CodeHash == hash && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), ct) == 0)
            return false;
        var left = await db.AdminRecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAt == null, ct);
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = userId, Action = "admin.totp_recovery_used", EntityType = nameof(PlatformAdmin), EntityId = userId.ToString(), CreatedAt = now,
            AfterJson = JsonSerializer.Serialize(new { recoveryCodesLeft = left }),
        });
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---------- Shared ----------

    /// <summary>Whether every admin must use an authenticator app (the super admin setting).</summary>
    private Task<bool> RequiredAsync(CancellationToken ct) => db.PlatformSignInSettings.AnyAsync(s => s.RequireAuthenticator, ct);

    /// <summary>Deletes an account's authenticator and recovery codes (turn off, reset, the server command). The number of authenticators removed.</summary>
    public static async Task<int> RemoveAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        await db.AdminRecoveryCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);
        return await db.AdminAuthenticators.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);
    }

    private static string RequireCode(AuthenticatorCodeRequest? r)
    {
        var code = string.Concat((r?.Code ?? "").Where(c => !char.IsWhiteSpace(c)));
        if (code.Length == 0) throw BadRequestException.Field("code", "Enter the 6-digit code your authenticator app shows.");
        return code;
    }

    private async Task RequireCurrentCodeAsync(Guid userId, string code, CancellationToken ct)
    {
        var row = await db.AdminAuthenticators.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId && a.EnabledAt != null, ct)
            ?? throw new ConflictException("You don't have an authenticator app set up.");
        if (!await UseStepAsync(row, code, ct)) throw WrongCode();
    }

    private long? Match(AdminAuthenticator row, string code)
    {
        string secret;
        try
        {
            secret = secrets.Unprotect(row.SecretProtected);
        }
        catch (CryptographicException)
        {
            return null; // the data-protection keys that encrypted it are gone: no code can match (a reset or the server command fixes it)
        }
        return Totp.Match(Totp.FromBase32(secret), code, totpClock.Now);
    }

    /// <summary>A current code, accepted once: its step must be later than the last one used (one conditional update, so two at once can't both pass).</summary>
    private async Task<bool> UseStepAsync(AdminAuthenticator row, string code, CancellationToken ct)
    {
        if (Match(row, code) is not { } step) return false;
        return await db.AdminAuthenticators.Where(a => a.Id == row.Id && a.EnabledAt != null && a.LastUsedStep < step)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastUsedStep, step), ct) == 1;
    }

    /// <summary>Ten new codes for the admin, added as hashes (saved with the caller's next save).</summary>
    private IReadOnlyList<string> NewRecoveryCodes(Guid userId)
    {
        var codes = new List<string>(RecoveryCodeCount);
        while (codes.Count < RecoveryCodeCount)
        {
            var raw = RandomNumberGenerator.GetString(RecoveryAlphabet, RecoveryLength);
            var shown = $"{raw[..5]}-{raw[5..]}";
            if (codes.Contains(shown)) continue;
            codes.Add(shown);
            db.AdminRecoveryCodes.Add(new AdminRecoveryCode { UserId = userId, CodeHash = RecoveryHash(userId, raw) });
        }
        return codes;
    }

    private static string NormalizeRecovery(string code) => string.Concat(code.Where(c => c != '-' && !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>Keyed with the server's secret and the account, like sign-in codes: a copy of the database alone can't test guesses.</summary>
    private string RecoveryHash(Guid userId, string normalized) => keyedHash.Hash("admin-recovery", $"{userId}:{normalized}");

    /// <summary>The setup link as a QR code, drawn here (no outside service ever sees the secret).</summary>
    private static string QrSvg(string uri)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(new System.Drawing.Size(240, 240), "#000000", "#ffffff", drawQuietZones: true,
            sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
    }
}

/// <summary>The super admin's console sign-in rules: whether every admin must use an authenticator app.</summary>
public sealed record SignInSettingsDto(bool RequireAuthenticator, DateTimeOffset? UpdatedAt, string? UpdatedByName);
public sealed record SaveSignInSettingsRequest(bool RequireAuthenticator);

public sealed class PlatformSignInSettingsService(AppDbContext db, ICurrentUser currentUser, PlatformAudit audit, TimeProvider clock)
{
    public async Task<SignInSettingsDto> GetAsync(CancellationToken ct)
    {
        var row = await db.PlatformSignInSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == PlatformSignInSettings.SingletonId, ct);
        if (row is null) return new SignInSettingsDto(false, null, null);
        var by = row.UpdatedByUserId is { } id ? await db.Users.Where(u => u.Id == id).Select(u => u.FullName).FirstOrDefaultAsync(ct) : null;
        return new SignInSettingsDto(row.RequireAuthenticator, row.UpdatedAt, by);
    }

    /// <summary>
    /// Switching it on needs the super admin's own authenticator first, so there is always at least one super admin who has one; everyone
    /// else without one can still sign in (emailed code) and is taken to set one up.
    /// </summary>
    public async Task<SignInSettingsDto> UpdateAsync(SaveSignInSettingsRequest r, CancellationToken ct)
    {
        var actor = currentUser.UserId ?? throw new ForbiddenException();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(PlatformAdminsService.SuperAdminLock, ct);
        if (r.RequireAuthenticator && !await db.AdminAuthenticators.AnyAsync(a => a.UserId == actor && a.EnabledAt != null, ct))
            throw new ConflictException("Set up your own authenticator app (Security page) before requiring one for every admin.");
        var row = await db.PlatformSignInSettings.FirstOrDefaultAsync(s => s.Id == PlatformSignInSettings.SingletonId, ct);
        if (row is null)
        {
            row = new PlatformSignInSettings();
            db.PlatformSignInSettings.Add(row);
        }
        var before = row.RequireAuthenticator;
        row.RequireAuthenticator = r.RequireAuthenticator;
        row.UpdatedAt = clock.GetUtcNow();
        row.UpdatedByUserId = actor;
        if (before != r.RequireAuthenticator)
            audit.Log("admin.require_totp", nameof(PlatformSignInSettings), PlatformSignInSettings.SingletonId.ToString(),
                before: new { requireAuthenticator = before }, after: new { requireAuthenticator = r.RequireAuthenticator });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetAsync(ct);
    }
}
