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
using Saas.Application.School;
using Saas.Application.Team;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Auth;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "saas-api";
    public string Audience { get; set; } = "saas-web";
    /// <summary>At least 32 characters. Set via configuration/secrets, never commit a production key.</summary>
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;

    public SymmetricSecurityKey Key() => new(Encoding.UTF8.GetBytes(SigningKey));
}

public static class AppClaims
{
    public const string Tenant = "tid";
    public const string Role = "role";
    public const string Product = "prd";
    public const string PlatformAdmin = "padm";
    /// <summary>"otp" on admin-panel tokens (password + emailed code).</summary>
    public const string Amr = "amr";
    /// <summary>On a support view-as token: the admin's user id.</summary>
    public const string ViewAs = "vas";
    /// <summary>"1" on read-only tokens: every write is refused.</summary>
    public const string ReadOnly = "ro";
}

public sealed class AuthService(
    AppDbContext db,
    UserManager<AppUser> users,
    ITenantContext tenant,
    NotificationQueue notifications,
    IEnumerable<IProductProvisioner> provisioners,
    Saas.Application.Platform.PlatformAccess access,
    IOptions<JwtOptions> jwtOptions,
    TimeProvider clock,
    IDbErrors dbErrors,
    Saas.Application.Sms.SmsOutbox sms,
    SmsCodeQueue smsCodes,
    IKeyedHash keyedHash)
{
    private const string OtpPurpose = "login";
    private readonly JwtOptions _jwt = jwtOptions.Value;

    /// <summary>Password login's answer for an account whose sign-up was never confirmed with the emailed code (403 <c>email_unconfirmed</c>).</summary>
    public const string ConfirmEmailFirst = "Confirm your email first. Enter the 6-digit code we emailed you, or ask for a new one.";

    /// <summary>
    /// Final fix pass B (user decision I3): a password sign-up issues no session. It emails a 6-digit code at once and answers
    /// <see cref="SignupPending"/>; the account is usable only once the code is entered at <see cref="ConfirmSignupAsync"/>, which sets the
    /// password typed at sign-up. Until then the account has no password at all, so password login answers <see cref="ConfirmEmailFirst"/>.
    /// Security pass: an address with a confirmed account gets the same answer and no session (a password is never proof at sign-up); the
    /// account is emailed a notice to add the product from inside the app (<c>POST /api/me/businesses</c>).
    /// </summary>
    public async Task<SignupOutcome> SignupAsync(SignupRequest r, CancellationToken ct)
    {
        var product = r.ProductKey;
        var provisioner = provisioners.FirstOrDefault(p => p.Product == product)
            ?? throw BadRequestException.Field("product", "Unknown product.");
        var email = r.Email.Trim().ToLowerInvariant();
        if (StudentLogins.IsStudentEmail(email)) throw BadRequestException.Field("email", "Enter a valid email address.");
        var country = r.Country.ToUpperInvariant();
        // A link the business asked for (already checked against the reserved words) must be free.
        if (r.SlugKey is { } wanted && await SlugInUseAsync(wanted, ct))
            throw BadRequestException.Field("slug", "That link is taken. Choose another.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var user = await users.FindByEmailAsync(email);
        var addBusiness = true;
        if (user is { EmailConfirmed: true })
        {
            // Security pass: a sign-up never takes a password as proof for an existing account (that made the sign-up form a password
            // oracle with no lockout). The answer is the one a new sign-up gets ("check your email"), after the same password rules, and the
            // account is emailed a notice saying how to add the product from inside the app. Nothing is added, nobody is signed in.
            await ValidateNewPasswordAsync(new AppUser { FullName = r.FullName, Email = email, UserName = email }, r.Password);
            await tx.RollbackAsync(ct);
            await AccountExistsNoticeAsync(user, email, product, ct);
            return new SignupOutcome(null, new SignupPending(email));
        }
        else if (user is not null)
        {
            // Ruling (final fix pass B, I3 point 5): the address has an account that was never confirmed. Nothing here proves who is asking,
            // so the answer is the same as for a new sign-up and a new code goes to the mailbox; whoever enters it sets the password
            // (ConfirmSignupAsync), so neither the earlier sign-up nor this one gets the account without the mailbox. The business is added,
            // unless the account already has one for this product, or it is an account from before codes at sign-up (it has a password and
            // can still sign in with it) and this is not its password (a wrong one counts toward the lockout, as at sign-in).
            var legacy = await users.HasPasswordAsync(user);
            var otherThanLegacyOwner = legacy && !await CheckPasswordCountedAsync(user, r.Password);
            if (!legacy) await SetPendingPasswordAsync(user, r.Password);
            addBusiness = !otherThanLegacyOwner
                && !await db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.UserId == user.Id && m.Tenant!.Product == product, ct);
        }
        else
        {
            user = await CreateUnconfirmedAsync(r.FullName, email, r.Password);
        }

        Tenant? t = null;
        if (addBusiness)
        {
            t = new Tenant
            {
                Name = r.Name,
                Slug = r.SlugKey ?? await AvailableSlugAsync(r.Name, ct),
                Country = country,
                Currency = Countries.Currency(country),
                Timezone = Countries.Timezone(country),
                Product = product,
            };
            db.Tenants.Add(t);
            tenant.SetTenant(t.Id);
            db.Memberships.Add(new Membership { UserId = user.Id, Role = MemberRole.Owner });
            await provisioner.ProvisionAsync(t, r, user.Id, ct);
            // An unconfirmed sign-up is welcomed once its code is entered (ConfirmSignupAsync), not before.
        }
        await AddCodeAsync(user, email, product, ct, signup: true);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex) && IsSlugIndex(ex))
        {
            // Another business holds the link (taken between the check above and this insert, or held by a product profile whose link
            // differs from its tenant's); the transaction rolls back. Only schools choose a link, so others are told to change the name.
            throw SlugTaken(r);
        }

        await tx.CommitAsync(ct);
        return new SignupOutcome(null, new SignupPending(email));
    }

    /// <summary>
    /// Security pass: someone signed up (business or customer) with the address of a confirmed account. The account is told, by email,
    /// that it already exists and how to add the product from inside the app; the sign-up itself answers as a new one would.
    /// </summary>
    private async Task AccountExistsNoticeAsync(AppUser user, string email, string? product, CancellationToken ct)
    {
        if (!await SignupEmailAllowedAsync(email, ct)) return;
        var payload = new Dictionary<string, string> { ["name"] = user.FullName };
        if (Known(product) is { } p) payload["product"] = p;
        notifications.Email(email, AccountExistsTemplate, payload, userId: user.Id);
        await db.SaveChangesAsync(ct);
    }

    public const string AccountExistsTemplate = "account.exists";

    /// <summary>Sign-up and confirmation emails one address may be sent in a day (sign-up codes and "you already have an account" notices).</summary>
    public const int SignupEmailsPerDay = 6;

    /// <summary>True while <paramref name="email"/> has had fewer than <see cref="SignupEmailsPerDay"/> sign-up emails in the last day.</summary>
    private async Task<bool> SignupEmailAllowedAsync(string email, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-1);
        // The payload is stored as jsonb behind a value converter, so the marker is looked for in SQL.
        var sent = (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM notifications
            WHERE recipient = {email} AND created_at > {since}
              AND (template_key = {AccountExistsTemplate} OR (template_key = 'otp' AND jsonb_exists(payload, {SignupMarker})))
            """).ToListAsync(ct)).Single();
        return sent < SignupEmailsPerDay;
    }

    /// <summary>Marks a sign-up's code email (payload key), so the per-address daily cap counts sign-up emails, not code sign-ins.</summary>
    private const string SignupMarker = "signup";

    /// <summary>
    /// Checks a password typed to prove an account, counting a wrong one toward the lockout (as sign-in does). A locked account's check
    /// fails whatever was typed, so a lockout can't be used to test passwords.
    /// </summary>
    private async Task<bool> CheckPasswordCountedAsync(AppUser user, string password)
    {
        if (await users.IsLockedOutAsync(user)) return false;
        if (await users.CheckPasswordAsync(user, password)) return true;
        await users.AccessFailedAsync(user);
        return false;
    }

    private void Welcome(AppUser user, Tenant t) =>
        notifications.Email(user.Email!, "welcome", new() { ["name"] = user.FullName, ["storeName"] = t.Name, ["slug"] = t.Slug }, t.Id, user.Id);

    /// <summary>The welcome held back at an unconfirmed sign-up: one per business the new owner signed up, sent once the code proves the mailbox.</summary>
    private async Task WelcomeOwnedBusinessesAsync(AppUser user, CancellationToken ct)
    {
        var owned = await db.Memberships.IgnoreQueryFilters().Where(m => m.UserId == user.Id && m.Role == MemberRole.Owner)
            .Select(m => m.Tenant!).ToListAsync(ct);
        foreach (var t in owned) Welcome(user, t);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A new account for a password sign-up: checked against the password rules (so the sign-up form shows them), but created with no
    /// password and an unconfirmed email. <see cref="ConfirmSignupAsync"/> sets the password once the emailed code is entered.
    /// </summary>
    private async Task<AppUser> CreateUnconfirmedAsync(string fullName, string email, string password)
    {
        var user = new AppUser { FullName = fullName.Trim(), Email = email, UserName = email };
        await ValidateNewPasswordAsync(user, password);
        user.PendingPasswordHash = users.PasswordHasher.HashPassword(user, password);
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            var errors = created.Errors.Select(e => e.Description).ToArray();
            throw new BadRequestException(errors.FirstOrDefault() ?? "Could not create the account.",
                new Dictionary<string, string[]> { ["email"] = errors });
        }
        return user;
    }

    /// <summary>400 on <c>password</c> with the password rules' sentences, without setting anything.</summary>
    private async Task ValidateNewPasswordAsync(AppUser user, string password)
    {
        if (await NewPasswordErrorAsync(user, password) is { } error) throw error;
    }

    private async Task<BadRequestException?> NewPasswordErrorAsync(AppUser user, string password)
    {
        var errors = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, password);
            if (!result.Succeeded) errors.AddRange(result.Errors.Select(e => e.Description));
        }
        return errors.Count > 0 ? new BadRequestException(errors[0], new Dictionary<string, string[]> { ["password"] = [.. errors] }) : null;
    }

    /// <summary>True when the account has a password and it is this one.</summary>
    private async Task<bool> PasswordIsAsync(AppUser user, string password) =>
        await users.HasPasswordAsync(user) && await users.CheckPasswordAsync(user, password);

    /// <summary>Whoever proved the mailbox sets the password: the account's password becomes <paramref name="password"/> (kept when it already is).</summary>
    private async Task SetProvenPasswordAsync(AppUser user, string password)
    {
        if (await PasswordIsAsync(user, password)) return;
        await ValidateNewPasswordAsync(user, password);
        if (await users.HasPasswordAsync(user)) await users.RemovePasswordAsync(user);
        var added = await users.AddPasswordAsync(user, password);
        if (!added.Succeeded)
        {
            var errors = added.Errors.Select(e => e.Description).ToArray();
            throw new BadRequestException(errors.FirstOrDefault() ?? "Choose a different password.", new Dictionary<string, string[]> { ["password"] = errors });
        }
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        if (user.PendingPasswordHash is not null)
        {
            user.PendingPasswordHash = null;
            await users.UpdateAsync(user);
        }
    }

    /// <summary>Ends everything issued before the mailbox was proved: rotates the security stamp and revokes every refresh token.</summary>
    private async Task EndEarlierSessionsAsync(AppUser user, CancellationToken ct)
    {
        await users.UpdateSecurityStampAsync(user);
        var now = clock.GetUtcNow();
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>
    /// Finishes a password sign-up (<c>POST /api/auth/signup/confirm</c>, and each customer route's <c>/signup/confirm</c>). The password is
    /// checked against the rules before the code is used, so a refused password leaves the code to try again. The code proves the mailbox:
    /// a never-confirmed account takes this password (whoever proves the mailbox sets it), is confirmed, and anything issued before it ends.
    /// An account that is already confirmed keeps its password; the code only signs it in. Then a session: the business of <c>Product</c>, or
    /// a customer session (<paramref name="customer"/>).
    /// </summary>
    public async Task<AuthResponse> ConfirmSignupAsync(ConfirmSignupRequest r, bool customer, CancellationToken ct)
    {
        var email = r.Email.Trim().ToLowerInvariant();
        // A password that breaks the rules is let through only when it is the account's own (an account from before codes at sign-up keeps
        // its older, shorter password); that check counts a wrong password toward the lockout, so this can't be used to test passwords.
        if (await users.FindByEmailAsync(email) is { EmailConfirmed: false } pending && await NewPasswordErrorAsync(pending, r.Password) is { } weak
            && !(await users.HasPasswordAsync(pending) && await CheckPasswordCountedAsync(pending, r.Password)))
            throw weak;
        // Only an emailed code confirms a sign-up (a texted one proves the phone, not the mailbox).
        var (user, _) = await ConsumeCodeAsync(new OtpVerifyRequest(email, r.Code), ct, emailedOnly: true);
        if (!user.EmailConfirmed)
        {
            await SetProvenPasswordAsync(user, r.Password);
            await ConfirmEmailAsync(user);
            await EndEarlierSessionsAsync(user, ct);
            if (!customer) await WelcomeOwnedBusinessesAsync(user, ct);
        }
        if (!customer) return await LoginUserAsync(user, r.Product, ct);
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);
        return await IssueAsync(user, null, null, ct);
    }

    /// <summary>
    /// Security pass: the password typed at an unfinished sign-up is remembered (hashed) so password login can tell its typist "confirm your
    /// email first" and anyone else the generic failure. Checked against the password rules first, as the sign-up's answer shows them.
    /// </summary>
    private async Task SetPendingPasswordAsync(AppUser user, string password)
    {
        await ValidateNewPasswordAsync(user, password);
        user.PendingPasswordHash = users.PasswordHasher.HashPassword(user, password);
        await users.UpdateAsync(user);
    }

    private static string? dummyHash;

    /// <summary>
    /// Hashes the typed password against a throwaway hash, so an unknown or locked account takes as long to answer as a wrong password does
    /// (the password hasher is deliberately slow; skipping it would show which emails have accounts).
    /// </summary>
    internal static void SpendHashTime(UserManager<AppUser> users, string password)
    {
        var dummy = new AppUser { FullName = "", Email = "", UserName = "" };
        dummyHash ??= users.PasswordHasher.HashPassword(dummy, Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)));
        users.PasswordHasher.VerifyHashedPassword(dummy, dummyHash, password);
    }

    /// <summary>
    /// Security pass: the password is checked before anything about the account is told. An unknown email, a student's address, a wrong
    /// password and a locked account all answer <see cref="InvalidLogin"/> after the same hashing work. Only someone who typed an unfinished
    /// sign-up's own password is told 403 <see cref="ConfirmEmailFirst"/>. Accounts from before codes at sign-up (a password, never confirmed)
    /// keep password login (ruling, final fix pass B). Wrong passwords count toward the lockout.
    /// </summary>
    private async Task<AppUser> CheckLoginAsync(LoginRequest r)
    {
        var user = await users.FindByEmailAsync(r.Email.Trim().ToLowerInvariant());
        // Students sign in on their school's page.
        if (user is null || StudentLogins.IsStudentEmail(user.Email) || await users.IsLockedOutAsync(user))
        {
            SpendHashTime(users, r.Password);
            throw InvalidLogin();
        }
        if (!await users.HasPasswordAsync(user))
        {
            var typedSignupPassword = user.PendingPasswordHash is { } pending
                && users.PasswordHasher.VerifyHashedPassword(user, pending, r.Password) != PasswordVerificationResult.Failed;
            if (!typedSignupPassword) SpendHashTime(users, r.Password);
            if (!user.EmailConfirmed && typedSignupPassword) throw new EmailUnconfirmedException();
            await users.AccessFailedAsync(user);
            throw InvalidLogin();
        }
        if (!await users.CheckPasswordAsync(user, r.Password))
        {
            await users.AccessFailedAsync(user);
            throw InvalidLogin();
        }
        await users.ResetAccessFailedCountAsync(user);
        return user;
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest r, CancellationToken ct) =>
        await LoginUserAsync(await CheckLoginAsync(r), r.Product, ct);

    public async Task<AuthResponse> RefreshAsync(RefreshRequest r, CancellationToken ct)
    {
        var hash = Codes.Sha256(r.RefreshToken);
        var token = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct) ?? throw Unauthorized();
        var now = clock.GetUtcNow();
        if (token.RevokedAt is not null) await EndAllSessionsForReuseAsync(token.UserId, now, ct);
        if (token.ExpiresAt <= now) throw Unauthorized();

        var user = await users.FindByIdAsync(token.UserId.ToString()) ?? throw Unauthorized();
        Tenant? business = null;
        MemberRole? role = null;
        if (token.TenantId != Guid.Empty) // else a learner session
        {
            var membership = await db.Memberships.IgnoreQueryFilters().Include(m => m.Tenant)
                .FirstOrDefaultAsync(m => m.UserId == user.Id && m.TenantId == token.TenantId && m.Status == MembershipStatus.Active, ct)
                ?? throw Unauthorized();
            if (membership.Tenant!.Status != TenantStatus.Active) throw Suspended();
            (business, role) = (membership.Tenant, membership.Role);
        }

        // Security pass: the token is revoked in one conditional update, so two requests with it can't both rotate it. The one that finds it
        // already revoked is a reuse: every session ends, as above.
        if (await db.RefreshTokens.Where(t => t.Id == token.Id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct) == 0)
            await EndAllSessionsForReuseAsync(token.UserId, now, ct);
        return await IssueAsync(user, business, role, ct, replacingId: token.Id);
    }

    /// <summary>A rotated refresh token was used again: assume it was stolen, end every session for the user, and answer 401.</summary>
    private async Task EndAllSessionsForReuseAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        throw Unauthorized();
    }

    public async Task LogoutAsync(RefreshRequest r, CancellationToken ct)
    {
        var hash = Codes.Sha256(r.RefreshToken);
        await db.RefreshTokens.Where(t => t.TokenHash == hash && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, clock.GetUtcNow()), ct);
    }

    /// <summary>Emails a 6-digit login code. Always succeeds so the response never reveals whether an email is registered.</summary>
    public async Task RequestOtpAsync(OtpRequest r, CancellationToken ct)
    {
        var email = r.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email);
        if (user is null || StudentLogins.IsStudentEmail(user.Email)) return; // a student's address is never emailed

        if (!await AddCodeAsync(user, email, r.Product, ct)) return;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Wave 4 (paid SMS): "SMS me the code" for when the emailed code didn't arrive. Only queues the request (<see cref="SmsCodeQueue"/>), so
    /// the endpoint does the same work, and takes the same time, whatever the account; <see cref="SendOtpBySmsAsync"/> does the rest.
    /// </summary>
    public void RequestOtpBySms(OtpRequest r)
    {
        if (sms.Enabled) smsCodes.Enqueue(r);
    }

    /// <summary>
    /// Texts a new 6-digit sign-in code (paid by the platform) to the account's phone. Only to an account whose phone was confirmed with a
    /// texted code and whose email is confirmed, so a code never goes to a number nobody proved. Does nothing, silently, when SMS is off, the
    /// account doesn't exist, has no confirmed phone or email, or reached the code limits (3 codes in 10 minutes,
    /// <see cref="Saas.Application.Sms.SmsOptions.SignInCodesPerHour"/> texts an hour). The limits are claimed under a per-account advisory
    /// lock, so requests at once (several servers) can't share one count. The code is recorded as texted: using it never confirms the email.
    /// </summary>
    public async Task SendOtpBySmsAsync(OtpRequest r, CancellationToken ct)
    {
        if (!sms.Enabled) return;
        var email = r.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email);
        if (user is null || StudentLogins.IsStudentEmail(user.Email) || string.IsNullOrWhiteSpace(user.PhoneNumber)
            || !user.PhoneNumberConfirmed || !user.EmailConfirmed) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(SmsCodeLockKey(user.Id), ct);
        var now = clock.GetUtcNow();
        if (await db.OtpCodes.CountAsync(o => o.Target == email && o.Purpose == OtpPurpose && o.CreatedAt > now.AddMinutes(-10), ct) >= 3) return;
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var product = Known(r.Product) ?? await AccountProductAsync(db, user.Id, ct);
        if (!await sms.SignInCodeAsync(user, code, Products.Brand(product), ct)) return;
        db.OtpCodes.Add(new OtpCode
        {
            Target = email, Purpose = OtpPurpose, CodeHash = HashOtp(email, code), ExpiresAt = now.AddMinutes(10), Channel = OtpChannel.Sms,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static long SmsCodeLockKey(Guid userId) => BitConverter.ToInt64(userId.ToByteArray(), 0) ^ 0x05_C0DE_5A15;

    /// <summary>
    /// Adds a 6-digit code for <paramref name="email"/> and queues the "otp" email (saved with the caller's next save). The code serves both
    /// a code sign-in and a sign-up's confirmation. False, and nothing added, when 3 codes went out in the last 10 minutes.
    /// </summary>
    private async Task<bool> AddCodeAsync(AppUser user, string email, string? product, CancellationToken ct, bool signup = false)
    {
        var now = clock.GetUtcNow();
        var recent = await db.OtpCodes.CountAsync(o => o.Target == email && o.Purpose == OtpPurpose && o.CreatedAt > now.AddMinutes(-10), ct);
        if (recent >= 3) return false;
        // A sign-up's code counts toward the address's daily cap on sign-up emails (security pass), so sign-ups can't flood a mailbox.
        if (signup && !await SignupEmailAllowedAsync(email, ct)) return false;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        db.OtpCodes.Add(new OtpCode { Target = email, Purpose = OtpPurpose, CodeHash = HashOtp(email, code), ExpiresAt = now.AddMinutes(10) });
        var payload = new Dictionary<string, string> { ["name"] = user.FullName, ["code"] = code };
        if (signup) payload[SignupMarker] = "true";
        if ((Known(product) ?? await AccountProductAsync(db, user.Id, ct)) is { } p) payload["product"] = p;
        notifications.Email(email, "otp", payload, userId: user.Id);
        return true;
    }

    private static string? Known(string? product) =>
        product?.Trim().ToLowerInvariant() is { } p && Products.All.Contains(p) ? p : null;

    /// <summary>
    /// The product an account's emails speak for when the page that asked didn't say: its only business product, else the customer portal it
    /// is linked to (CareLink patient, SchoolLink parent). Null for an account on several products or none (the email says LinkSuite).
    /// </summary>
    internal static async Task<string?> AccountProductAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var products = await db.Memberships.IgnoreQueryFilters().Where(m => m.UserId == userId).Select(m => m.Tenant!.Product).Distinct().Take(2).ToListAsync(ct);
        if (products.Count > 0) return products.Count == 1 ? products[0] : null;
        if (await db.PatientLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == userId, ct)) return Products.Care;
        if (await db.Guardians.IgnoreQueryFilters().AnyAsync(g => g.UserId == userId, ct)) return Products.School;
        return null;
    }

    public async Task<AuthResponse> VerifyOtpAsync(OtpVerifyRequest r, CancellationToken ct)
    {
        var (user, channel) = await ConsumeCodeAsync(r, ct);
        // Rulings (Task 15 fix rounds 3 and 4, R2 and R3): the email is confirmed only once a membership is found (a refused business sign-in
        // leaves the account unconfirmed), and a first confirmation of an account from before codes at sign-up takes it over here too
        // (password removed, stamp rotated, refresh tokens revoked) before the session is issued (final fix pass B: legacy accounts only).
        // A texted code proves the phone, not the mailbox: it confirms nothing and takes nothing over.
        return await LoginUserAsync(user, r.Product, ct, beforeIssue: async () =>
        {
            if (channel != OtpChannel.Email) return;
            var legacy = await IsLegacyUnconfirmedAsync(user);
            if (await ConfirmEmailAsync(user) && legacy) await TakeOverForMailboxOwnerAsync(user, ct);
        });
    }

    /// <summary>Signs in with an emailed (or texted) code to a customer session (no business attached), as parents and learners use.</summary>
    public async Task<AuthResponse> CustomerVerifyOtpAsync(OtpVerifyRequest r, CancellationToken ct)
    {
        var (user, channel) = await ConsumeCodeAsync(r, ct);
        if (channel == OtpChannel.Email)
        {
            var legacy = await IsLegacyUnconfirmedAsync(user);
            if (await ConfirmEmailAsync(user) && legacy) await TakeOverForMailboxOwnerAsync(user, ct);
        }
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);
        return await IssueAsync(user, null, null, ct);
    }

    /// <summary>
    /// An account from before codes at sign-up (final fix pass B): never confirmed, yet it has a password. Since then a sign-up has no
    /// password until its code is entered, and every route that sets one (sign-up confirm, reset, team invite) confirms the email too.
    /// </summary>
    private async Task<bool> IsLegacyUnconfirmedAsync(AppUser user) => !user.EmailConfirmed && await users.HasPasswordAsync(user);

    /// <summary>
    /// Ruling (Task 15 fix round 2, R1; scoped by final fix pass B to accounts that existed unconfirmed before codes at sign-up): the first
    /// code sign-in proves the mailbox, so whoever set up the account before (perhaps someone who only knew the address) loses it. The
    /// password is removed, the security stamp rotated and every refresh token revoked. The mailbox's owner can set a password again (a reset).
    /// Access tokens issued before <see cref="AppUser.EmailConfirmedAt"/> are refused by the patient portal. A sign-up made since then has no
    /// password before its code, so this never fires on it, and a confirmed account's password is never removed.
    /// </summary>
    private async Task TakeOverForMailboxOwnerAsync(AppUser user, CancellationToken ct)
    {
        if (await users.HasPasswordAsync(user)) await users.RemovePasswordAsync(user);
        await EndEarlierSessionsAsync(user, ct);
    }

    /// <summary>
    /// Checks and uses the sign-in code; the account it was sent to and where the code went (<see cref="OtpChannel"/>). Confirms nothing (see
    /// <see cref="ConfirmEmailAsync"/>). <paramref name="emailedOnly"/>: only an emailed code counts (a sign-up's confirmation).
    /// </summary>
    private async Task<(AppUser User, OtpChannel Channel)> ConsumeCodeAsync(OtpVerifyRequest r, CancellationToken ct, bool emailedOnly = false)
    {
        var email = r.Email.Trim().ToLowerInvariant();
        var now = clock.GetUtcNow();
        var invalid = new BadRequestException("That code is wrong or has expired. Request a new one.");
        // Security pass: after FailedCodesPerDay wrong codes in a day, code sign-in stops for the address until the day is over (the same
        // answer as a wrong code, so the cap says nothing about whether the account exists).
        if (await FailedCodesTodayAsync(db, email, OtpPurpose, now, ct) >= FailedCodesPerDay) throw invalid;
        var otp = await db.OtpCodes.AsNoTracking()
            .Where(o => o.Target == email && o.Purpose == OtpPurpose && o.UsedAt == null && o.ExpiresAt > now && (!emailedOnly || o.Channel == OtpChannel.Email))
            .OrderByDescending(o => o.CreatedAt).FirstOrDefaultAsync(ct);
        if (otp is null || otp.Attempts >= MaxCodeAttempts) throw invalid;
        await SpendCodeAttemptAsync(db, otp, HashOtp(email, r.Code.Trim()), now, invalid, ct);
        return (await users.FindByEmailAsync(email) ?? throw invalid, otp.Channel);
    }

    public const int MaxCodeAttempts = 5;
    /// <summary>Wrong one-time codes one address may enter in a day (rolling 24 hours) before code sign-in stops for it.</summary>
    public const int FailedCodesPerDay = 20;

    /// <summary>Wrong codes entered for <paramref name="target"/> in the last 24 hours: every counted try, less the ones that were right.</summary>
    internal static async Task<int> FailedCodesTodayAsync(AppDbContext db, string target, string purpose, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-1);
        var codes = db.OtpCodes.Where(o => o.Target == target && o.Purpose == purpose && o.CreatedAt > since);
        return await codes.SumAsync(o => o.Attempts, ct) - await codes.CountAsync(o => o.UsedAt != null, ct);
    }

    /// <summary>
    /// Security pass: one try at <paramref name="otp"/>. The try is counted in one conditional update (<c>attempts &lt; max AND used_at IS
    /// NULL</c>), so guesses sent at once can't share one read of the count, and a right code is spent in another (<c>used_at IS NULL</c>), so
    /// two requests with it can't both go on. Throws <paramref name="invalid"/> when the try isn't counted, the code is wrong, or it was spent.
    /// </summary>
    internal static async Task SpendCodeAttemptAsync(AppDbContext db, OtpCode otp, string typedHash, DateTimeOffset now, Exception invalid, CancellationToken ct)
    {
        await CountCodeAttemptAsync(db, otp, invalid, ct);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(otp.CodeHash), Encoding.UTF8.GetBytes(typedHash))) throw invalid;
        await SpendCodeAsync(db, otp, now, invalid, ct);
    }

    /// <summary>Counts one try at <paramref name="otp"/> (see <see cref="SpendCodeAttemptAsync"/>); throws <paramref name="invalid"/> when it can't be counted.</summary>
    internal static async Task CountCodeAttemptAsync(AppDbContext db, OtpCode otp, Exception invalid, CancellationToken ct)
    {
        var counted = await db.OtpCodes.Where(o => o.Id == otp.Id && o.Attempts < MaxCodeAttempts && o.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, o => o.Attempts + 1), ct);
        if (counted == 0) throw invalid;
    }

    /// <summary>Spends a code that was answered right; throws <paramref name="invalid"/> when another request spent it first.</summary>
    internal static async Task SpendCodeAsync(AppDbContext db, OtpCode otp, DateTimeOffset now, Exception invalid, CancellationToken ct)
    {
        if (await db.OtpCodes.Where(o => o.Id == otp.Id && o.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.UsedAt, now), ct) == 0)
            throw invalid;
    }

    /// <summary>
    /// Marks the email confirmed (a used code proves the mailbox) and records <see cref="AppUser.EmailConfirmedAt"/> when it has none yet.
    /// True when this is the first confirmation.
    /// </summary>
    private async Task<bool> ConfirmEmailAsync(AppUser user)
    {
        var first = !user.EmailConfirmed;
        if (first || user.EmailConfirmedAt is null)
        {
            user.EmailConfirmed = true;
            user.EmailConfirmedAt ??= clock.GetUtcNow();
            await users.UpdateAsync(user);
        }
        return first;
    }

    public async Task<MeResponse> MeAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw Unauthorized();
        var role = await access.ActiveRoleAsync(user.Id, ct);
        if (tenant.TenantId is not { } tenantId) return new MeResponse(ToDto(user, role), null);
        var m = await db.Memberships.Include(x => x.Tenant).FirstOrDefaultAsync(x => x.UserId == userId && x.TenantId == tenantId, ct)
            ?? throw Unauthorized();
        return new MeResponse(ToDto(user, role), new TenantDto(m.TenantId, m.Tenant!.Name, m.Tenant.Slug, m.Role, m.Tenant.Product));
    }

    // Team invitations

    public async Task<InvitePreview> GetInviteAsync(string token, CancellationToken ct)
    {
        var invite = await FindInviteAsync(token, ct);
        var business = await db.Tenants.Where(t => t.Id == invite.TenantId).Select(t => new { t.Name, t.Product }).FirstAsync(ct);
        var name = business.Name;
        var roleLabel = business.Product == Products.Care ? Saas.Application.Care.CareStaff.RoleLabel(invite.Role, invite.ClinicalRole) : null;
        var expired = invite.AcceptedAt is not null || invite.ExpiresAt <= clock.GetUtcNow();
        // An unfinished sign-up (never confirmed, no password yet) is not an account to prove with a password: the page asks for a name and
        // a new password, as for someone new.
        var account = await users.FindByEmailAsync(invite.Email);
        var hasAccount = account is not null && (account.EmailConfirmed || await users.HasPasswordAsync(account));
        return new InvitePreview(name, invite.Email, invite.Role, hasAccount, expired, roleLabel);
    }

    /// <summary>
    /// Joins the business the invite is for. Someone with a confirmed account proves it with their password; anyone else creates an
    /// account, and clicking the emailed link confirms their email. Final fix pass B: the emailed link proves the mailbox, so an address with
    /// an unconfirmed account (an unfinished sign-up, or one from before codes at sign-up) is confirmed here and takes the invitee's password;
    /// anything issued to it before ends.
    /// </summary>
    public async Task<AuthResponse> AcceptInviteAsync(string token, AcceptInviteRequest r, CancellationToken ct)
    {
        var invite = await FindInviteAsync(token, ct);
        if (invite.AcceptedAt is not null || invite.ExpiresAt <= clock.GetUtcNow())
            throw new BadRequestException("This invitation has expired or was already used. Ask for a new one.");
        if (!await db.Tenants.AnyAsync(t => t.Id == invite.TenantId && t.Status == TenantStatus.Active, ct)) throw Suspended();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await users.FindByEmailAsync(invite.Email);
        if (user is { EmailConfirmed: true })
        {
            if (await users.IsLockedOutAsync(user) || !await users.CheckPasswordAsync(user, r.Password))
            {
                if (!await users.IsLockedOutAsync(user)) await users.AccessFailedAsync(user);
                throw BadRequestException.Field("password", "That password is not right for this email.");
            }
        }
        else if (user is not null)
        {
            await SetProvenPasswordAsync(user, r.Password);
            if (!string.IsNullOrWhiteSpace(r.FullName)) user.FullName = r.FullName.Trim();
            await ConfirmEmailAsync(user);
            await EndEarlierSessionsAsync(user, ct);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(r.FullName)) throw BadRequestException.Field("fullName", "Enter your name.");
            user = new AppUser { FullName = r.FullName.Trim(), Email = invite.Email, UserName = invite.Email, EmailConfirmed = true, EmailConfirmedAt = clock.GetUtcNow() };
            var created = await users.CreateAsync(user, r.Password);
            if (!created.Succeeded)
            {
                var errors = created.Errors.Select(e => e.Description).ToArray();
                throw new BadRequestException(errors.FirstOrDefault() ?? "Could not create the account.",
                    new Dictionary<string, string[]> { ["password"] = errors });
            }
        }

        tenant.SetTenant(invite.TenantId);
        var membership = await db.Memberships.FirstOrDefaultAsync(m => m.UserId == user.Id, ct);
        if (membership is null)
        {
            membership = new Membership { UserId = user.Id, Role = invite.Role, InvitedBy = invite.InvitedBy };
            db.Memberships.Add(membership);
        }
        membership.Status = MembershipStatus.Active;
        invite.AcceptedAt = clock.GetUtcNow();
        var t = await db.Tenants.FirstAsync(x => x.Id == invite.TenantId, ct);
        // A school member gets their staff profile as soon as they join.
        if (t.Product == Saas.Application.Billing.Products.School && !await db.StaffProfiles.AnyAsync(p => p.MembershipId == membership.Id, ct))
            db.StaffProfiles.Add(new Saas.Domain.School.StaffProfile
            {
                TenantId = t.Id, MembershipId = membership.Id, UserId = user.Id,
                JobTitle = Saas.Application.School.StaffService.DefaultJobTitle(membership.Role),
            });
        // A clinic member gets their staff profile, with the clinical role the invite carried, as soon as they join.
        if (t.Product == Saas.Application.Billing.Products.Care)
            await Saas.Application.Care.CareStaff.AddProfileOnJoinAsync(db, t.Id, membership, invite.ClinicalRole, ct);
        await db.SaveChangesAsync(ct);

        var response = await IssueAsync(user, t, membership.Role, ct);
        await tx.CommitAsync(ct);
        return response;
    }

    private async Task<Invitation> FindInviteAsync(string token, CancellationToken ct)
    {
        var hash = TeamService.HashToken(token);
        return await db.Invitations.IgnoreQueryFilters().FirstOrDefaultAsync(i => i.TokenHash == hash, ct)
            ?? throw new NotFoundException("Invitation");
    }

    // Several businesses per user

    public async Task<IReadOnlyList<BusinessChoice>> BusinessesAsync(Guid userId, CancellationToken ct)
    {
        var currentId = tenant.TenantId ?? throw Unauthorized();
        var product = await db.Tenants.Where(t => t.Id == currentId).Select(t => t.Product).FirstAsync(ct);
        return await db.Memberships.IgnoreQueryFilters()
            .Where(m => m.UserId == userId && m.Status == MembershipStatus.Active && m.Tenant!.Product == product
                && m.Tenant.Status == TenantStatus.Active)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new BusinessChoice(m.TenantId, m.Tenant!.Name, m.Role, m.TenantId == currentId))
            .ToListAsync(ct);
    }

    /// <summary>The most businesses one account may own on one product (a guard against scripted sign-ups, not a plan limit).</summary>
    public const int MaxOwnedPerProduct = 10;

    /// <summary>
    /// Wave 3: a signed-in owner starts another business (of this product, or another) under the same sign-in. It is set up exactly like
    /// a sign-up of that product (the product's provisioner, the owner's membership, the welcome email) and starts on the product's
    /// default (free) plan, since plans belong to a business. The answer is a session for the new business, so the app switches to it.
    /// Call it on a fresh scope (see the endpoint): this request's tenant is already set to <paramref name="currentId"/> and a request never
    /// changes tenant, so the new business is written through its own tenant context and database context.
    /// </summary>
    public Task<AuthResponse> AddBusinessAsync(Guid userId, Guid currentId, AddBusinessRequest r, CancellationToken ct) =>
        AddBusinessCoreAsync(userId, currentId, r, null, (user, t) => IssueAsync(user, t, MemberRole.Owner, ct), ct);

    /// <summary>
    /// Wave 4 multi-branch: starts a branch business exactly as <see cref="AddBusinessAsync"/> does, but issues no session (the owner stays
    /// in the head office). <paramref name="beforeCommit"/> runs once the business is saved, inside the same transaction and as the new
    /// business, so the group join (and its limit) and the setup copy succeed or fail with it. Call it on a fresh scope, as AddBusinessAsync.
    /// </summary>
    public Task<Guid> AddBranchBusinessAsync(Guid userId, Guid currentId, AddBusinessRequest r, Func<Tenant, Task> beforeCommit, CancellationToken ct) =>
        AddBusinessCoreAsync(userId, currentId, r, beforeCommit, (_, t) => Task.FromResult(t.Id), ct);

    private async Task<T> AddBusinessCoreAsync<T>(Guid userId, Guid currentId, AddBusinessRequest r, Func<Tenant, Task>? beforeCommit,
        Func<AppUser, Tenant, Task<T>> finish, CancellationToken ct)
    {
        var current = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == currentId, ct);
        var product = string.IsNullOrWhiteSpace(r.Product) ? current.Product : r.Product.Trim().ToLowerInvariant();
        var provisioner = provisioners.FirstOrDefault(p => p.Product == product)
            ?? throw BadRequestException.Field("product", "Unknown product.");
        // As at sign-up: only a school picks its link; everyone else's is made from the name.
        if (r.SlugKey is { } wanted)
        {
            if (product != Products.School) throw BadRequestException.Field("slug", "Leave the link out. It is made from your business name.");
            if (!Slugs.IsValid(wanted)) throw BadRequestException.Field("slug", Slugs.Rule);
            if (await SlugInUseAsync(wanted, ct)) throw BadRequestException.Field("slug", "That link is taken. Choose another.");
        }
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw Unauthorized();
        var country = string.IsNullOrWhiteSpace(r.Country) ? current.Country : r.Country.Trim().ToUpperInvariant();
        // As at sign-up, an OrderLink store needs a WhatsApp number that can be dialled.
        if (product == Products.WhatsAppOrders && (string.IsNullOrWhiteSpace(r.WhatsappNumber) || PhoneNumbers.Normalize(r.WhatsappNumber, country) is null))
            throw BadRequestException.Field("whatsappNumber", "Enter a valid WhatsApp number.");
        var name = r.Name!.Trim();
        // The provisioners read a sign-up; this is the one the owner would have filled in.
        var signup = new SignupRequest(user.FullName, user.Email!, "", country, product, BusinessName: name, StoreName: name,
            WhatsappNumber: r.WhatsappNumber, AccountKind: r.AccountKind, Slug: r.SlugKey);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One owner adding businesses from two tabs at once: the per-user lock makes the count and the insert one step, so the limit holds.
        await db.LockAsync(BitConverter.ToInt64(userId.ToByteArray(), 8) ^ 0x0B05_1E55, ct);
        var owned = await db.Memberships.IgnoreQueryFilters().CountAsync(m => m.UserId == userId && m.Role == MemberRole.Owner
            && m.Status == MembershipStatus.Active && m.Tenant!.Product == product && m.Tenant.Status != TenantStatus.Closed, ct);
        if (owned >= MaxOwnedPerProduct)
            throw new BadRequestException($"You already own {MaxOwnedPerProduct} businesses on {Products.Brand(product)}, the most one account can. Contact support if you need more.");
        var t = new Tenant
        {
            Name = name,
            Slug = r.SlugKey ?? await AvailableSlugAsync(name, ct),
            Country = country,
            Currency = Countries.Currency(country),
            Timezone = Countries.Timezone(country),
            Product = product,
        };
        db.Tenants.Add(t);
        tenant.SetTenant(t.Id);
        db.Memberships.Add(new Membership { UserId = user.Id, Role = MemberRole.Owner });
        await provisioner.ProvisionAsync(t, signup, user.Id, ct);
        Welcome(user, t);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex) && IsSlugIndex(ex))
        {
            throw r.SlugKey is not null
                ? BadRequestException.Field("slug", "That link is taken. Choose another.")
                : BadRequestException.Field("name", "We couldn't set up a business with that name. Try a slightly different name.");
        }
        if (beforeCommit is not null) await beforeCommit(t);
        var response = await finish(user, t);
        await tx.CommitAsync(ct);
        return response;
    }

    public async Task<AuthResponse> SwitchAsync(Guid userId, SwitchRequest r, CancellationToken ct)
    {
        var choices = await BusinessesAsync(userId, ct);
        if (choices.All(c => c.TenantId != r.TenantId)) throw new ForbiddenException("You are not a member of that business.");
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw Unauthorized();
        var membership = await db.Memberships.IgnoreQueryFilters().Include(m => m.Tenant)
            .FirstAsync(m => m.UserId == userId && m.TenantId == r.TenantId, ct);
        if (membership.Tenant!.Status != TenantStatus.Active) throw Suspended();
        return await IssueAsync(user, membership.Tenant!, membership.Role, ct);
    }

    /// <summary>
    /// Signs in to the user's business. <paramref name="beforeIssue"/> runs once a membership is found and before the session is issued
    /// (the code sign-in confirms the email and, on a first confirmation, takes the account over there).
    /// </summary>
    private async Task<AuthResponse> LoginUserAsync(AppUser user, string? product, CancellationToken ct, Func<Task>? beforeIssue = null)
    {
        var query = db.Memberships.IgnoreQueryFilters().Include(m => m.Tenant)
            .Where(m => m.UserId == user.Id && m.Status == MembershipStatus.Active && m.Tenant!.Status == TenantStatus.Active);
        if (!string.IsNullOrWhiteSpace(product))
        {
            var key = product.Trim().ToLowerInvariant();
            query = query.Where(m => m.Tenant!.Product == key);
        }
        var membership = await query.OrderBy(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        if (membership is null && await db.Memberships.IgnoreQueryFilters().AnyAsync(m => m.UserId == user.Id && m.Status == MembershipStatus.Active
                && m.Tenant!.Status == TenantStatus.Suspended && (string.IsNullOrWhiteSpace(product) || m.Tenant.Product == product.Trim().ToLowerInvariant()), ct))
            throw Suspended();
        if (membership is null)
            throw new BadRequestException(string.IsNullOrWhiteSpace(product)
                ? "This account is not linked to an active business."
                : "You don't have an account for this product yet. Sign up with the same email to add it.");
        if (beforeIssue is not null) await beforeIssue();
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);
        return await IssueAsync(user, membership.Tenant!, membership.Role, ct);
    }

    // Learners (courses): accounts with no business attached

    /// <summary>
    /// A customer sign-up (learners, parents, patients, home-seekers). Final fix pass B: no session; a 6-digit code is emailed at once and the
    /// account is usable once it is entered at the route's <c>/signup/confirm</c> (<see cref="ConfirmSignupAsync"/>). An address whose account
    /// was never confirmed gets the same answer and a new code (whoever enters it sets the password). A confirmed one gets the same answer too
    /// and the account is emailed a notice instead (security pass: the answer never says whether an account exists).
    /// </summary>
    public async Task<SignupPending> LearnerSignupAsync(LearnerSignupRequest r, string product, CancellationToken ct)
    {
        var email = r.Email.Trim().ToLowerInvariant();
        if (StudentLogins.IsStudentEmail(email)) throw BadRequestException.Field("email", "Enter a valid email address.");
        var user = await users.FindByEmailAsync(email);
        if (user is { EmailConfirmed: true })
        {
            // Security pass: answered as a new sign-up ("check your email"), after the same password rules; the account gets a notice.
            await ValidateNewPasswordAsync(new AppUser { FullName = r.FullName, Email = email, UserName = email }, r.Password);
            await AccountExistsNoticeAsync(user, email, product, ct);
            return new SignupPending(email);
        }
        if (user is null) user = await CreateUnconfirmedAsync(r.FullName, email, r.Password);
        else if (!await users.HasPasswordAsync(user)) await SetPendingPasswordAsync(user, r.Password);
        if (await AddCodeAsync(user, email, product, ct, signup: true)) await db.SaveChangesAsync(ct);
        return new SignupPending(email);
    }

    public async Task<AuthResponse> LearnerLoginAsync(LoginRequest r, CancellationToken ct)
    {
        var user = await CheckLoginAsync(r);
        return await IssueAsync(user, null, null, ct);
    }

    /// <summary>Signs a verified customer in (no business in the token). Used by the student sign-in, which checks the password itself.</summary>
    public async Task<AuthResponse> IssueCustomerAsync(AppUser user, CancellationToken ct)
    {
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);
        return await IssueAsync(user, null, null, ct);
    }

    private static UserDto ToDto(AppUser user, PlatformRole? role) => new(user.Id, user.FullName, user.Email!, role is not null, role?.ToString());

    /// <summary>Issues tokens for a business (tenant) session, or a learner session when <paramref name="t"/> is null.</summary>
    private async Task<AuthResponse> IssueAsync(AppUser user, Tenant? t, MemberRole? role, CancellationToken ct, Guid? replacingId = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? ""),
            new(JwtRegisteredClaimNames.Name, user.FullName),
        };
        if (t is not null)
        {
            claims.Add(new Claim(AppClaims.Tenant, t.Id.ToString()));
            claims.Add(new Claim(AppClaims.Role, role!.Value.ToString()));
            claims.Add(new Claim(AppClaims.Product, t.Product));
        }
        // Customer sessions never carry admin rights; admins use the admin-panel sign-in (password + emailed code).
        var platformRole = await access.ActiveRoleAsync(user.Id, ct);
        var now = clock.GetUtcNow();
        var expires = now.AddMinutes(_jwt.AccessTokenMinutes);
        var accessToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _jwt.Issuer,
            Audience = _jwt.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(_jwt.Key(), SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity(claims),
        });

        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var stored = new RefreshToken
        {
            UserId = user.Id,
            TenantId = t?.Id ?? Guid.Empty,
            TokenHash = Codes.Sha256(refreshToken),
            ExpiresAt = now.AddDays(_jwt.RefreshTokenDays),
        };
        db.RefreshTokens.Add(stored);
        await db.SaveChangesAsync(ct);
        if (replacingId is { } replaced)
            await db.RefreshTokens.Where(x => x.Id == replaced).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReplacedById, (Guid?)stored.Id), ct);

        return new AuthResponse(accessToken, refreshToken, expires, ToDto(user, platformRole),
            t is null ? null : new TenantDto(t.Id, t.Name, t.Slug, role!.Value, t.Product));
    }

    private async Task<string> AvailableSlugAsync(string name, CancellationToken ct)
    {
        var baseSlug = Slugs.From(name);
        if (baseSlug.Length < 3) baseSlug = $"{baseSlug}-store";
        var slug = baseSlug;
        while (!Slugs.IsValid(slug) || await SlugInUseAsync(slug, ct))
            slug = $"{baseSlug}-{Codes.Random(4).ToLowerInvariant()}";
        return slug;
    }

    /// <summary>
    /// Every product profile is created with the tenant's slug, but a store, booking business, academy or agency can later change its own,
    /// so a slug is free only when no tenant and none of those tables hold it.
    /// </summary>
    private async Task<bool> SlugInUseAsync(string slug, CancellationToken ct) =>
        await db.Tenants.AnyAsync(x => x.Slug == slug, ct)
        || await db.Stores.IgnoreQueryFilters().AnyAsync(s => s.Slug == slug, ct)
        || await db.BookingBusinesses.IgnoreQueryFilters().AnyAsync(b => b.Slug == slug, ct)
        || await db.Academies.IgnoreQueryFilters().AnyAsync(a => a.Slug == slug, ct)
        || await db.AgencyProfiles.IgnoreQueryFilters().AnyAsync(a => a.Slug == slug, ct)
        || await db.SchoolProfiles.IgnoreQueryFilters().AnyAsync(p => p.Slug == slug, ct);

    /// <summary>The signup's link was taken at insert: schools chose it, so they're asked for another; everyone else changes the name it came from.</summary>
    internal static BadRequestException SlugTaken(SignupRequest r) => r.SlugKey is not null
        ? BadRequestException.Field("slug", "That link is taken. Choose another.")
        : BadRequestException.Field(r.BusinessName is not null || r.StoreName is null ? "businessName" : "storeName",
            "We couldn't set up your account with that business name. Try a slightly different name.");

    /// <summary>True when the unique index that failed is a slug index (tenants, stores, school profiles), not some other one.</summary>
    private static bool IsSlugIndex(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is Npgsql.PostgresException p) return p.ConstraintName?.Contains("slug", StringComparison.OrdinalIgnoreCase) == true;
        return false;
    }

    /// <summary>Security pass: a keyed hash (HMAC with the server's secret), so a copy of the database alone can't brute-force live codes.</summary>
    private string HashOtp(string target, string code) => keyedHash.Hash("otp:" + OtpPurpose, $"{target}:{code}");
    private static BadRequestException InvalidLogin() => new("Email or password is incorrect.");
    private static UnauthorizedException Unauthorized() => new();
    public static ForbiddenException Suspended() => new("This business is suspended. Contact support.");
}

public sealed class UnauthorizedException() : AppException("Your session has expired. Please log in again.", 401, "unauthorized");

/// <summary>Final fix pass B: password login for a sign-up whose emailed code was never entered (403 <c>email_unconfirmed</c>).</summary>
public sealed class EmailUnconfirmedException() : AppException(AuthService.ConfirmEmailFirst, 403, "email_unconfirmed");
