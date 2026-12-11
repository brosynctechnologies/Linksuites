using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Application.School;
using Saas.Application.Sms;
using Saas.Domain.Core;
using Saas.Application.Billing;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Auth;

/// <param name="PhoneConfirmed">The phone was confirmed with a texted code (only a confirmed phone gets sign-in codes by SMS).</param>
/// <param name="PendingPhone">A new number waiting for its texted code (<c>POST /profile/phone/confirm</c>), or null.</param>
public sealed record ParentProfileDto(string FullName, string Email, string? Phone, bool PhoneConfirmed, string? PendingPhone);
public sealed record ParentPhoneRequest(string? Phone);
public sealed record ParentPhoneConfirmRequest(string? Phone, string? Code);
public sealed record ParentEmailRequest(string? Email, string? CurrentPassword = null);
/// <param name="RefreshToken">This device's refresh token, kept when every other session is signed out.</param>
public sealed record ParentEmailConfirmRequest(string? Email, string? Code, string? RefreshToken = null);

/// <summary>
/// The parent's own phone and email (the parent portal's profile). Parent sessions only: <see cref="ParentAccess.CustomerUserId"/> refuses
/// business tokens. A new phone is texted a 6-digit code and changes only once it is entered, so the account never holds (or sends sign-in
/// codes to) a number nobody proved; with SMS off on the server it is saved at once but stays unconfirmed, and an unconfirmed phone never
/// gets sign-in codes. The email changes only once a 6-digit code sent to the new address is entered, so nobody can move the account to a
/// mailbox they don't hold; the old address is told. Each guardian record linked to the account, in every school, takes the new phone (when
/// it is saved) or email too, unless another guardian of that school already has it (the school's record then stays as it is).
/// </summary>
public sealed class ParentProfileService(
    AppDbContext db, UserManager<AppUser> users, ParentAccess parents, NotificationQueue notifications, Saas.Application.Platform.AuthSessions sessions,
    Saas.Application.Sms.SmsOutbox sms, TimeProvider clock, IKeyedHash keyedHash)
{
    public const string BadPhone = "Enter a phone number such as 0803 123 4567 or +234 803 123 4567.";
    public const string BadCode = "That code is wrong or has expired. Request a new one.";
    public const string EmailTaken = "Another account already uses this email address.";
    public const string TooManyCodes = "We have sent several codes already. Wait a few minutes, then ask for a new one.";
    public const int CodesPer10Minutes = 3;
    public const int MaxAttempts = 5;

    private static string Purpose(Guid userId) => $"email-change:{userId:N}";
    private static string PhonePurpose(Guid userId) => $"phone-change:{userId:N}";
    /// <summary>Security pass: a keyed hash (HMAC with the server's secret), as for sign-in codes.</summary>
    private string Hash(string target, string code) => keyedHash.Hash("otp:profile", $"{target}:{code}");

    public async Task<ParentProfileDto> GetAsync(CancellationToken ct = default)
    {
        var user = await MeAsync();
        return ToDto(user, await PendingPhoneAsync(user, ct));
    }

    /// <summary>
    /// A new phone. With SMS on: nothing changes yet; a 6-digit code is texted to the new number (at most 3 codes in 10 minutes), and the
    /// number is saved, confirmed, at <see cref="ConfirmPhoneAsync"/>. With SMS off: saved at once, unconfirmed (never used for codes).
    /// The same number again, already confirmed, changes nothing.
    /// </summary>
    public async Task<ParentProfileDto> SetPhoneAsync(ParentPhoneRequest r, CancellationToken ct)
    {
        var user = await MeAsync();
        if (string.IsNullOrWhiteSpace(r.Phone) || !StudentService.TryNormalisePhone(r.Phone, out var phone) || phone is null)
            throw BadRequestException.Field("phone", BadPhone);
        if (phone == user.PhoneNumber && user.PhoneNumberConfirmed) return ToDto(user, null);

        if (!sms.Enabled)
        {
            // No way to text a code: the number is kept for the school's records, unconfirmed, so it never receives sign-in codes.
            user.PhoneNumber = phone;
            user.PhoneNumberConfirmed = false;
            await users.UpdateAsync(user);
            await SyncGuardianPhonesAsync(user.Id, phone, ct);
            await db.SaveChangesAsync(ct);
            return ToDto(user, null);
        }

        // Security pass (SMS pumping): the platform pays for this text, so it only goes to Nigerian numbers.
        if (SmsOutbox.PlatformNumber(phone) is null) throw BadRequestException.Field("phone", SmsOutbox.NigeriaOnly);
        var now = clock.GetUtcNow();
        var purpose = PhonePurpose(user.Id);
        if (await db.OtpCodes.CountAsync(o => o.Purpose == purpose && o.CreatedAt > now.AddMinutes(-10), ct) >= CodesPer10Minutes)
            throw new BadRequestException(TooManyCodes);
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        if (!await sms.PhoneCodeAsync(user.Id, phone, code, Products.Brand(Products.School), ct)) throw BadRequestException.Field("phone", BadPhone);
        db.OtpCodes.Add(new OtpCode
        {
            Target = phone, Purpose = purpose, CodeHash = Hash(phone, code), ExpiresAt = now.AddMinutes(10), Channel = OtpChannel.Sms,
        });
        await db.SaveChangesAsync(ct);
        return ToDto(user, phone);
    }

    /// <summary>
    /// Checks the code texted to the new phone (5 tries, 10 minutes, each try counted and the code spent in conditional updates), then saves
    /// the phone as confirmed and gives it to the linked guardian records. Audited.
    /// </summary>
    public async Task<ParentProfileDto> ConfirmPhoneAsync(ParentPhoneConfirmRequest r, CancellationToken ct)
    {
        var user = await MeAsync();
        if (string.IsNullOrWhiteSpace(r.Phone) || !StudentService.TryNormalisePhone(r.Phone, out var phone) || phone is null)
            throw BadRequestException.Field("phone", BadPhone);
        var code = (r.Code ?? "").Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw BadRequestException.Field("code", "Enter the 6-digit code.");

        var now = clock.GetUtcNow();
        var purpose = PhonePurpose(user.Id);
        var otp = await db.OtpCodes.AsNoTracking().Where(o => o.Target == phone && o.Purpose == purpose && o.UsedAt == null && o.ExpiresAt > now)
            .OrderByDescending(o => o.CreatedAt).FirstOrDefaultAsync(ct);
        if (otp is null || otp.Attempts >= MaxAttempts) throw new BadRequestException(BadCode);
        var counted = await db.OtpCodes.Where(o => o.Id == otp.Id && o.Attempts < MaxAttempts && o.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
        if (counted == 0) throw new BadRequestException(BadCode);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(otp.CodeHash), Encoding.UTF8.GetBytes(Hash(phone, code))))
            throw new BadRequestException(BadCode);
        if (await db.OtpCodes.Where(o => o.Id == otp.Id && o.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.UsedAt, now), ct) == 0)
            throw new BadRequestException(BadCode);

        user.PhoneNumber = phone;
        user.PhoneNumberConfirmed = true;
        await users.UpdateAsync(user);
        await SyncGuardianPhonesAsync(user.Id, phone, ct);
        db.AuditLogs.Add(new AuditLog { ActorId = user.Id, Action = "user.phone_change", EntityType = "User", EntityId = user.Id.ToString(), CreatedAt = now });
        await db.SaveChangesAsync(ct);
        return ToDto(user, null);
    }

    private async Task SyncGuardianPhonesAsync(Guid userId, string phone, CancellationToken ct)
    {
        var linked = await db.Guardians.IgnoreQueryFilters().Where(g => g.UserId == userId && g.Phone != phone).ToListAsync(ct);
        foreach (var guardian in linked)
        {
            if (await db.Guardians.IgnoreQueryFilters().AnyAsync(g => g.TenantId == guardian.TenantId && g.Id != guardian.Id && g.Phone == phone, ct)) continue;
            guardian.Phone = phone;
        }
    }

    /// <summary>The newest number waiting for its code (not the current one), or null.</summary>
    private async Task<string?> PendingPhoneAsync(AppUser user, CancellationToken ct)
    {
        var purpose = PhonePurpose(user.Id);
        var now = clock.GetUtcNow();
        var pending = await db.OtpCodes.AsNoTracking().Where(o => o.Purpose == purpose && o.UsedAt == null && o.ExpiresAt > now && o.Attempts < MaxAttempts)
            .OrderByDescending(o => o.CreatedAt).Select(o => o.Target).FirstOrDefaultAsync(ct);
        return pending == user.PhoneNumber && user.PhoneNumberConfirmed ? null : pending;
    }

    /// <summary>Sends a 6-digit code to the new address. Nothing changes until it is entered at <see cref="ConfirmEmailAsync"/>.</summary>
    public async Task RequestEmailChangeAsync(ParentEmailRequest r, CancellationToken ct)
    {
        var user = await MeAsync();
        var email = CleanEmail(r.Email);
        if (string.Equals(email, user.Email, StringComparison.OrdinalIgnoreCase))
            throw BadRequestException.Field("email", "This is already your email address.");
        // A session alone (a stolen token, a shared phone) must not be able to move the account: the password is asked for too.
        // Security pass: a wrong password counts toward the lockout as at sign-in, and a locked account is refused whatever is typed, so this
        // form can't be used to guess the password.
        if (await users.HasPasswordAsync(user))
        {
            if (string.IsNullOrEmpty(r.CurrentPassword)) throw BadRequestException.Field("currentPassword", "Enter your current password.");
            if (await users.IsLockedOutAsync(user)) throw BadRequestException.Field("currentPassword", PasswordService.LockedOut);
            if (!await users.CheckPasswordAsync(user, r.CurrentPassword))
            {
                await users.AccessFailedAsync(user);
                throw BadRequestException.Field("currentPassword", "Your current password is wrong.");
            }
            await users.ResetAccessFailedCountAsync(user);
        }
        if (await users.FindByEmailAsync(email) is { } other && other.Id != user.Id) throw new ConflictException(EmailTaken, "email_taken");

        var now = clock.GetUtcNow();
        var purpose = Purpose(user.Id);
        if (await db.OtpCodes.CountAsync(o => o.Purpose == purpose && o.CreatedAt > now.AddMinutes(-10), ct) >= CodesPer10Minutes)
            throw new BadRequestException(TooManyCodes);
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        db.OtpCodes.Add(new OtpCode { Target = email, Purpose = purpose, CodeHash = Hash(email, code), ExpiresAt = now.AddMinutes(10) });
        notifications.Email(email, "email.change_code",
            new Dictionary<string, string> { ["name"] = user.FullName, ["code"] = code, ["product"] = Products.School }, userId: user.Id);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Checks the code sent to the new address, then moves the account (and its linked guardian records) to it.</summary>
    public async Task<ParentProfileDto> ConfirmEmailAsync(ParentEmailConfirmRequest r, CancellationToken ct)
    {
        var user = await MeAsync();
        var email = CleanEmail(r.Email);
        var code = (r.Code ?? "").Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw BadRequestException.Field("code", "Enter the 6-digit code.");

        var now = clock.GetUtcNow();
        var purpose = Purpose(user.Id);
        var otp = await db.OtpCodes.Where(o => o.Target == email && o.Purpose == purpose && o.UsedAt == null && o.ExpiresAt > now)
            .OrderByDescending(o => o.CreatedAt).FirstOrDefaultAsync(ct);
        if (otp is null || otp.Attempts >= MaxAttempts) throw new BadRequestException(BadCode);
        // Wave 2: the attempt is counted in one conditional update, so guesses sent together can't share one read of the count and
        // get more than five tries between them.
        var counted = await db.OtpCodes.Where(o => o.Id == otp.Id && o.Attempts < MaxAttempts && o.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
        if (counted == 0) throw new BadRequestException(BadCode);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(otp.CodeHash), Encoding.UTF8.GetBytes(Hash(email, code))))
            throw new BadRequestException(BadCode);
        // The right code is spent in one conditional update too, so two confirms with it can't both go on.
        if (await db.OtpCodes.Where(o => o.Id == otp.Id && o.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.UsedAt, now), ct) == 0)
            throw new BadRequestException(BadCode);
        db.Entry(otp).State = EntityState.Detached;
        // Taken since the code was sent: the code is spent, the account stays as it is.
        if (await users.FindByEmailAsync(email) is { } other && other.Id != user.Id)
            throw new ConflictException(EmailTaken, "email_taken");

        var oldEmail = user.Email!;
        user.Email = email;
        user.NormalizedEmail = users.NormalizeEmail(email);
        user.UserName = email;
        user.NormalizedUserName = users.NormalizeName(email);
        user.EmailConfirmed = true;
        IdentityResult updated;
        try
        {
            updated = await users.UpdateAsync(user);
        }
        catch (DbUpdateException)
        {
            // Wave 2: another account took the address between the check above and this save (the unique index decided). The code
            // stays spent; the account stays as it was.
            updated = IdentityResult.Failed();
        }
        if (!updated.Succeeded)
        {
            db.ChangeTracker.Clear();
            throw new ConflictException(EmailTaken, "email_taken");
        }
        // Every other session ends, as after a password change, so whoever held the account before can't stay signed in.
        await users.UpdateSecurityStampAsync(user);
        var keep = string.IsNullOrWhiteSpace(r.RefreshToken) ? null : Codes.Sha256(r.RefreshToken);
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null && t.TokenHash != keep)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await sessions.EndAllForUserAsync(user.Id, user.Id, ct);

        var linked = await db.Guardians.IgnoreQueryFilters().Where(g => g.UserId == user.Id && g.Email != email).ToListAsync(ct);
        foreach (var guardian in linked)
        {
            if (await db.Guardians.IgnoreQueryFilters().AnyAsync(g => g.TenantId == guardian.TenantId && g.Id != guardian.Id && g.Email == email, ct)) continue;
            guardian.Email = email;
        }
        notifications.Email(oldEmail, "email.changed",
            new Dictionary<string, string> { ["name"] = user.FullName, ["email"] = email, ["product"] = Products.School }, userId: user.Id);
        db.AuditLogs.Add(new AuditLog { ActorId = user.Id, Action = "user.email_change", EntityType = "User", EntityId = user.Id.ToString(), CreatedAt = now });
        await db.SaveChangesAsync(ct);
        return ToDto(user, await PendingPhoneAsync(user, ct));
    }

    private async Task<AppUser> MeAsync()
    {
        var userId = parents.CustomerUserId();
        var user = await users.FindByIdAsync(userId.ToString());
        // Student logins are customer sessions too, but the school owns their sign-in; they have no profile to change here.
        if (user is null || StudentLogins.IsStudentEmail(user.Email)) throw new ForbiddenException("Sign in to your parent account first.");
        return user;
    }

    private static string CleanEmail(string? raw)
    {
        var email = StudentService.NormaliseEmail(raw);
        if (email is null) throw BadRequestException.Field("email", "Enter your new email address.");
        if (email.Length > 200 || !MailAddress.TryCreate(email, out var mail) || mail.Address != email || !email.Split('@')[^1].Contains('.')
            || StudentLogins.IsStudentEmail(email))
            throw BadRequestException.Field("email", "Enter a valid email address.");
        return email;
    }

    private static ParentProfileDto ToDto(AppUser user, string? pendingPhone) =>
        new(user.FullName, user.Email!, user.PhoneNumber, user.PhoneNumberConfirmed, pendingPhone);
}
