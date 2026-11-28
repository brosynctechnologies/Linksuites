using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.Application.Care;

/// <summary>
/// Wave 4 (telemedicine, the owner's choice: Daily). <c>Daily:ApiKey</c> is a secret (env only); <c>Daily:Domain</c> is the Daily subdomain
/// (<c>clinic</c> for clinic.daily.co). Off until <c>Daily:Enabled</c>: video appointments can't be booked or joined.
/// </summary>
public sealed class DailyOptions
{
    public const string Section = "Daily";
    public bool Enabled { get; set; }
    public string? ApiKey { get; set; }
    public string? Domain { get; set; }
    public string BaseUrl { get; set; } = "https://api.daily.co/v1";

    /// <summary>The room URL host: "clinic" and "clinic.daily.co" both give clinic.daily.co.</summary>
    public string Host
    {
        get
        {
            var d = (Domain ?? "").Trim().TrimEnd('/');
            if (d.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) d = d[8..];
            return d.Contains('.') ? d : $"{d}.daily.co";
        }
    }

    public void Validate()
    {
        if (!Enabled) return;
        if (string.IsNullOrWhiteSpace(ApiKey)) throw new InvalidOperationException("Daily:Enabled is on but Daily:ApiKey is missing.");
        if (string.IsNullOrWhiteSpace(Domain)) throw new InvalidOperationException("Daily:Enabled is on but Daily:Domain is missing.");
    }
}

public sealed record DailyRoom(string Name, string Url);

/// <summary>
/// Daily's REST API (docs.daily.co/reference/rest-api): <c>POST /rooms</c> (a private room that expires) and <c>POST /meeting-tokens</c>
/// (a token for one room, with an expiry, owner or not, and the name shown in the call). Throws <see cref="ServiceUnavailableException"/>
/// when Daily refuses or doesn't answer.
/// </summary>
public interface IDailyClient
{
    Task<DailyRoom> CreateRoomAsync(string name, DateTimeOffset expiresAt, CancellationToken ct);
    Task<string> CreateTokenAsync(string roomName, DateTimeOffset expiresAt, bool isOwner, string userName, CancellationToken ct);
    /// <summary>Wave 4 review: <c>DELETE /rooms/{name}</c>, so every token for the room stops working. A room already gone is fine.</summary>
    Task DeleteRoomAsync(string name, CancellationToken ct);
}

/// <summary>
/// What a join hands the browser: the room URL and a meeting token, for Daily Prebuilt (the page joins with <c>{ url, token }</c>), and
/// <see cref="JoinUrl"/> (the room URL with <c>?t=</c>, for opening in a new tab). <see cref="VisitId"/> is the visit the doctor's join
/// opened (null for the patient).
/// </summary>
public sealed record VideoJoinDto(Guid AppointmentId, string RoomUrl, string Token, string JoinUrl, DateTimeOffset ExpiresAt, Guid? VisitId);

public sealed record VideoSettingsDto(bool Enabled, int OpensMinutesBefore);

/// <summary>
/// Wave 4, CareLink module 4c item 6: telemedicine. A video appointment is an appointment of kind Video (booked by the desk or the portal
/// like any other). From <see cref="OpensBefore"/> before its start until <see cref="ClosesAfter"/> after its end, the appointment's doctor
/// (or the medical director) and the patient's portal accounts can join: the first join makes one private Daily room for the appointment
/// (expiring <see cref="RoomLifetime"/> after the end), and every join gets its own meeting token for that room only, expiring with the
/// room (the doctor's is an owner token). No recording is ever asked for. The doctor's join checks the patient in (a visit with its bill,
/// as at the desk), makes the doctor the visit's doctor and puts the visit in WaitingDoctor (no triage for a video call), so the
/// consultation note, prescriptions, tests and billing work as in any visit. Nothing clinical is read or written here.
/// </summary>
public sealed class TelemedicineService(
    IAppDbContext db, CareAccess access, DailyOptions options, IDailyClient daily, VisitService visits, PatientPortalAccess portal, TimeProvider clock)
{
    public static readonly TimeSpan OpensBefore = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ClosesAfter = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RoomLifetime = TimeSpan.FromHours(2);
    public const string DoctorsOnly = "Only the appointment's doctor or the medical director joins the video consultation.";
    public const string Disabled = "Video consultations are switched off.";

    public static long VideoLockKey(Guid appointmentId) => BitConverter.ToInt64(appointmentId.ToByteArray(), 8) ^ 0x0D1A_11E5;

    /// <summary>Whether video can be booked and joined (every member; the portal reads it with the appointments).</summary>
    public async Task<VideoSettingsDto> SettingsAsync(CancellationToken ct)
    {
        await access.CallerAsync(ct);
        return Settings;
    }

    public VideoSettingsDto Settings => new(options.Enabled, (int)OpensBefore.TotalMinutes);

    /// <summary>409 <c>video_disabled</c> while Daily is off.</summary>
    public void EnsureEnabled()
    {
        if (!options.Enabled) throw new ConflictException(Disabled, "video_disabled");
    }

    /// <summary>True while a booked or checked-in video appointment can be joined.</summary>
    public bool CanJoin(AppointmentKind kind, AppointmentStatus status, DateTimeOffset start, DateTimeOffset end)
    {
        var now = clock.GetUtcNow();
        return options.Enabled && kind == AppointmentKind.Video && status is AppointmentStatus.Booked or AppointmentStatus.CheckedIn
               && now >= start - OpensBefore && now <= end + ClosesAfter;
    }

    /// <summary>
    /// The doctor's join (the appointment's doctor or the director; 403 otherwise, 404 for another clinic's appointment): checks the
    /// patient in on the first join, then the room and an owner token.
    /// </summary>
    public async Task<VideoJoinDto> DoctorJoinAsync(Guid appointmentId, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        CareOrders.EnsureDoctor(access, caller, DoctorsOnly);
        var appointment = await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId, ct) ?? throw new NotFoundException("Appointment");
        if (caller.MemberRole != MemberRole.Owner && appointment.DoctorUserId != caller.UserId) throw new ForbiddenException(DoctorsOnly);
        EnsureEnabled();
        EnsureJoinable(appointment);

        // Wave 4 review: under the doctor's lock, with the status re-read: a patient already in today's queue joins on that visit, and a
        // double click finds the visit the first click opened (never a 409, never a second visit or charge).
        var visitId = await visits.VideoCheckInAsync(appointment.Id, ct);
        if (visitId != Guid.Empty) await visits.StartVideoVisitAsync(visitId, appointment.DoctorUserId, ct);

        var room = await EnsureRoomAsync(appointment.Id, ct);
        var name = await db.Users.AsNoTracking().Where(u => u.Id == caller.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "Doctor";
        return await JoinAsync(appointment.Id, room, isOwner: true, name, visitId == Guid.Empty ? null : visitId, ct);
    }

    /// <summary>
    /// The patient's join from the portal: the patient's own video appointment only (404 otherwise), in the window. Makes the room if the
    /// doctor hasn't yet; a non-owner token named with the patient's first name. Doesn't check the patient in.
    /// </summary>
    public async Task<VideoJoinDto> PortalJoinAsync(Guid patientId, Guid appointmentId, CancellationToken ct)
    {
        var who = await portal.RequirePatientAsync(patientId, ct);
        var appointment = await db.Appointments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appointmentId && a.PatientId == patientId, ct)
            ?? throw new NotFoundException("Appointment");
        EnsureEnabled();
        EnsureJoinable(appointment);
        var room = await EnsureRoomAsync(appointment.Id, ct);
        return await JoinAsync(appointment.Id, room, isOwner: false, who.FirstName, null, ct);
    }

    private void EnsureJoinable(Appointment a)
    {
        if (a.Kind != AppointmentKind.Video) throw new ConflictException("This appointment is in the clinic, not by video.", "not_video");
        if (a.Status is not (AppointmentStatus.Booked or AppointmentStatus.CheckedIn))
            throw new ConflictException("This appointment was cancelled or has finished.", "video_closed");
        var now = clock.GetUtcNow();
        if (now < a.Start - OpensBefore)
            throw new ConflictException($"The video room opens {(int)OpensBefore.TotalMinutes} minutes before the appointment.", "video_not_open");
        if (now > a.End + ClosesAfter) throw new ConflictException("This video consultation has ended.", "video_ended");
    }

    private sealed record Room(string Name, string Url, DateTimeOffset ExpiresAt);

    /// <summary>
    /// The appointment's Daily room, made on the first join under the appointment's video lock (two joins at once make one room). A room
    /// about to expire is replaced. A Daily failure saves nothing (503).
    /// </summary>
    private async Task<Room> EnsureRoomAsync(Guid appointmentId, CancellationToken ct)
    {
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(VideoLockKey(appointmentId), ct);
        var appointment = await db.Appointments.FirstAsync(a => a.Id == appointmentId, ct);
        await db.Entry(appointment).ReloadAsync(ct);
        var now = clock.GetUtcNow();
        if (appointment.VideoRoomName is { } name && appointment.VideoRoomUrl is { } url && appointment.VideoRoomExpiresAt is { } exp && exp > now.AddMinutes(5))
        {
            if (tx is not null) await tx.CommitAsync(ct);
            return new Room(name, url, exp);
        }
        var expires = Max(appointment.End + RoomLifetime, now.AddHours(1));
        expires = DateTimeOffset.FromUnixTimeSeconds(expires.ToUnixTimeSeconds());
        var created = await daily.CreateRoomAsync($"ls-{Guid.NewGuid():N}", expires, ct);
        appointment.VideoRoomName = created.Name;
        appointment.VideoRoomUrl = created.Url;
        appointment.VideoRoomExpiresAt = expires;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new Room(created.Name, created.Url, expires);
    }

    private async Task<VideoJoinDto> JoinAsync(Guid appointmentId, Room room, bool isOwner, string userName, Guid? visitId, CancellationToken ct)
    {
        var token = await daily.CreateTokenAsync(room.Name, room.ExpiresAt, isOwner, userName.Length > 60 ? userName[..60] : userName, ct);
        return new VideoJoinDto(appointmentId, room.Url, token, $"{room.Url}?t={Uri.EscapeDataString(token)}", room.ExpiresAt, visitId);
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
