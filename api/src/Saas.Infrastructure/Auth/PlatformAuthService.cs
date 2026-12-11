using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Saas.Application.Auth;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Platform;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Auth;

public sealed record PlatformLoginRequest(string Email, string Password);
/// <summary><paramref name="Method"/>: "email" (a code was emailed) or "authenticator" (enter the authenticator app's code or a recovery code).</summary>
public sealed record PlatformChallengeDto(Guid ChallengeId, string Method);
public sealed record PlatformVerifyRequest(Guid ChallengeId, string Code);

/// <summary>
/// Admin-panel sign-in: password, then a 6-digit code: from the admin's authenticator app when they have one set up (nothing is emailed;
/// a recovery code also works), otherwise emailed every time. The resulting token lasts 8 hours, has no refresh
/// token, and carries <c>amr=otp</c>, which every <c>/api/platform</c> route requires.
/// </summary>
public sealed class PlatformAuthService(AppDbContext db, UserManager<AppUser> users, PlatformAccess access, AuthSessions sessions, NotificationQueue notifications,
    IOptions<JwtOptions> jwtOptions, TimeProvider clock, IKeyedHash keyedHash, AdminAuthenticatorService authenticators)
{
    public const string OtpPurpose = "platform-login";
    public static readonly TimeSpan SessionLength = TimeSpan.FromHours(8);
    public const int MaxFailedSignIns = 5;
    public const string MethodEmail = "email";
    public const string MethodAuthenticator = "authenticator";
    public static readonly TimeSpan LockoutLength = TimeSpan.FromMinutes(10);
    private readonly JwtOptions _jwt = jwtOptions.Value;

    /// <summary>Same error for a wrong password, an unknown email and a non-admin, so the response reveals nothing.</summary>
    private static BadRequestException Invalid() => new("Email or password is incorrect, or this account can't use the admin panel.");

    public async Task<PlatformChallengeDto> LoginAsync(PlatformLoginRequest r, CancellationToken ct)
    {
        var email = r.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email);
        var now = clock.GetUtcNow();
        // The console keeps its own failure count (not Identity's lockout), so bad customer sign-ins against an admin's email
        // can't lock them out of the console, and bad console attempts don't lock their customer account.
        if (user is null || user.ConsoleLockoutEnd > now)
        {
            AuthService.SpendHashTime(users, r.Password); // as long as a wrong password takes, so the timing shows nothing either
            throw Invalid();
        }
        if (!await users.CheckPasswordAsync(user, r.Password))
        {
            // Security pass: counted in one update (attempts at once can't share a read of the count), and the lock set in another once
            // the count reaches the limit.
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ConsoleFailedCount, u => u.ConsoleFailedCount + 1), ct);
            await db.Users.Where(u => u.Id == user.Id && u.ConsoleFailedCount >= MaxFailedSignIns).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.ConsoleFailedCount, 0).SetProperty(u => u.ConsoleLockoutEnd, (DateTimeOffset?)(now + LockoutLength)), ct);
            throw Invalid();
        }
        if (await access.ActiveRoleAsync(user.Id, ct) is null && !await access.CanBootstrapAsync(user.Id, user.Email, ct)) throw Invalid();
        await db.Users.Where(u => u.Id == user.Id && (u.ConsoleFailedCount != 0 || u.ConsoleLockoutEnd != null)).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.ConsoleFailedCount, 0).SetProperty(u => u.ConsoleLockoutEnd, (DateTimeOffset?)null), ct);

        // An admin with an authenticator app answers with its code: nothing is emailed. The challenge row carries the same attempt limits as an
        // emailed code (5 tries, and the daily cap on wrong codes), so it needs no cap on how many are made.
        if (await authenticators.IsEnabledAsync(user.Id, ct))
        {
            var challenge = new OtpCode
            {
                Target = email, Purpose = OtpPurpose, CodeHash = "", ExpiresAt = now.AddMinutes(10), Channel = OtpChannel.Authenticator,
            };
            db.OtpCodes.Add(challenge);
            await db.SaveChangesAsync(ct);
            return new PlatformChallengeDto(challenge.Id, MethodAuthenticator);
        }

        if (await db.OtpCodes.CountAsync(o => o.Target == email && o.Purpose == OtpPurpose && o.Channel != OtpChannel.Authenticator
                && o.CreatedAt > now.AddMinutes(-10), ct) >= 3)
            throw new BadRequestException("Too many codes requested. Wait a few minutes and try again.");
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var otp = new OtpCode { Target = email, Purpose = OtpPurpose, CodeHash = Hash(email, code), ExpiresAt = now.AddMinutes(10) };
        db.OtpCodes.Add(otp);
        notifications.Email(email, "admin.code", new() { ["name"] = user.FullName, ["code"] = code }, userId: user.Id);
        await db.SaveChangesAsync(ct);
        return new PlatformChallengeDto(otp.Id, MethodEmail);
    }

    public async Task<AuthResponse> VerifyAsync(PlatformVerifyRequest r, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var invalid = new BadRequestException("That code is wrong or has expired. Sign in again to get a new one.");
        var otp = await db.OtpCodes.AsNoTracking().FirstOrDefaultAsync(o => o.Id == r.ChallengeId && o.Purpose == OtpPurpose, ct) ?? throw invalid;
        if (otp.UsedAt is not null || otp.ExpiresAt <= now || otp.Attempts >= AuthService.MaxCodeAttempts) throw invalid;
        // Security pass: the console's codes have the same daily cap on wrong codes as sign-in codes, and each try is counted (and the code
        // spent) in a conditional update, before anything else can fail.
        if (await AuthService.FailedCodesTodayAsync(db, otp.Target, OtpPurpose, now, ct) >= AuthService.FailedCodesPerDay) throw invalid;
        AppUser user;
        if (otp.Channel == OtpChannel.Authenticator)
        {
            await AuthService.CountCodeAttemptAsync(db, otp, invalid, ct);
            user = await users.FindByEmailAsync(otp.Target) ?? throw invalid;
            if (!await authenticators.UseForSignInAsync(user.Id, r.Code ?? "", ct)) throw invalid;
            await AuthService.SpendCodeAsync(db, otp, now, invalid, ct);
        }
        else
        {
            await AuthService.SpendCodeAttemptAsync(db, otp, Hash(otp.Target, (r.Code ?? "").Trim()), now, invalid, ct);
            user = await users.FindByEmailAsync(otp.Target) ?? throw invalid;
            // An emailed code sent before the admin set up an authenticator app no longer signs in.
            if (await authenticators.IsEnabledAsync(user.Id, ct)) throw invalid;
        }
        var role = await access.ActiveRoleAsync(user.Id, ct)
            ?? (await access.CanBootstrapAsync(user.Id, user.Email, ct) ? await access.BootstrapAsync(user.Id, ct) : throw invalid);
        user.LastLoginAt = now;
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = user.Id, Action = "admin.login", EntityType = nameof(PlatformAdmin), EntityId = user.Id.ToString(), CreatedAt = now,
            AfterJson = $$"""{"role":"{{role}}"}""",
        });
        var expires = now + SessionLength;
        var session = sessions.Start(Guid.CreateVersion7(), user.Id, AuthSessionKind.AdminPanel, expires);
        await db.SaveChangesAsync(ct);

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(_jwt.Key(), SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()), new Claim(JwtRegisteredClaimNames.Email, user.Email ?? ""),
                new Claim(JwtRegisteredClaimNames.Name, user.FullName), new Claim(AppClaims.PlatformAdmin, role.ToString()),
                new Claim(AppClaims.Amr, "otp"), new Claim(JwtRegisteredClaimNames.Jti, session.Id.ToString()),
            ]),
        });
        return new AuthResponse(token, "", expires, new UserDto(user.Id, user.FullName, user.Email!, true, role.ToString()), null);
    }

    /// <summary>Ends the current admin-panel session (sign out).</summary>
    public Task LogoutAsync(Guid sessionId, Guid userId, CancellationToken ct) => sessions.EndAsync(sessionId, userId, ct);

    /// <summary>Security pass: a keyed hash (HMAC with the server's secret), so a copy of the database alone can't brute-force live codes.</summary>
    private string Hash(string target, string code) => keyedHash.Hash("otp:" + OtpPurpose, $"{target}:{code}");
}
