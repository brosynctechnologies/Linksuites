using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.School;

public sealed record SaveHostelRequest(string? Name, string? Gender, long FeeMinor);
/// <summary>A new room with <c>Beds</c> beds labelled 1, 2, 3…</summary>
public sealed record AddRoomRequest(string? Name, int Beds);
public sealed record AddBedRequest(string? Label);
public sealed record AllocateBedRequest(Guid StudentId, Guid? TermId);
public sealed record HostelDto(Guid Id, string Name, string? Gender, long FeeMinor, Guid TermId, int Rooms, int Beds, int Occupied);
public sealed record HostelBedDto(Guid Id, string Label, Guid? StudentId, string? StudentName, string? ClassName);
public sealed record HostelRoomDto(Guid Id, string Name, IReadOnlyList<HostelBedDto> Beds);
public sealed record HostelDetailDto(Guid Id, string Name, string? Gender, long FeeMinor, Guid TermId, IReadOnlyList<HostelRoomDto> Rooms);
public sealed record BoarderOptionDto(Guid StudentId, string Name, string Detail);
public sealed record CreateExeatRequest(Guid StudentId, DateTimeOffset LeaveAt, DateTimeOffset ReturnAt, string? Reason);
public sealed record ParentExeatRequest(DateTimeOffset LeaveAt, DateTimeOffset ReturnAt, string? Reason);
public sealed record DecideExeatRequest(bool Approve, string? Note);
public sealed record ExeatDto(
    Guid Id, Guid StudentId, string StudentName, string? ClassName, string? Hostel, DateTimeOffset LeaveAt, DateTimeOffset ReturnAt, string Reason,
    ExeatStatus Status, string RequestedBy, bool ByParent, string? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionNote, DateTimeOffset CreatedAt);
public sealed record ChildHostelDto(string? TermName, string? Hostel, string? Room, string? Bed, long? FeeMinor, IReadOnlyList<ExeatDto> Exeats);

/// <summary>
/// Boarding: hostels with rooms and beds (leadership sets them up and allocates beds per term), the hostel fee per term on the boarder's
/// invoice (SchoolLink-managed "Hostel" item), and exeat (leave) requests from parents or staff, decided by a house master (a duty
/// leadership gives a member; leadership may decide too). Parents are told the decision by email and in the app.
/// A bed holds one student per term and a student one bed per term: unique indexes, behind a per-school lock.
/// </summary>
public sealed class HostelService(
    IAppDbContext db, ITenantContext tenant, ICurrentUser user, SchoolAccess access, ParentAccess parents, FeeService fees,
    NotificationQueue notifications, SchoolFeed feed, AppUrls urls, IDbErrors dbErrors, TimeProvider clock)
{
    public const long MaxFeeMinor = 100_000_000_00;
    public const string NotHouseMaster = "Only a house master or the principal can handle exeat requests.";
    public const string BedTaken = "That bed is already taken this term.";
    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    // ---------- Hostels, rooms and beds ----------

    public async Task<IReadOnlyList<HostelDto>> ListAsync(Guid? termId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        return await db.Hostels.AsNoTracking().OrderBy(h => h.Name).Select(h => new HostelDto(h.Id, h.Name, h.Gender, h.FeeMinor, term.Id,
            db.HostelRooms.Count(r => r.HostelId == h.Id),
            db.HostelBeds.Count(b => db.HostelRooms.Any(r => r.Id == b.RoomId && r.HostelId == h.Id)),
            db.BedAllocations.Count(a => a.TermId == term.Id && db.HostelBeds.Any(b => b.Id == a.BedId && db.HostelRooms.Any(r => r.Id == b.RoomId && r.HostelId == h.Id)))))
            .ToListAsync(ct);
    }

    public async Task<HostelDetailDto> GetAsync(Guid id, Guid? termId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        var hostel = await db.Hostels.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("Hostel");
        var rooms = await db.HostelRooms.AsNoTracking().Where(r => r.HostelId == id).OrderBy(r => r.Name).ToListAsync(ct);
        var roomIds = rooms.Select(r => r.Id).ToList();
        var beds = await db.HostelBeds.AsNoTracking().Where(b => roomIds.Contains(b.RoomId)).OrderBy(b => b.Label.Length).ThenBy(b => b.Label).ToListAsync(ct);
        var bedIds = beds.Select(b => b.Id).ToList();
        var occupants = (await (from a in db.BedAllocations.AsNoTracking()
                                where a.TermId == term.Id && bedIds.Contains(a.BedId)
                                join s in db.Students on a.StudentId equals s.Id
                                select new
                                {
                                    a.BedId, s.Id, s.FirstName, s.MiddleName, s.LastName,
                                    ClassName = db.Enrolments.Where(e => e.StudentId == s.Id && e.SessionId == term.SessionId)
                                        .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => c.Name).FirstOrDefault(),
                                }).ToListAsync(ct)).ToDictionary(x => x.BedId);
        return new HostelDetailDto(hostel.Id, hostel.Name, hostel.Gender, hostel.FeeMinor, term.Id, rooms.Select(r => new HostelRoomDto(r.Id, r.Name,
            beds.Where(b => b.RoomId == r.Id).Select(b => occupants.TryGetValue(b.Id, out var o)
                ? new HostelBedDto(b.Id, b.Label, o.Id, ParentAccess.FullName(o.FirstName, o.MiddleName, o.LastName), o.ClassName)
                : new HostelBedDto(b.Id, b.Label, null, null, null)).ToList())).ToList());
    }

    public async Task<HostelDetailDto> CreateAsync(SaveHostelRequest r, CancellationToken ct)
    {
        var hostel = new Hostel { TenantId = TenantId, Name = "" };
        Apply(hostel, r);
        await EnsureNameFreeAsync(hostel.Name, null, ct);
        db.Hostels.Add(hostel);
        await SaveNamedAsync(ct);
        return await GetAsync(hostel.Id, null, ct);
    }

    /// <summary>Saves the hostel; a new fee is put on this term's invoices of its boarders.</summary>
    public async Task<HostelDetailDto> UpdateAsync(Guid id, SaveHostelRequest r, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var hostel = await db.Hostels.FirstOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("Hostel");
        var oldFee = hostel.FeeMinor;
        Apply(hostel, r);
        await EnsureNameFreeAsync(hostel.Name, id, ct);
        await SaveNamedAsync(ct);
        if (hostel.FeeMinor != oldFee && await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is { } termId)
            foreach (var studentId in await BoardersOfAsync(id, termId).ToListAsync(ct))
                await fees.SyncExtrasAsync(studentId, termId, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(id, null, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var hostel = await db.Hostels.FirstOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("Hostel");
        if (await db.BedAllocations.AnyAsync(a => db.HostelBeds.Any(b => b.Id == a.BedId && db.HostelRooms.Any(r => r.Id == b.RoomId && r.HostelId == id)), ct))
            throw new ConflictException("Students have had beds in this hostel, so it can't be deleted.", "hostel_in_use");
        db.Hostels.Remove(hostel);
        await db.SaveChangesAsync(ct);
    }

    public async Task<HostelDetailDto> AddRoomAsync(Guid hostelId, AddRoomRequest r, CancellationToken ct)
    {
        if (!await db.Hostels.AnyAsync(h => h.Id == hostelId, ct)) throw new NotFoundException("Hostel");
        var name = Text.Clean(r.Name, 60, "name", "the room name") ?? throw BadRequestException.Field("name", "Enter the room's name or number.");
        if (r.Beds < 1 || r.Beds > 50) throw BadRequestException.Field("beds", "Add between 1 and 50 beds.");
        if (await db.HostelRooms.AnyAsync(x => x.HostelId == hostelId && x.Name.ToLower() == name.ToLower(), ct))
            throw new ConflictException("This hostel already has a room with that name.", "duplicate_room");
        var room = new HostelRoom { TenantId = TenantId, HostelId = hostelId, Name = name };
        db.HostelRooms.Add(room);
        for (var i = 1; i <= r.Beds; i++) db.HostelBeds.Add(new HostelBed { TenantId = TenantId, RoomId = room.Id, Label = i.ToString(CultureInfo.InvariantCulture) });
        await db.SaveChangesAsync(ct);
        return await GetAsync(hostelId, null, ct);
    }

    public async Task DeleteRoomAsync(Guid roomId, CancellationToken ct)
    {
        var room = await db.HostelRooms.FirstOrDefaultAsync(x => x.Id == roomId, ct) ?? throw new NotFoundException("Room");
        if (await db.BedAllocations.AnyAsync(a => db.HostelBeds.Any(b => b.Id == a.BedId && b.RoomId == roomId), ct))
            throw new ConflictException("Students have had beds in this room, so it can't be deleted.", "room_in_use");
        db.HostelRooms.Remove(room);
        await db.SaveChangesAsync(ct);
    }

    public async Task<HostelDetailDto> AddBedAsync(Guid roomId, AddBedRequest r, CancellationToken ct)
    {
        var room = await db.HostelRooms.AsNoTracking().FirstOrDefaultAsync(x => x.Id == roomId, ct) ?? throw new NotFoundException("Room");
        var label = Text.Clean(r.Label, 20, "label", "the bed label") ?? throw BadRequestException.Field("label", "Enter the bed's label, such as 5 or 5A.");
        if (await db.HostelBeds.AnyAsync(b => b.RoomId == roomId && b.Label.ToLower() == label.ToLower(), ct))
            throw new ConflictException("This room already has a bed with that label.", "duplicate_bed");
        db.HostelBeds.Add(new HostelBed { TenantId = TenantId, RoomId = roomId, Label = label });
        await db.SaveChangesAsync(ct);
        return await GetAsync(room.HostelId, null, ct);
    }

    public async Task DeleteBedAsync(Guid bedId, CancellationToken ct)
    {
        var bed = await db.HostelBeds.FirstOrDefaultAsync(b => b.Id == bedId, ct) ?? throw new NotFoundException("Bed");
        if (await db.BedAllocations.AnyAsync(a => a.BedId == bedId, ct))
            throw new ConflictException("Students have had this bed, so it can't be deleted.", "bed_in_use");
        db.HostelBeds.Remove(bed);
        await db.SaveChangesAsync(ct);
    }

    private static void Apply(Hostel hostel, SaveHostelRequest r)
    {
        hostel.Name = Text.Clean(r.Name, 80, "name", "the hostel name") ?? throw BadRequestException.Field("name", "Enter the hostel's name.");
        hostel.Gender = Text.Clean(r.Gender, 20, "gender", "who it is for");
        if (r.FeeMinor < 0 || r.FeeMinor > MaxFeeMinor) throw BadRequestException.Field("feeMinor", "Enter the fee per term in kobo, 0 for none.");
        hostel.FeeMinor = r.FeeMinor;
    }

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        if (await db.Hostels.AnyAsync(h => h.Id != except && h.Name.ToLower() == name.ToLower(), ct))
            throw new ConflictException("Another hostel has that name.", "duplicate_hostel");
    }

    private async Task SaveNamedAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException("Another hostel has that name.", "duplicate_hostel"); }
    }

    private IQueryable<Guid> BoardersOfAsync(Guid hostelId, Guid termId) =>
        db.BedAllocations.Where(a => a.TermId == termId && db.HostelBeds.Any(b => b.Id == a.BedId && db.HostelRooms.Any(r => r.Id == b.RoomId && r.HostelId == hostelId)))
            .Select(a => a.StudentId);

    // ---------- Allocation ----------

    /// <summary>
    /// Gives the student this bed for the term (the current one by default), moving them from another bed of that term. A taken bed is 409.
    /// Runs under a per-school lock with unique indexes behind it, so two allocations at once can't double-book a bed or a student. The
    /// hostel fee is then put on the student's invoice for the term, in the same transaction.
    /// </summary>
    public async Task<HostelDetailDto> AllocateAsync(Guid bedId, AllocateBedRequest r, CancellationToken ct)
    {
        var term = await TermAsync(r.TermId, ct);
        Guid hostelId;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockAsync(LockKey(TenantId), ct);
            hostelId = await (from b in db.HostelBeds where b.Id == bedId join room in db.HostelRooms on b.RoomId equals room.Id select (Guid?)room.HostelId)
                .FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Bed");
            if (!await db.Students.AnyAsync(s => s.Id == r.StudentId && s.Status == StudentStatus.Active, ct))
                throw BadRequestException.Field("studentId", "Choose an active student of this school.");
            if (!await db.Enrolments.AnyAsync(e => e.StudentId == r.StudentId && e.SessionId == term.SessionId, ct))
                throw BadRequestException.Field("studentId", "This student has no class in that term's session.");
            var taken = await db.BedAllocations.FirstOrDefaultAsync(a => a.BedId == bedId && a.TermId == term.Id, ct);
            if (taken is not null && taken.StudentId != r.StudentId) throw new ConflictException(BedTaken, "bed_taken");
            if (taken is null)
            {
                var old = await db.BedAllocations.FirstOrDefaultAsync(a => a.StudentId == r.StudentId && a.TermId == term.Id, ct);
                if (old is not null) db.BedAllocations.Remove(old);
                db.BedAllocations.Add(new BedAllocation { TenantId = TenantId, BedId = bedId, StudentId = r.StudentId, TermId = term.Id });
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex) when (dbErrors.IsUniqueViolation(ex))
                {
                    throw new ConflictException(BedTaken, "bed_taken"); // a backstop: the lock keeps allocations one at a time
                }
                await fees.SyncExtrasAsync(r.StudentId, term.Id, ct);
            }
            await tx.CommitAsync(ct);
        }
        return await GetAsync(hostelId, term.Id, ct);
    }

    /// <summary>Frees the bed for the term; the hostel charge leaves the student's invoice.</summary>
    public async Task DeallocateAsync(Guid bedId, Guid? termId, CancellationToken ct)
    {
        var term = await TermAsync(termId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var allocation = await db.BedAllocations.FirstOrDefaultAsync(a => a.BedId == bedId && a.TermId == term.Id, ct) ?? throw new NotFoundException("Allocation");
        db.BedAllocations.Remove(allocation);
        await db.SaveChangesAsync(ct);
        await fees.SyncExtrasAsync(allocation.StudentId, term.Id, ct);
        await tx.CommitAsync(ct);
    }

    // ---------- Exeats ----------

    private async Task RequireHouseMasterAsync(CancellationToken ct)
    {
        if (!await access.IsHouseMasterAsync(ct)) throw new ForbiddenException(NotHouseMaster);
    }

    /// <summary>Students with a bed this term whose name or admission number matches (20 at most): who an exeat can be for.</summary>
    public async Task<IReadOnlyList<BoarderOptionDto>> BoardersAsync(string? q, CancellationToken ct)
    {
        await RequireHouseMasterAsync(ct);
        var termId = await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (termId is null) return [];
        var text = LikePattern.Contains((q ?? "").Trim().ToLower());
        var rows = await (from a in db.BedAllocations.AsNoTracking()
                          where a.TermId == termId
                          join s in db.Students on a.StudentId equals s.Id
                          where s.Status == StudentStatus.Active
                                && (EF.Functions.Like((s.FirstName + " " + s.LastName).ToLower(), text, LikePattern.Escape)
                                    || EF.Functions.Like(s.AdmissionNo.ToLower(), text, LikePattern.Escape))
                          join b in db.HostelBeds on a.BedId equals b.Id
                          join r in db.HostelRooms on b.RoomId equals r.Id
                          join h in db.Hostels on r.HostelId equals h.Id
                          orderby s.LastName, s.FirstName
                          select new { s.Id, s.FirstName, s.MiddleName, s.LastName, s.AdmissionNo, Hostel = h.Name, Room = r.Name, Bed = b.Label }).Take(20).ToListAsync(ct);
        return rows.Select(x => new BoarderOptionDto(x.Id, ParentAccess.FullName(x.FirstName, x.MiddleName, x.LastName), $"{x.AdmissionNo}, {x.Hostel} room {x.Room} bed {x.Bed}")).ToList();
    }

    public async Task<IReadOnlyList<ExeatDto>> ListExeatsAsync(string? status, CancellationToken ct)
    {
        await RequireHouseMasterAsync(ct);
        var query = db.ExeatRequests.AsNoTracking();
        if (!string.IsNullOrEmpty(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<ExeatStatus>(status, true, out var s)) throw BadRequestException.Field("status", "Choose Pending, Approved, Declined, Cancelled or all.");
            query = query.Where(x => x.Status == s);
        }
        return await ToDtosAsync(await query.OrderByDescending(x => x.LeaveAt).ThenByDescending(x => x.Id).Take(300).ToListAsync(ct), ct);
    }

    /// <summary>A house master or leadership raises a request for a boarder (pending, decided like a parent's).</summary>
    public async Task<ExeatDto> CreateExeatAsync(CreateExeatRequest r, CancellationToken ct)
    {
        await RequireHouseMasterAsync(ct);
        return await NewExeatAsync(r.StudentId, r.LeaveAt, r.ReturnAt, r.Reason, byParent: false, ct);
    }

    /// <summary>Approve or decline a pending request (a conditional update, so two house masters can't both decide). Parents are told.</summary>
    public async Task<ExeatDto> DecideAsync(Guid id, DecideExeatRequest r, CancellationToken ct)
    {
        await RequireHouseMasterAsync(ct);
        var exeat = await db.ExeatRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Exeat request");
        var note = Text.Clean(r.Note, 300, "note", "the note");
        if (!r.Approve && note is null) throw BadRequestException.Field("note", "Say why the request is declined, so the parents know.");
        var status = r.Approve ? ExeatStatus.Approved : ExeatStatus.Declined;
        var now = clock.GetUtcNow();
        var userId = user.UserId;
        var n = await db.ExeatRequests.Where(x => x.Id == id && x.Status == ExeatStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status).SetProperty(x => x.DecidedByUserId, userId)
                .SetProperty(x => x.DecidedAt, now).SetProperty(x => x.DecisionNote, note), ct);
        if (n == 0) throw new ConflictException("This request has already been decided or cancelled.", "exeat_decided");

        var dto = (await ToDtosAsync([await db.ExeatRequests.AsNoTracking().FirstAsync(x => x.Id == id, ct)], ct))[0];
        var profile = await db.SchoolProfiles.AsNoTracking().FirstAsync(ct);
        var when = $"{Lagos(exeat.LeaveAt)} to {Lagos(exeat.ReturnAt)}";
        var word = r.Approve ? "approved" : "declined";
        var guardian = await (from link in db.StudentGuardians
                              join g in db.Guardians on link.GuardianId equals g.Id
                              where link.StudentId == exeat.StudentId && g.Email != null
                              orderby link.IsPrimary descending, link.CreatedAt
                              select new { g.FullName, g.Email }).FirstOrDefaultAsync(ct);
        if (guardian is not null)
            notifications.Email(guardian.Email!, "school.exeat_decision", new()
            {
                ["school"] = profile.Name,
                ["guardian"] = guardian.FullName,
                ["child"] = dto.StudentName,
                ["decision"] = word,
                ["when"] = when,
                ["note"] = note ?? "",
                ["link"] = $"{urls.Web(Products.School)}/parent/hostel?child={exeat.StudentId}",
            }, TenantId);
        feed.Notify(await feed.GuardianUsersAsync(exeat.StudentId, ct), "school.exeat_decision", $"Exeat for {dto.StudentName} {word}",
            $"{when}.{(note is null ? "" : $" {note}")}", SchoolFeed.ParentLink("hostel", exeat.StudentId));
        await db.SaveChangesAsync(ct);
        return dto;
    }

    // ---------- Parents ----------

    public async Task<ChildHostelDto> ForChildAsync(Guid studentId, CancellationToken ct)
    {
        await parents.RequireChildAsync(studentId, ct);
        var term = await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.IsCurrent, ct);
        var bed = term is null ? null : await (from a in db.BedAllocations.AsNoTracking()
                                               where a.StudentId == studentId && a.TermId == term.Id
                                               join b in db.HostelBeds on a.BedId equals b.Id
                                               join r in db.HostelRooms on b.RoomId equals r.Id
                                               join h in db.Hostels on r.HostelId equals h.Id
                                               select new { Hostel = h.Name, h.FeeMinor, Room = r.Name, Bed = b.Label }).FirstOrDefaultAsync(ct);
        var exeats = await db.ExeatRequests.AsNoTracking().Where(x => x.StudentId == studentId).OrderByDescending(x => x.LeaveAt).Take(30).ToListAsync(ct);
        return new ChildHostelDto(term?.Name, bed?.Hostel, bed?.Room, bed?.Bed, bed?.FeeMinor, await ToDtosAsync(exeats, ct));
    }

    public async Task<ExeatDto> ParentRequestAsync(Guid studentId, ParentExeatRequest r, CancellationToken ct)
    {
        await parents.RequireChildAsync(studentId, ct);
        var dto = await NewExeatAsync(studentId, r.LeaveAt, r.ReturnAt, r.Reason, byParent: true, ct);
        // The house masters (and leadership) see it in the app.
        var masters = await (from p in db.StaffProfiles
                             join m in db.Memberships on p.MembershipId equals m.Id
                             where m.Status == MembershipStatus.Active && (p.IsHouseMaster || m.Role == MemberRole.Owner || m.Role == MemberRole.Admin)
                             select m.UserId).Distinct().ToListAsync(ct);
        feed.Notify(masters, "school.exeat_request", $"Exeat request for {dto.StudentName}", $"{Lagos(dto.LeaveAt)} to {Lagos(dto.ReturnAt)}: {dto.Reason}", "/app/hostel");
        await db.SaveChangesAsync(ct);
        return dto;
    }

    /// <summary>A parent withdraws their child's pending request.</summary>
    public async Task<ExeatDto> ParentCancelAsync(Guid studentId, Guid exeatId, CancellationToken ct)
    {
        await parents.RequireChildAsync(studentId, ct);
        if (!await db.ExeatRequests.AnyAsync(x => x.Id == exeatId && x.StudentId == studentId, ct)) throw new NotFoundException("Exeat request");
        var n = await db.ExeatRequests.Where(x => x.Id == exeatId && x.StudentId == studentId && x.Status == ExeatStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ExeatStatus.Cancelled), ct);
        if (n == 0) throw new ConflictException("This request has already been decided.", "exeat_decided");
        return (await ToDtosAsync([await db.ExeatRequests.AsNoTracking().FirstAsync(x => x.Id == exeatId, ct)], ct))[0];
    }

    // ---------- Shared ----------

    private async Task<ExeatDto> NewExeatAsync(Guid studentId, DateTimeOffset leaveAt, DateTimeOffset returnAt, string? reason, bool byParent, CancellationToken ct)
    {
        var text = Text.Clean(reason, 300, "reason", "the reason") ?? throw BadRequestException.Field("reason", "Say why the student is leaving school.");
        var now = clock.GetUtcNow();
        if (leaveAt < now.AddDays(-1)) throw BadRequestException.Field("leaveAt", "The leaving time can't be in the past.");
        if (returnAt <= leaveAt) throw BadRequestException.Field("returnAt", "The return must be after the leaving time.");
        if (returnAt - leaveAt > TimeSpan.FromDays(31)) throw BadRequestException.Field("returnAt", "An exeat can be at most 31 days.");
        var termId = await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (!await db.Students.AnyAsync(s => s.Id == studentId && s.Status == StudentStatus.Active, ct)) throw new NotFoundException("Student");
        if (termId is null || !await db.BedAllocations.AnyAsync(a => a.StudentId == studentId && a.TermId == termId, ct))
            throw BadRequestException.Field("studentId", "Exeats are for boarders: this student has no hostel bed this term.");
        var exeat = new ExeatRequest
        {
            TenantId = TenantId, StudentId = studentId, LeaveAt = leaveAt, ReturnAt = returnAt, Reason = text, Status = ExeatStatus.Pending,
            RequestedByUserId = user.UserId ?? throw new ForbiddenException(), ByParent = byParent,
        };
        db.ExeatRequests.Add(exeat);
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([exeat], ct))[0];
    }

    private static string Lagos(DateTimeOffset at) => at.ToOffset(SchoolCalendar.LagosOffset).ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    private async Task<List<ExeatDto>> ToDtosAsync(IReadOnlyList<ExeatRequest> rows, CancellationToken ct)
    {
        var studentIds = rows.Select(r => r.StudentId).Distinct().ToList();
        var userIds = rows.Select(r => r.RequestedByUserId).Concat(rows.Where(r => r.DecidedByUserId is not null).Select(r => r.DecidedByUserId!.Value)).Distinct().ToList();
        var termId = await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var students = await db.Students.AsNoTracking().Where(s => studentIds.Contains(s.Id))
            .Select(s => new
            {
                s.Id, s.FirstName, s.MiddleName, s.LastName,
                ClassName = db.Enrolments.Where(e => e.StudentId == s.Id && db.AcademicSessions.Any(x => x.Id == e.SessionId && x.IsCurrent))
                    .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => c.Name).FirstOrDefault(),
                Hostel = db.BedAllocations.Where(a => a.StudentId == s.Id && a.TermId == termId)
                    .Join(db.HostelBeds, a => a.BedId, b => b.Id, (a, b) => b.RoomId)
                    .Join(db.HostelRooms, roomId => roomId, r => r.Id, (roomId, r) => r.HostelId)
                    .Join(db.Hostels, hid => hid, h => h.Id, (hid, h) => h.Name).FirstOrDefault(),
            }).ToDictionaryAsync(s => s.Id, ct);
        var names = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(r =>
        {
            var s = students[r.StudentId];
            return new ExeatDto(r.Id, r.StudentId, ParentAccess.FullName(s.FirstName, s.MiddleName, s.LastName), s.ClassName, s.Hostel, r.LeaveAt, r.ReturnAt, r.Reason,
                r.Status, names.GetValueOrDefault(r.RequestedByUserId, r.ByParent ? "Parent" : "Staff"), r.ByParent,
                r.DecidedByUserId is { } d ? names.GetValueOrDefault(d) : null, r.DecidedAt, r.DecisionNote, r.CreatedAt);
        }).ToList();
    }

    internal static long LockKey(Guid tenantId) => BitConverter.ToInt64(tenantId.ToByteArray(), 0) ^ 0x484F5354454C;

    private async Task<Term> TermAsync(Guid? termId, CancellationToken ct) => termId is { } id
        ? await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Term")
        : await db.Terms.AsNoTracking().FirstOrDefaultAsync(t => t.IsCurrent, ct) ?? throw BadRequestException.Field("termId", "Set a current term first.");
}
