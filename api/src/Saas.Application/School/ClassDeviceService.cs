using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.Courses;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.School;

public sealed record SetClassDeviceSignInRequest(bool Enabled);
/// <param name="Code">Four symbols, each 0 to 9: the pictures (or digits) the pupil taps on the class device.</param>
public sealed record SetPictureCodeRequest(IReadOnlyList<int>? Code);
public sealed record PupilCodeDto(Guid StudentId, bool HasCode);
/// <param name="NeedsNewCode">Locked out twice: only a new code from the teacher lets the pupil sign in again.</param>
public sealed record ClassDevicePupilDto(Guid StudentId, string FirstName, string LastName, bool HasCode, DateTimeOffset? LockedUntil, bool NeedsNewCode = false);
public sealed record ClassDeviceDto(Guid Id, string? Label, DateTimeOffset RegisteredAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastSeenAt);
public sealed record ClassDeviceSettingsDto(
    Guid ClassId, string ClassName, bool Enabled, bool Allowed, IReadOnlyList<ClassDevicePupilDto> Pupils, IReadOnlyList<ClassDeviceDto> Devices);
public sealed record ClassDeviceLinkDto(string Code, DateTimeOffset ExpiresAt);

public sealed record RegisterClassDeviceRequest(string? Code, string? Label);
public sealed record ClassDeviceRegisteredDto(string DeviceToken, string ClassName, string SchoolName, DateTimeOffset ExpiresAt);
public sealed record DevicePupilDto(Guid StudentId, string FirstName, string? PhotoUrl);
public sealed record ClassDeviceViewDto(string ClassName, string SchoolName, DateTimeOffset ExpiresAt, IReadOnlyList<DevicePupilDto> Pupils);
public sealed record PupilSignInRequest(Guid StudentId, IReadOnlyList<int>? Code);
public sealed record PupilSignedInDto(string PupilToken, string FirstName, DateTimeOffset ExpiresAt);
public sealed record PupilMeDto(string FirstName, string ClassName, string SchoolName, DateTimeOffset ExpiresAt, bool PlayEnabled);

/// <summary>A class device or pupil session that is missing, ended, expired or not for this class: sign in again.</summary>
public sealed class ClassDeviceSignedOutException(string message) : AppException(message, 401, "device_signed_out");

/// <summary>A pupil after too many wrong codes.</summary>
public sealed class PupilLockedException() : AppException(ClassDeviceService.Locked, 409, "pupil_locked");

/// <summary>The pupil signed in on a class device, with where they play from.</summary>
public sealed record DevicePupil(Guid DeviceId, PlayPlace Place, string FirstName);

/// <summary>
/// Wave 4 nursery logins. The class teacher (or leadership) turns on class device sign-in for a class whose level has no student logins,
/// gives each pupil a four-picture code, and makes a short-lived, single-use code that registers the school's own device for the class.
/// On that device a pupil picks their name and taps their code; the pupil session works only with that device's token and only for Play.
/// Tokens and codes are stored hashed. The teacher ends a device; turning the class off ends every device of it.
/// </summary>
public sealed class ClassDeviceService(
    IAppDbContext db, ITenantContext tenant, ICurrentUser user, SchoolAccess access, PlayService play, SchoolPhotoSigner signer,
    MediaOptions media, TimeProvider clock, SchoolFeed feed, Platform.PortalFeatureGate features)
{
    /// <summary>Class devices as a whole (feature switches): off for a school refuses its devices (and registering one) with 403 feature_off.</summary>
    public const string DeviceFeature = "school.class_devices";

    public const int CodeLength = 4;
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);
    /// <summary>At this many lockouts (since the code was set or the pupil last signed in) the teacher must set a new code.</summary>
    public const int MaxLockouts = 2;
    /// <summary>Wrong codes one device may send in <see cref="DeviceFailureWindow"/>, whatever the pupils; the last one signs it out.</summary>
    public const int DeviceFailureBudget = 20;
    public static readonly TimeSpan DeviceFailureWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DeviceLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan PupilLifetime = TimeSpan.FromMinutes(60);
    public const int LinkCodeLength = 8;
    public const int MaxLabelLength = 60;

    public const string Bursar = "The bursar does not manage class devices.";
    public const string NotAllowed = "Pupils in this class sign in with their own login, so class device sign-in is not used.";
    public const string TurnOnFirst = "Turn on class device sign-in for this class first.";
    public const string BadCode = "Choose four pictures.";
    public const string BadLink = "This code is not right or has run out. Ask the class teacher for a new one.";
    public const string NoDevice = "This device is not signed in for a class. Ask the class teacher to set it up.";
    public const string NoPupil = "Sign in again.";
    public const string Wrong = "That is not the right code. Try again.";
    public const string Locked = "Too many tries. Ask your teacher to help you sign in.";

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();
    private Guid UserId => user.UserId ?? throw new ForbiddenException();

    // ---------- Staff ----------

    public async Task<ClassDeviceSettingsDto> GetAsync(Guid classId, CancellationToken ct) => await SettingsAsync(await OpenClassAsync(classId, ct), ct);

    /// <summary>Turns class device sign-in on or off. Off ends every device of the class and every pupil session on them.</summary>
    public async Task<ClassDeviceSettingsDto> SetEnabledAsync(Guid classId, SetClassDeviceSignInRequest r, CancellationToken ct)
    {
        var cls = await OpenClassAsync(classId, ct);
        if (r.Enabled && !await AllowedAsync(cls, ct)) throw new BadRequestException(NotAllowed);
        var row = await db.SchoolClasses.FirstAsync(c => c.Id == cls.Id, ct);
        row.DeviceSignInEnabled = r.Enabled;
        if (!r.Enabled) await EndDevicesAsync(db.ClassDevices.Where(d => d.ClassId == cls.Id && d.EndedAt == null), ct);
        await db.SaveChangesAsync(ct);
        return await SettingsAsync(row, ct);
    }

    /// <summary>A new single-use code (8 characters, 10 minutes) that registers one device for the class.</summary>
    public async Task<ClassDeviceLinkDto> CreateLinkAsync(Guid classId, CancellationToken ct)
    {
        var cls = await OpenClassAsync(classId, ct);
        if (!cls.DeviceSignInEnabled) throw new ConflictException(TurnOnFirst, "device_sign_in_off");
        var code = Codes.Random(LinkCodeLength);
        var expires = clock.GetUtcNow().Add(LinkLifetime);
        db.ClassDeviceLinks.Add(new ClassDeviceLink { TenantId = TenantId, ClassId = cls.Id, CodeHash = Codes.Sha256(code), ExpiresAt = expires, CreatedBy = UserId });
        await db.SaveChangesAsync(ct);
        return new ClassDeviceLinkDto(code, expires);
    }

    /// <summary>Ends a device at once, with every pupil session on it. Same access as the class's settings.</summary>
    public async Task<ClassDeviceDto> EndDeviceAsync(Guid deviceId, CancellationToken ct)
    {
        RefuseBursar();
        var device = await db.ClassDevices.FirstOrDefaultAsync(d => d.Id == deviceId, ct) ?? throw new NotFoundException("This device");
        try
        {
            await OpenClassAsync(device.ClassId, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException("This device");
        }
        await EndDevicesAsync(db.ClassDevices.Where(d => d.Id == device.Id && d.EndedAt == null), ct);
        await db.SaveChangesAsync(ct);
        return new ClassDeviceDto(device.Id, device.Label, device.CreatedAt, device.ExpiresAt, device.LastSeenAt);
    }

    /// <summary>
    /// Sets (or changes) a pupil's four-picture code and clears any lockout. The class teacher of the pupil's class this session, or
    /// leadership; the pupil's class must allow device sign-in (no student logins at its level).
    /// </summary>
    public async Task<PupilCodeDto> SetCodeAsync(Guid studentId, SetPictureCodeRequest r, CancellationToken ct)
    {
        RefuseBursar();
        var code = ReadCode(r.Code);
        var classId = await db.Enrolments.AsNoTracking()
            .Where(e => e.StudentId == studentId && db.AcademicSessions.Any(s => s.Id == e.SessionId && s.IsCurrent)
                && db.Students.Any(s => s.Id == e.StudentId && s.Status == StudentStatus.Active))
            .Select(e => (Guid?)e.ClassId).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Student");
        SchoolClass cls;
        try
        {
            cls = await OpenClassAsync(classId, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException("Student");
        }
        if (!await AllowedAsync(cls, ct)) throw new BadRequestException(NotAllowed);

        var row = await db.PupilSignInCodes.FirstOrDefaultAsync(p => p.StudentId == studentId, ct);
        if (row is null)
        {
            row = new PupilSignInCode { TenantId = TenantId, StudentId = studentId, CodeHash = "" };
            db.PupilSignInCodes.Add(row);
        }
        row.CodeHash = HashCode(studentId, code, RandomNumberGenerator.GetHexString(16, lowercase: true));
        row.FailedCount = 0;
        row.Lockouts = 0;
        row.LockedUntil = null;
        row.SetBy = UserId;
        row.SetAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return new PupilCodeDto(studentId, true);
    }

    private async Task<ClassDeviceSettingsDto> SettingsAsync(SchoolClass cls, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var pupils = await (from e in db.Enrolments.AsNoTracking()
                            join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                            where e.ClassId == cls.Id && s.Status == StudentStatus.Active
                            orderby s.FirstName, s.LastName
                            select new
                            {
                                s.Id, s.FirstName, s.LastName,
                                Code = db.PupilSignInCodes.Where(p => p.StudentId == s.Id).Select(p => new { p.LockedUntil, p.Lockouts }).FirstOrDefault(),
                            }).ToListAsync(ct);
        var devices = await db.ClassDevices.AsNoTracking().Where(d => d.ClassId == cls.Id && d.EndedAt == null && d.ExpiresAt > now)
            .OrderByDescending(d => d.CreatedAt).ToListAsync(ct);
        return new ClassDeviceSettingsDto(cls.Id, cls.Name, cls.DeviceSignInEnabled, await AllowedAsync(cls, ct),
            pupils.Select(p => new ClassDevicePupilDto(p.Id, p.FirstName, p.LastName, p.Code is not null,
                p.Code?.LockedUntil is { } until && until > now ? until : null, p.Code is { Lockouts: >= MaxLockouts })).ToList(),
            devices.Select(d => new ClassDeviceDto(d.Id, d.Label, d.CreatedAt, d.ExpiresAt, d.LastSeenAt)).ToList());
    }

    /// <summary>The class, for its class teacher or leadership. Another teacher, or another school's class, is 404; the bursar 403 first.</summary>
    private async Task<SchoolClass> OpenClassAsync(Guid classId, CancellationToken ct)
    {
        RefuseBursar();
        var cls = await db.SchoolClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == classId, ct) ?? throw new NotFoundException("This class");
        if (access.IsLeadership) return cls;
        if (await access.StaffIdAsync(ct) is not { } staffId || cls.ClassTeacherStaffId != staffId) throw new NotFoundException("This class");
        return cls;
    }

    private Task<bool> AllowedAsync(SchoolClass cls, CancellationToken ct) =>
        db.Levels.AsNoTracking().Where(l => l.Id == cls.LevelId).Select(l => !l.HasStudentLogins).FirstAsync(ct);

    private void RefuseBursar()
    {
        if (access.IsBursar) throw new ForbiddenException(Bursar);
    }

    private async Task EndDevicesAsync(IQueryable<ClassDevice> devices, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rows = await devices.ToListAsync(ct);
        var ids = rows.Select(d => d.Id).ToList();
        foreach (var d in rows) d.EndedAt = now;
        foreach (var s in await db.PupilSessions.Where(s => ids.Contains(s.DeviceId) && s.EndedAt == null).ToListAsync(ct)) s.EndedAt = now;
    }

    // ---------- The class device (no account: the device token and the pupil token) ----------

    /// <summary>
    /// Registers this device for the class whose teacher made the code. The code works once, for 10 minutes, and only while the class
    /// has device sign-in on. A wrong, used or expired code, or another school's closed account, all answer the same way.
    /// </summary>
    public async Task<ClassDeviceRegisteredDto> RegisterAsync(RegisterClassDeviceRequest r, CancellationToken ct)
    {
        var code = new string((r.Code ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        var label = (r.Label ?? "").Trim();
        if (label.Length > MaxLabelLength) throw BadRequestException.Field("label", $"Use {MaxLabelLength} characters or fewer.");
        if (code.Length != LinkCodeLength) throw new BadRequestException(BadLink);
        var hash = Codes.Sha256(code);
        var now = clock.GetUtcNow();
        var link = await db.ClassDeviceLinks.IgnoreQueryFilters().FirstOrDefaultAsync(l => l.CodeHash == hash, ct);
        if (link is null || link.UsedAt is not null || link.ExpiresAt <= now) throw new BadRequestException(BadLink);
        if (!await SchoolOpenAsync(link.TenantId, ct)) throw new BadRequestException(BadLink);
        tenant.SetTenant(link.TenantId);
        await features.EnsureAsync(link.TenantId, DeviceFeature, null, ct);
        var cls = await db.SchoolClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == link.ClassId, ct);
        if (cls is null || !cls.DeviceSignInEnabled) throw new BadRequestException(BadLink);

        // Single use: the code is spent in the same save that adds the device, and only if nobody spent it first.
        var spent = await db.ClassDeviceLinks.Where(l => l.Id == link.Id && l.UsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, now), ct);
        if (spent == 0) throw new BadRequestException(BadLink);
        var token = NewToken();
        var device = new ClassDevice
        {
            TenantId = link.TenantId, ClassId = cls.Id, TokenHash = Codes.Sha256(token), Label = label.Length == 0 ? null : label,
            ExpiresAt = now.Add(DeviceLifetime), RegisteredBy = link.CreatedBy, LastSeenAt = now,
        };
        db.ClassDevices.Add(device);
        await db.SaveChangesAsync(ct);
        var school = await db.SchoolProfiles.AsNoTracking().Select(p => p.Name).FirstAsync(ct);
        return new ClassDeviceRegisteredDto(token, cls.Name, school, device.ExpiresAt);
    }

    /// <summary>The class grid on the device: active pupils of the class who have a code, first names and photos only.</summary>
    public async Task<ClassDeviceViewDto> ClassAsync(string? deviceToken, CancellationToken ct)
    {
        var (device, cls) = await DeviceAsync(deviceToken, ct);
        var pupils = await (from e in db.Enrolments.AsNoTracking()
                            join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                            where e.ClassId == cls.Id && s.Status == StudentStatus.Active && db.PupilSignInCodes.Any(p => p.StudentId == s.Id)
                            orderby s.FirstName, s.LastName
                            select new { s.Id, s.FirstName, s.PhotoKey }).ToListAsync(ct);
        var school = await db.SchoolProfiles.AsNoTracking().Select(p => p.Name).FirstAsync(ct);
        return new ClassDeviceViewDto(cls.Name, school, device.ExpiresAt,
            pupils.Select(p => new DevicePupilDto(p.Id, p.FirstName, p.PhotoKey is null ? null : signer.Url(p.Id))).ToList());
    }

    /// <summary>
    /// A pupil of the device's class taps their code. Five wrong tries lock the pupil for 15 minutes (the teacher can set the code again to
    /// clear it). A right code ends any other pupil session on this device and starts one for 60 minutes.
    /// </summary>
    public async Task<PupilSignedInDto> SignInAsync(string? deviceToken, PupilSignInRequest r, CancellationToken ct)
    {
        var (device, cls) = await DeviceAsync(deviceToken, ct);
        var code = ReadCode(r.Code);
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(BitConverter.ToInt64(r.StudentId.ToByteArray(), 0) ^ 0x51C0DE, ct);
        var pupil = await (from e in db.Enrolments.AsNoTracking()
                           join s in db.Students.AsNoTracking() on e.StudentId equals s.Id
                           where e.ClassId == cls.Id && s.Id == r.StudentId && s.Status == StudentStatus.Active
                           select new { s.Id, s.FirstName }).FirstOrDefaultAsync(ct);
        var row = pupil is null ? null : await db.PupilSignInCodes.FirstOrDefaultAsync(p => p.StudentId == pupil.Id, ct);
        if (pupil is null || row is null)
        {
            await CountFailureAsync(device, cls, now, tx, ct);
            await tx.CommitAsync(ct);
            throw new BadRequestException(Wrong);
        }
        if (row.Lockouts >= MaxLockouts || (row.LockedUntil is { } until && until > now)) throw new PupilLockedException();
        if (!Matches(row.CodeHash, pupil.Id, code))
        {
            row.FailedCount++;
            if (row.FailedCount >= MaxFailures)
            {
                // Each lockout is longer to get past: the second one lasts until the teacher sets a new code.
                row.FailedCount = 0;
                row.Lockouts++;
                row.LockedUntil = now.Add(LockFor);
            }
            await db.SaveChangesAsync(ct);
            await CountFailureAsync(device, cls, now, tx, ct);
            await tx.CommitAsync(ct);
            if (row.LockedUntil is { } locked && locked > now) throw new PupilLockedException();
            throw new BadRequestException(Wrong);
        }
        row.FailedCount = 0;
        row.Lockouts = 0;
        row.LockedUntil = null;
        // One child at a time on a device.
        foreach (var s in await db.PupilSessions.Where(s => s.DeviceId == device.Id && s.EndedAt == null).ToListAsync(ct)) s.EndedAt = now;
        var token = NewToken();
        var session = new PupilSession { TenantId = device.TenantId, DeviceId = device.Id, StudentId = pupil.Id, TokenHash = Codes.Sha256(token), ExpiresAt = now.Add(PupilLifetime) };
        db.PupilSessions.Add(session);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new PupilSignedInDto(token, pupil.FirstName, session.ExpiresAt);
    }

    public const string DeviceTooManyWrong = "Too many wrong codes on this device. Ask the class teacher to set it up again.";

    /// <summary>
    /// Counts a wrong code against the device (a window of <see cref="DeviceFailureWindow"/> from its first wrong code). The
    /// <see cref="DeviceFailureBudget"/>th signs the device out with every pupil session on it, tells the class teacher (and the teacher who
    /// registered it) in the app, commits, and answers 401. The atomic update holds the device row, so concurrent wrong codes count once each.
    /// </summary>
    private async Task CountFailureAsync(ClassDevice device, SchoolClass cls, DateTimeOffset now, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        CancellationToken ct)
    {
        var windowStart = now - DeviceFailureWindow;
        await db.ClassDevices.IgnoreQueryFilters().Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.FailedCodes, d => d.FailedSince == null || d.FailedSince <= windowStart ? 1 : d.FailedCodes + 1)
            .SetProperty(d => d.FailedSince, d => d.FailedSince == null || d.FailedSince <= windowStart ? now : d.FailedSince), ct);
        var count = await db.ClassDevices.IgnoreQueryFilters().AsNoTracking().Where(d => d.Id == device.Id).Select(d => d.FailedCodes).FirstAsync(ct);
        if (count < DeviceFailureBudget) return;

        await EndDevicesAsync(db.ClassDevices.Where(d => d.Id == device.Id && d.EndedAt == null), ct);
        var teacher = cls.ClassTeacherStaffId is { } staffId
            ? await db.StaffProfiles.AsNoTracking().Where(p => p.Id == staffId).Select(p => (Guid?)p.UserId).FirstOrDefaultAsync(ct)
            : null;
        var label = device.Label is { Length: > 0 } l ? $"\"{l}\"" : "A class device";
        feed.Notify(new[] { teacher, (Guid?)device.RegisteredBy }.OfType<Guid>(), "school.class_device_signed_out",
            $"{cls.Name}: class device signed out",
            $"{label} for {cls.Name} was signed out after {DeviceFailureBudget} wrong picture codes within an hour. Set it up again when you are ready.",
            "/app/class-devices");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        throw new ClassDeviceSignedOutException(DeviceTooManyWrong);
    }

    public async Task SignOutAsync(string? deviceToken, string? pupilToken, CancellationToken ct)
    {
        var (device, _) = await DeviceAsync(deviceToken, ct);
        if (string.IsNullOrEmpty(pupilToken)) return;
        var hash = Codes.Sha256(pupilToken);
        var session = await db.PupilSessions.FirstOrDefaultAsync(s => s.TokenHash == hash && s.DeviceId == device.Id && s.EndedAt == null, ct);
        if (session is null) return;
        session.EndedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    public async Task<PupilMeDto> MeAsync(string? deviceToken, string? pupilToken, CancellationToken ct)
    {
        var pupil = await RequirePupilAsync(deviceToken, pupilToken, ct);
        var cls = await db.SchoolClasses.AsNoTracking().Where(c => c.Id == pupil.Place.ClassId).Select(c => c.Name).FirstAsync(ct);
        var profile = await db.SchoolProfiles.AsNoTracking().Select(p => new { p.Name, p.PlayEnabled }).FirstAsync(ct);
        var expires = await db.PupilSessions.AsNoTracking().Where(s => s.DeviceId == pupil.DeviceId && s.StudentId == pupil.Place.StudentId && s.EndedAt == null)
            .OrderByDescending(s => s.ExpiresAt).Select(s => s.ExpiresAt).FirstAsync(ct);
        var playOff = await features.IsOffAsync(TenantId, "school.play", null, ct);
        return new PupilMeDto(pupil.FirstName, cls, profile.Name, expires, profile.PlayEnabled && !playOff);
    }

    /// <summary>The word search for the signed-in pupil (the same lists as the student portal).</summary>
    public async Task<WordSearchDto> WordSearchAsync(string? deviceToken, string? pupilToken, CancellationToken ct)
    {
        var pupil = await RequirePupilAsync(deviceToken, pupilToken, ct);
        await play.EnsureOnAsync(ct);
        return await play.WordSearchForAsync(pupil.Place, null, ct);
    }

    /// <summary>
    /// The one gate of every pupil route: a live device token, and a live pupil session made on that same device, for a pupil still active
    /// in the device's class this session. Sets the request's school. Anything else is 401.
    /// </summary>
    public async Task<DevicePupil> RequirePupilAsync(string? deviceToken, string? pupilToken, CancellationToken ct)
    {
        var (device, cls) = await DeviceAsync(deviceToken, ct);
        if (string.IsNullOrEmpty(pupilToken)) throw new ClassDeviceSignedOutException(NoPupil);
        var hash = Codes.Sha256(pupilToken);
        var now = clock.GetUtcNow();
        var session = await db.PupilSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.TokenHash == hash && s.DeviceId == device.Id && s.EndedAt == null && s.ExpiresAt > now, ct)
            ?? throw new ClassDeviceSignedOutException(NoPupil);
        var student = await db.Students.AsNoTracking().Where(s => s.Id == session.StudentId && s.Status == StudentStatus.Active)
            .Select(s => new { s.Id, s.FirstName }).FirstOrDefaultAsync(ct) ?? throw new ClassDeviceSignedOutException(NoPupil);
        var place = await play.PlaceOfAsync(student.Id, ct);
        if (place is null || place.ClassId != cls.Id) throw new ClassDeviceSignedOutException(NoPupil);
        return new DevicePupil(device.Id, place, student.FirstName);
    }

    /// <summary>A live device of a class that still has device sign-in on, in an active school. Sets the request's school.</summary>
    private async Task<(ClassDevice Device, SchoolClass Class)> DeviceAsync(string? deviceToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(deviceToken) || deviceToken.Length > 100) throw new ClassDeviceSignedOutException(NoDevice);
        var hash = Codes.Sha256(deviceToken);
        var now = clock.GetUtcNow();
        var device = await db.ClassDevices.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.TokenHash == hash, ct);
        if (device is null || device.EndedAt is not null || device.ExpiresAt <= now || !await SchoolOpenAsync(device.TenantId, ct))
            throw new ClassDeviceSignedOutException(NoDevice);
        tenant.SetTenant(device.TenantId);
        // Feature switches of the school: class devices, and the features of this route (Play for the game routes). No user: a device.
        await features.EnsureAsync(device.TenantId, DeviceFeature, null, ct);
        var cls = await db.SchoolClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == device.ClassId, ct);
        if (cls is null || !cls.DeviceSignInEnabled) throw new ClassDeviceSignedOutException(NoDevice);
        if (device.LastSeenAt is null || now - device.LastSeenAt > TimeSpan.FromMinutes(5))
        {
            device.LastSeenAt = now;
            await db.SaveChangesAsync(ct);
        }
        return (device, cls);
    }

    private Task<bool> SchoolOpenAsync(Guid tenantId, CancellationToken ct) =>
        db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId && t.Product == Products.School && t.Status == TenantStatus.Active, ct);

    private static List<int> ReadCode(IReadOnlyList<int>? code)
    {
        var list = (code ?? []).ToList();
        if (list.Count != CodeLength || list.Any(c => c is < 0 or > 9)) throw BadRequestException.Field("code", BadCode);
        return list;
    }

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>"{salt}:{HMAC}". The key is the server's signing secret, so a copy of the database alone does not give the codes away.</summary>
    private string HashCode(Guid studentId, IReadOnlyList<int> code, string salt) =>
        $"{salt}:{Convert.ToHexStringLower(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes($"pupil-code:{studentId:N}:{salt}:{string.Concat(code)}")))}";

    private bool Matches(string stored, Guid studentId, IReadOnlyList<int> code)
    {
        var colon = stored.IndexOf(':');
        if (colon <= 0) return false;
        var expected = Encoding.ASCII.GetBytes(HashCode(studentId, code, stored[..colon]));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(stored));
    }

    private byte[] Key => CodeKey(media);

    /// <summary>
    /// The HMAC key for pupil codes: <c>Media:SigningKey</c>, which DI fills from <c>Jwt:SigningKey</c> ("media:" + it) when unset. No
    /// built-in fallback: a known constant would let a copy of the database alone give the four-digit codes away.
    /// </summary>
    public static byte[] CodeKey(MediaOptions media)
    {
        var key = media.SigningKey?.Trim() ?? "";
        if (key.Length == 0 || key == "media:")
            throw new InvalidOperationException("Media:SigningKey (or Jwt:SigningKey) must be set to key pupil sign-in codes.");
        return Encoding.UTF8.GetBytes(media.SigningKey!);
    }
}
