using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.Application.Care;

public sealed record TheatreRoomDto(Guid Id, string Name, bool Active);
public sealed record SaveTheatreRoomRequest(string? Name, bool? Active);

/// <summary>Book (or, without <c>PatientId</c>, change) a procedure. Times are instants (any offset; stored as UTC).</summary>
public sealed record BookProcedureRequest(
    Guid? PatientId, Guid? RoomId, string? ProcedureName, DateTimeOffset? Start, DateTimeOffset? End, Guid? SurgeonUserId, Guid? AnaesthetistUserId,
    Guid? ScrubNurseUserId, IReadOnlyList<Guid>? AssistantUserIds, Guid? AdmissionId, Guid? VisitId, IReadOnlyList<Guid>? PriceItemIds);

public sealed record CancelProcedureRequest(string? Reason);
/// <summary>Wave 4 review: a procedure's bill links and charges, changeable while it is booked or in progress.</summary>
public sealed record ProcedureChargesRequest(Guid? AdmissionId, Guid? VisitId, IReadOnlyList<Guid>? PriceItemIds);
public sealed record ChecklistTickRequest(string? Item);
public sealed record OperationNoteRequest(string? Findings, string? ProcedureDone, string? Complications, int? BloodLossMl, string? PostOpInstructions);

public sealed record TeamMemberDto(Guid UserId, string Name);
public sealed record TheatreStaffDto(Guid UserId, string Name, ClinicalRole ClinicalRole);
public sealed record ProcedureChargeDto(Guid PriceItemId, string Name, long PriceMinor);
public sealed record ChecklistItemDto(string Key, string Label, string? TickedByName, DateTimeOffset? TickedAt);
public sealed record ChecklistPhaseDto(string Phase, string Label, bool Complete, IReadOnlyList<ChecklistItemDto> Items);
public sealed record OperationNoteDto(
    Guid SurgeonUserId, string SurgeonName, string? Findings, string? ProcedureDone, string? Complications, int? BloodLossMl, string? PostOpInstructions,
    NoteStatus Status, string WrittenByName, DateTimeOffset WrittenAt, DateTimeOffset? SignedAt);

/// <summary>
/// One procedure with its team, charges, checklist and operation note (clinical staff only; a logged open). <see cref="SkippedCharges"/> is
/// set only on the completion's answer: the procedure's price items that were off the active price list then, so not charged.
/// </summary>
public sealed record ProcedureDto(
    Guid Id, Guid PatientId, string PatientNumber, string PatientName, Guid RoomId, string RoomName, string ProcedureName, DateTimeOffset Start,
    DateTimeOffset End, ProcedureStatus Status, TeamMemberDto Surgeon, TeamMemberDto? Anaesthetist, TeamMemberDto? ScrubNurse,
    IReadOnlyList<TeamMemberDto> Assistants, Guid? AdmissionId, Guid? VisitId, IReadOnlyList<ProcedureChargeDto> Charges, string BookedByName,
    DateTimeOffset BookedAt, string? CancelReason, DateTimeOffset? CompletedAt, Guid? BillId, IReadOnlyList<ChecklistPhaseDto> Checklist,
    OperationNoteDto? OperationNote, IReadOnlyList<ProcedureChargeDto>? SkippedCharges = null);

/// <summary>A row of the theatre list or of a patient's procedures.</summary>
public sealed record ProcedureListItemDto(
    Guid Id, Guid PatientId, string PatientNumber, string PatientName, Guid RoomId, string RoomName, string ProcedureName, DateTimeOffset Start,
    DateTimeOffset End, ProcedureStatus Status, string SurgeonName, string? AnaesthetistName, string? ScrubNurseName, IReadOnlyList<string> AssistantNames,
    int ChecklistTicked, int ChecklistTotal);

/// <summary>The day's theatre list (a Lagos date): the rooms and the procedures (cancelled ones left out), by room then time.</summary>
public sealed record TheatreListDto(DateOnly Date, IReadOnlyList<TheatreRoomDto> Rooms, IReadOnlyList<ProcedureListItemDto> Procedures);

public sealed record TheatreListPdfRow(string Time, string Room, string Patient, string Procedure, string Team, string Status);
public sealed record TheatreListPdfData(string ClinicName, string? Address, string? Phone, byte[]? Logo, string Date, string PrintedOn, IReadOnlyList<TheatreListPdfRow> Rows);

/// <summary>The WHO surgical safety checklist's three phases and their items, in order: the one place they live.</summary>
public static class TheatreChecklist
{
    public sealed record Item(string Phase, string Key, string Label);

    public static readonly IReadOnlyList<(string Phase, string Label)> Phases = [("SignIn", "Sign in (before induction)"), ("TimeOut", "Time out (before incision)"), ("SignOut", "Sign out (before leaving theatre)")];

    public static readonly IReadOnlyList<Item> Items =
    [
        new("SignIn", "identity-consent", "Patient has confirmed identity, site, procedure and consent"),
        new("SignIn", "site-marked", "Site marked (or not applicable)"),
        new("SignIn", "anaesthesia-check", "Anaesthesia machine and medication check complete"),
        new("SignIn", "pulse-oximeter", "Pulse oximeter on the patient and working"),
        new("SignIn", "allergy-checked", "Known allergy checked"),
        new("SignIn", "airway-risk", "Difficult airway or aspiration risk assessed"),
        new("SignIn", "blood-loss-risk", "Risk of blood loss over 500 ml assessed, with access and fluids planned"),
        new("TimeOut", "team-introduced", "All team members introduced by name and role"),
        new("TimeOut", "patient-site-procedure", "Patient, site and procedure confirmed"),
        new("TimeOut", "antibiotic-prophylaxis", "Antibiotic prophylaxis given in the last 60 minutes (or not applicable)"),
        new("TimeOut", "critical-events", "Anticipated critical events reviewed (surgeon, anaesthetist, nursing)"),
        new("TimeOut", "sterility-confirmed", "Sterility confirmed and equipment issues raised"),
        new("TimeOut", "imaging-displayed", "Essential imaging displayed (or not applicable)"),
        new("SignOut", "procedure-recorded", "Name of the procedure recorded"),
        new("SignOut", "counts-correct", "Instrument, sponge and needle counts correct"),
        new("SignOut", "specimen-labelled", "Specimen labelled, with the patient's name (or not applicable)"),
        new("SignOut", "equipment-problems", "Equipment problems addressed"),
        new("SignOut", "recovery-concerns", "Key concerns for recovery reviewed"),
    ];

    public static Item? Find(string? key) => Items.FirstOrDefault(i => i.Key == key);
}

/// <summary>
/// Wave 4, CareLink module 4c item 5: theatre scheduling. Rooms (leadership sets up, every member reads); booked procedures with the team,
/// where neither the room nor the surgeon is ever booked twice at once (both advisory locks, in a fixed order, then the overlap check); the
/// WHO checklist ticked by named staff in phase order; the operation note (the surgeon's or the director's, ClinicalText, signed and then
/// final); completion, which charges the procedure's price items onto the linked admission's or visit's bill; and the day's theatre list
/// (JSON and PDF). Everything about a procedure is clinical: doctors, nurses and the medical director, through <see cref="RecordGuard"/>
/// (area theatre). The team (surgeon, anaesthetist, scrub nurse, assistants) joins the patient's care (TheatreTeam assignments, until 30 days
/// after the end). The list is read by any clinical member without a care relationship (the theatre works from it) and logs a theatre read
/// for every patient on it.
/// </summary>
public sealed class TheatreService(
    IAppDbContext db, ITenantContext tenant, CareAccess access, RecordGuard guard, ClinicalText text, BillingService billing, ICarePdf pdf,
    IFileStorage storage, TimeProvider clock)
{
    public const string RoomTaken = "That theatre is booked at that time. Choose another time or theatre.";
    public const string SurgeonBusy = "The surgeon is booked in theatre at that time.";
    public const string SurgeonOnly = "Only the surgeon or the medical director writes the operation note.";
    public const string NoSelfAdd = "You opened this record for an emergency, so you can't put yourself on the theatre team. Ask a doctor caring for the patient or the medical director.";
    public static readonly TimeSpan FollowUp = TimeSpan.FromDays(30);
    /// <summary>Wave 4 review: the team's care relationship starts this long before the procedure (not at booking).</summary>
    public static readonly TimeSpan TeamLead = TimeSpan.FromDays(2);
    /// <summary>Wave 4 review: bookings start and end at most this far ahead.</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromDays(90);
    private const int MaxNote = 4000;

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    public static long RoomLockKey(Guid tenantId, Guid roomId) =>
        BitConverter.ToInt64(roomId.ToByteArray(), 0) ^ BitConverter.ToInt64(tenantId.ToByteArray(), 8) ^ 0x7EA7_0001;

    public static long SurgeonLockKey(Guid tenantId, Guid surgeonId) =>
        BitConverter.ToInt64(surgeonId.ToByteArray(), 0) ^ BitConverter.ToInt64(tenantId.ToByteArray(), 8) ^ 0x7EA7_0002;

    // ---------- Rooms ----------

    public async Task<IReadOnlyList<TheatreRoomDto>> RoomsAsync(CancellationToken ct)
    {
        await access.CallerAsync(ct);
        return await db.TheatreRooms.AsNoTracking().OrderBy(r => r.Name).Select(r => new TheatreRoomDto(r.Id, r.Name, r.Active)).ToListAsync(ct);
    }

    public async Task<TheatreRoomDto> CreateRoomAsync(SaveTheatreRoomRequest r, CancellationToken ct)
    {
        access.EnsureLeadership(await access.CallerAsync(ct));
        var name = RoomName(r.Name);
        await EnsureUniqueRoomAsync(name, null, ct);
        var room = new TheatreRoom { TenantId = TenantId, Name = name, Active = r.Active ?? true };
        db.TheatreRooms.Add(room);
        await db.SaveChangesAsync(ct);
        return new TheatreRoomDto(room.Id, room.Name, room.Active);
    }

    public async Task<TheatreRoomDto> UpdateRoomAsync(Guid id, SaveTheatreRoomRequest r, CancellationToken ct)
    {
        access.EnsureLeadership(await access.CallerAsync(ct));
        var room = await db.TheatreRooms.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Theatre");
        var name = RoomName(r.Name);
        await EnsureUniqueRoomAsync(name, id, ct);
        room.Name = name;
        room.Active = r.Active ?? room.Active;
        await db.SaveChangesAsync(ct);
        return new TheatreRoomDto(room.Id, room.Name, room.Active);
    }

    private static string RoomName(string? raw)
    {
        var name = raw?.Trim();
        if (string.IsNullOrEmpty(name)) throw BadRequestException.Field("name", "Name the theatre.");
        if (name.Length > 80) throw BadRequestException.Field("name", "Keep the name under 80 characters.");
        return name;
    }

    private async Task EnsureUniqueRoomAsync(string name, Guid? except, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        if (await db.TheatreRooms.AnyAsync(r => r.Name.ToLower() == lower && r.Id != (except ?? Guid.Empty), ct))
            throw new ConflictException("There is already a theatre with that name.", "room_exists");
    }

    /// <summary>The clinic's active doctors and nurses (names and roles only), to choose the team from. Clinical staff.</summary>
    public async Task<IReadOnlyList<TheatreStaffDto>> StaffAsync(CancellationToken ct)
    {
        access.EnsureClinical(await access.CallerAsync(ct));
        return await (from p in db.CareStaffProfiles.AsNoTracking()
                      join m in db.Memberships.AsNoTracking() on p.MembershipId equals m.Id
                      join u in db.Users.AsNoTracking() on p.UserId equals u.Id
                      where m.Status == MembershipStatus.Active && (p.ClinicalRole == ClinicalRole.Doctor || p.ClinicalRole == ClinicalRole.Nurse)
                      orderby u.FullName
                      select new TheatreStaffDto(u.Id, u.FullName, p.ClinicalRole)).ToListAsync(ct);
    }

    // ---------- Booking ----------

    /// <summary>
    /// Books a procedure (clinical; opens the patient's record, so a care relationship or the emergency reason). 400 for missing or bad
    /// fields (a surgeon who isn't an active doctor, a team member who isn't a doctor or nurse, an inactive room, an admission or visit of
    /// another patient, an inactive price item, a time that has passed); 409 <c>room_taken</c> or <c>surgeon_busy</c>; 409 for a deceased
    /// or inactive patient. The team joins the patient's care.
    /// </summary>
    public async Task<ProcedureDto> BookAsync(BookProcedureRequest r, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureClinical(caller);
        if (r.PatientId is not { } patientId) throw BadRequestException.Field("patientId", "Choose a patient.");
        await guard.OpenAsync(patientId, RecordGuard.Areas.Theatre, reason, ct);
        var status = await db.Patients.AsNoTracking().Where(p => p.Id == patientId).Select(p => p.Status).FirstAsync(ct);
        if (status == PatientStatus.Deceased) throw new ConflictException(AppointmentService.PatientDeceased, "patient_deceased");
        if (status == PatientStatus.Inactive) throw new ConflictException(AppointmentService.PatientInactive, "patient_inactive");
        var plan = await ValidateAsync(patientId, r, ct);
        await EnsureNoSelfAddAsync(caller, patientId, plan, [], ct);
        var now = clock.GetUtcNow();

        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(plan.RoomId, plan.SurgeonId, null, ct);
        await EnsureFreeAsync(plan, null, ct);
        var procedure = new TheatreProcedure
        {
            TenantId = TenantId, PatientId = patientId, BookedByUserId = caller.UserId, BookedAt = now, ProcedureName = "",
        };
        Apply(procedure, plan);
        db.TheatreProcedures.Add(procedure);
        await db.SaveChangesAsync(ct);
        await SyncTeamAsync(procedure, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(procedure.Id, ct);
    }

    /// <summary>Changes a booked procedure (room, times, team, links, charges, planned procedure) under the same rules as booking.</summary>
    public async Task<ProcedureDto> UpdateAsync(Guid id, BookProcedureRequest r, string? reason, CancellationToken ct)
    {
        var current = await OpenAsync(id, reason, ct);
        var plan = await ValidateAsync(current.PatientId, r, ct);
        await EnsureNoSelfAddAsync(await access.CallerAsync(ct), current.PatientId, plan, TeamOf(current), ct);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(plan.RoomId, plan.SurgeonId, (current.RoomId, current.SurgeonUserId), ct);
        await db.LockAsync(ProcedureLockKey(id), ct); // after the room and surgeon locks; the tick, charges and completion take only this one
        var procedure = await db.TheatreProcedures.FirstAsync(p => p.Id == id, ct);
        await db.Entry(procedure).ReloadAsync(ct);
        EnsureBooked(procedure);
        await EnsureFreeAsync(plan, id, ct);
        Apply(procedure, plan);
        await SyncTeamAsync(procedure, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>Cancels a booked procedure with a reason (ClinicalText); the room and surgeon are free again and the team's link ends now.</summary>
    public async Task<ProcedureDto> CancelAsync(Guid id, CancelProcedureRequest r, string? reason, CancellationToken ct)
    {
        var current = await OpenAsync(id, reason, ct);
        var why = Clean(r.Reason, 500, "reason", "The reason") ?? throw BadRequestException.Field("reason", "Say why the procedure is cancelled.");
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(current.RoomId, current.SurgeonUserId, null, ct);
        var procedure = await db.TheatreProcedures.FirstAsync(p => p.Id == id, ct);
        await db.Entry(procedure).ReloadAsync(ct);
        EnsureBooked(procedure);
        var now = clock.GetUtcNow();
        procedure.Status = ProcedureStatus.Cancelled;
        procedure.CancelReason = text.Protect(why);
        procedure.CancelledAt = now;
        foreach (var a in await db.CareAssignments.Where(a => a.PatientId == procedure.PatientId && a.Kind == CareAssignmentKind.TheatreTeam
                     && a.ProcedureId == procedure.Id).ToListAsync(ct))
            a.EndedAt = now;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>
    /// Wave 4 review: changes the procedure's bill links (admission, visit) and charges while it is booked or in progress (the rest of the
    /// booking is fixed once the time out starts it), so a final bill or a price item taken off the list never leaves completion stuck.
    /// The same checks as booking (the patient's own admission or visit, active price items, at most 10). 409 <c>procedure_closed</c> once
    /// completed or cancelled. Under the procedure's lock, so it can't cross the completion.
    /// </summary>
    public async Task<ProcedureDto> SetChargesAsync(Guid id, ProcedureChargesRequest r, string? reason, CancellationToken ct)
    {
        var current = await OpenAsync(id, reason, ct);
        var (admissionId, visitId, items) = await ValidateLinksAsync(current.PatientId, r.AdmissionId, r.VisitId, r.PriceItemIds, ct);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(ProcedureLockKey(id), ct);
        var procedure = await db.TheatreProcedures.FirstAsync(p => p.Id == id, ct);
        await db.Entry(procedure).ReloadAsync(ct);
        EnsureOpen(procedure);
        procedure.AdmissionId = admissionId;
        procedure.VisitId = visitId;
        procedure.PriceItemIds = items;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    // ---------- Checklist, note, completion ----------

    /// <summary>
    /// Ticks one checklist item as the caller, now. Phases go in order (409 <c>checklist_order</c>): every sign-in item before any time-out
    /// item, every time-out item before any sign-out item. The first time-out tick starts the procedure (InProgress). A tick is final;
    /// ticking again keeps the first. 409 <c>procedure_closed</c> on a cancelled or completed procedure.
    /// </summary>
    public async Task<ProcedureDto> TickAsync(Guid id, ChecklistTickRequest r, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureClinical(caller);
        var item = TheatreChecklist.Find(r.Item) ?? throw BadRequestException.Field("item", "Choose a checklist item.");
        var procedure = await OpenAsync(id, reason, ct, tracked: true);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(ProcedureLockKey(id), ct);
        await db.Entry(procedure).ReloadAsync(ct);
        if (procedure.Status is ProcedureStatus.Cancelled or ProcedureStatus.Done)
            throw new ConflictException("This procedure is closed: it was completed or cancelled.", "procedure_closed");
        var ticked = await db.TheatreChecklistTicks.Where(t => t.ProcedureId == id).Select(t => t.Item).ToListAsync(ct);
        if (!ticked.Contains(item.Key))
        {
            var phaseIndex = PhaseIndex(item.Phase);
            foreach (var earlier in TheatreChecklist.Phases.Take(phaseIndex))
                if (TheatreChecklist.Items.Any(i => i.Phase == earlier.Phase && !ticked.Contains(i.Key)))
                    throw new ConflictException($"Finish the {earlier.Label.Split(' ')[0].ToLowerInvariant()} {earlier.Label.Split(' ')[1]} first.", "checklist_order");
            db.TheatreChecklistTicks.Add(new TheatreChecklistTick
            {
                TenantId = TenantId, ProcedureId = id, Item = item.Key, TickedBy = caller.UserId, TickedAt = clock.GetUtcNow(),
            });
            if (item.Phase != "SignIn" && procedure.Status == ProcedureStatus.Booked) procedure.Status = ProcedureStatus.InProgress;
            await db.SaveChangesAsync(ct);
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>
    /// Writes (or rewrites) the draft operation note: the procedure's surgeon or the director only (403 otherwise), once the operation has
    /// started (409 <c>procedure_not_started</c>), never after signing (409 <c>note_signed</c>).
    /// </summary>
    public async Task<ProcedureDto> SaveNoteAsync(Guid id, OperationNoteRequest r, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        CareOrders.EnsureDoctor(access, caller, SurgeonOnly);
        var procedure = await OpenAsync(id, reason, ct, tracked: true);
        if (r.BloodLossMl is { } loss && (loss < 0 || loss > 20_000)) throw BadRequestException.Field("bloodLossMl", "Blood loss is 0 to 20,000 ml.");
        // Wave 4 review: under the procedure's lock, re-read, so two first saves make one note and a save can't land after the signature.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(ProcedureLockKey(id), ct);
        await db.Entry(procedure).ReloadAsync(ct);
        EnsureSurgeon(caller, procedure);
        if (procedure.Status is not (ProcedureStatus.InProgress or ProcedureStatus.Done))
            throw new ConflictException("Write the operation note once the operation has started (the time out).", "procedure_not_started");
        var note = await db.OperationNotes.FirstOrDefaultAsync(n => n.ProcedureId == id, ct);
        if (note is not null) await db.Entry(note).ReloadAsync(ct);
        if (note is { Status: NoteStatus.Signed }) throw new ConflictException("The operation note is signed. Add corrections as a new note in the record.", "note_signed");
        if (note is null)
        {
            note = new OperationNote { TenantId = TenantId, ProcedureId = id, PatientId = procedure.PatientId };
            db.OperationNotes.Add(note);
        }
        note.SurgeonUserId = procedure.SurgeonUserId;
        note.Findings = Protected(r.Findings, "findings", "The findings");
        note.ProcedureDone = Protected(r.ProcedureDone, "procedureDone", "The procedure done");
        note.Complications = Protected(r.Complications, "complications", "The complications");
        note.BloodLossMl = r.BloodLossMl;
        note.PostOpInstructions = Protected(r.PostOpInstructions, "postOpInstructions", "The post-op instructions");
        note.WrittenBy = caller.UserId;
        note.WrittenAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>Signs the operation note (the surgeon or the director); it needs the procedure done. Signing again keeps the first.</summary>
    public async Task<ProcedureDto> SignNoteAsync(Guid id, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        CareOrders.EnsureDoctor(access, caller, SurgeonOnly);
        var procedure = await OpenAsync(id, reason, ct, tracked: true);
        // Wave 4 review: the same lock as the save, so the note signed is the note as last saved, and stays as signed.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(ProcedureLockKey(id), ct);
        await db.Entry(procedure).ReloadAsync(ct);
        EnsureSurgeon(caller, procedure);
        var note = await db.OperationNotes.FirstOrDefaultAsync(n => n.ProcedureId == id, ct)
            ?? throw new ConflictException("Write the operation note first.", "no_operation_note");
        await db.Entry(note).ReloadAsync(ct);
        if (note.Status != NoteStatus.Signed)
        {
            if (text.Read(note.ProcedureDone) is null && text.Read(note.Findings) is null)
                throw new ConflictException("Write the findings or the procedure done before signing.", "note_empty");
            note.Status = NoteStatus.Signed;
            note.SignedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>
    /// Completes the procedure (clinical): every sign-out item ticked (409 <c>checklist_incomplete</c>) and the operation note signed (409
    /// <c>operation_note_unsigned</c>). Charges each price item once onto the bill of the linked admission, else the linked visit, else the
    /// patient's current admission, else the patient's open visit (409 <c>no_bill</c> with none), then marks it Done. Under the procedure's
    /// lock, so two completions charge once (409 <c>procedure_closed</c>).
    /// </summary>
    public async Task<ProcedureDto> CompleteAsync(Guid id, string? reason, CancellationToken ct)
    {
        var procedure = await OpenAsync(id, reason, ct, tracked: true);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(ProcedureLockKey(id), ct);
        await db.Entry(procedure).ReloadAsync(ct);
        if (procedure.Status is ProcedureStatus.Cancelled or ProcedureStatus.Done)
            throw new ConflictException("This procedure is closed: it was completed or cancelled.", "procedure_closed");
        var ticked = await db.TheatreChecklistTicks.Where(t => t.ProcedureId == id).Select(t => t.Item).ToListAsync(ct);
        if (TheatreChecklist.Items.Any(i => !ticked.Contains(i.Key)))
            throw new ConflictException("Tick every checklist item, through the sign out, before completing.", "checklist_incomplete");
        if (!await db.OperationNotes.AnyAsync(n => n.ProcedureId == id && n.Status == NoteStatus.Signed, ct))
            throw new ConflictException("The surgeon signs the operation note before the procedure is completed.", "operation_note_unsigned");

        var bill = await BillAsync(procedure, ct);
        // Wave 4 review: a price item taken off the list since booking is skipped (and reported), not a dead end.
        var items = await db.PriceItems.AsNoTracking().Where(i => procedure.PriceItemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var skipped = new List<ProcedureChargeDto>();
        foreach (var itemId in procedure.PriceItemIds)
        {
            if (items.GetValueOrDefault(itemId) is { Active: true }) await billing.AddLineAsync(bill.Id, itemId, 1, $"theatre:{id}", ct);
            else skipped.Add(new ProcedureChargeDto(itemId, items.GetValueOrDefault(itemId)?.Name ?? "", items.GetValueOrDefault(itemId)?.PriceMinor ?? 0));
        }
        procedure.Status = ProcedureStatus.Done;
        procedure.CompletedAt = clock.GetUtcNow();
        procedure.BillId = bill.Id;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ReadAsync(id, ct) with { SkippedCharges = skipped };
    }

    public const string LinkedBillFinal =
        "The bill this procedure is linked to is final (the patient was discharged). Change the procedure's admission or visit link to an open one, then complete it.";

    /// <summary>
    /// The bill the procedure's charges go on: the linked admission's, else the linked visit's, else the patient's current admission's, else
    /// the patient's open visit from the procedure's own (Lagos) day. A final bill is passed over; when a linked bill was final and nothing
    /// else fits, 409 <c>linked_bill_final</c> says to change the link; with no bill at all, 409 <c>no_bill</c>.
    /// </summary>
    private async Task<PatientBill> BillAsync(TheatreProcedure p, CancellationToken ct)
    {
        var linkedFinal = false;
        if (p.AdmissionId is { } admissionId)
        {
            var bill = await billing.OpenBillForAdmissionAsync(p.PatientId, admissionId, ct);
            if (bill.FinalisedAt is null) return bill;
            linkedFinal = true;
        }
        if (p.VisitId is { } visitId)
        {
            var bill = await billing.OpenBillForVisitAsync(p.PatientId, visitId, ct);
            if (bill.FinalisedAt is null) return bill;
            linkedFinal = true;
        }
        var admission = await db.Admissions.AsNoTracking().Where(a => a.PatientId == p.PatientId && a.Status == AdmissionStatus.Admitted)
            .OrderByDescending(a => a.AdmittedAt).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (admission is { } a2 && await billing.OpenBillForAdmissionAsync(p.PatientId, a2, ct) is { FinalisedAt: null } admissionBill) return admissionBill;
        var from = new DateTimeOffset(CareCalendar.Today(p.Start).ToDateTime(TimeOnly.MinValue), CareCalendar.LagosOffset).ToUniversalTime();
        var to = from.AddDays(1);
        var visit = await db.Visits.AsNoTracking().Where(v => v.PatientId == p.PatientId && v.Stage != VisitStage.Done && v.ArrivedAt >= from && v.ArrivedAt < to)
            .OrderByDescending(v => v.ArrivedAt).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        if (visit is { } v2 && await billing.OpenBillForVisitAsync(p.PatientId, v2, ct) is { FinalisedAt: null } visitBill) return visitBill;
        if (linkedFinal) throw new ConflictException(LinkedBillFinal, "linked_bill_final");
        throw new ConflictException("Link this procedure to an admission or a visit (or check the patient in on the day of the procedure) so its charges have a bill.", "no_bill");
    }

    // ---------- Reads ----------

    /// <summary>One procedure (a logged open). 403 for non-clinical staff before the lookup; 404 for another clinic's.</summary>
    public async Task<ProcedureDto> GetAsync(Guid id, string? reason, CancellationToken ct)
    {
        await OpenAsync(id, reason, ct);
        return await ReadAsync(id, ct);
    }

    /// <summary>The patient's procedures, newest first (a logged open).</summary>
    public async Task<IReadOnlyList<ProcedureListItemDto>> ForPatientAsync(Guid patientId, string? reason, CancellationToken ct)
    {
        await guard.OpenAsync(patientId, RecordGuard.Areas.Theatre, reason, ct);
        return (await ListItemsAsync(db.TheatreProcedures.AsNoTracking().Where(p => p.PatientId == patientId), ct)).OrderByDescending(p => p.Start).ToList();
    }

    /// <summary>Wave 4 review: the days around today whose whole theatre list any clinical member reads.</summary>
    public const int ListDaysBack = 7, ListDaysAhead = 30;

    /// <summary>
    /// The day's theatre list (default today, Lagos). Clinical only; logs a theatre read for each patient on it. From
    /// <see cref="ListDaysBack"/> days back to <see cref="ListDaysAhead"/> ahead every clinical member sees the whole list; outside that,
    /// the director still does, and everyone else sees only the procedures whose team they are on (Wave 4 review).
    /// </summary>
    public async Task<TheatreListDto> ListAsync(DateOnly? date, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureClinical(caller);
        var today = CareCalendar.Today(clock.GetUtcNow());
        var day = date ?? today;
        var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), CareCalendar.LagosOffset).ToUniversalTime();
        var to = from.AddDays(1);
        var query = db.TheatreProcedures.AsNoTracking().Where(p => p.Start >= from && p.Start < to && p.Status != ProcedureStatus.Cancelled);
        if (caller.MemberRole != MemberRole.Owner && (day < today.AddDays(-ListDaysBack) || day > today.AddDays(ListDaysAhead)))
        {
            var me = caller.UserId;
            query = query.Where(p => p.SurgeonUserId == me || p.AnaesthetistUserId == me || p.ScrubNurseUserId == me || p.AssistantUserIds.Contains(me));
        }
        var items = await ListItemsAsync(query, ct);
        await guard.LogReadAsync(caller, items.Select(i => i.PatientId), RecordGuard.Areas.Theatre, ct);
        var rooms = await db.TheatreRooms.AsNoTracking().OrderBy(r => r.Name).Select(r => new TheatreRoomDto(r.Id, r.Name, r.Active)).ToListAsync(ct);
        return new TheatreListDto(day, rooms, items.OrderBy(i => i.RoomName).ThenBy(i => i.Start).ToList());
    }

    /// <summary>The day's theatre list as a printable A4 landscape PDF (the same read and log as the list).</summary>
    public async Task<(byte[] Pdf, string FileName)> ListPdfAsync(DateOnly? date, CancellationToken ct)
    {
        var list = await ListAsync(date, ct);
        var clinic = await db.ClinicProfiles.AsNoTracking().FirstAsync(ct);
        var logo = await PrescriptionService.LogoAsync(storage, clinic.LogoKey, ct);
        string Time(DateTimeOffset t) => t.ToOffset(CareCalendar.LagosOffset).ToString("HH:mm", CultureInfo.InvariantCulture);
        var rows = list.Procedures.Select(p => new TheatreListPdfRow($"{Time(p.Start)}–{Time(p.End)}", p.RoomName, $"{p.PatientName}\n{p.PatientNumber}",
            p.ProcedureName, string.Join("\n", new[]
            {
                $"Surgeon: {p.SurgeonName}", p.AnaesthetistName is null ? null : $"Anaesthetist: {p.AnaesthetistName}",
                p.ScrubNurseName is null ? null : $"Scrub nurse: {p.ScrubNurseName}", p.AssistantNames.Count == 0 ? null : $"Assistants: {string.Join(", ", p.AssistantNames)}",
            }.Where(s => s is not null)), p.Status.ToString())).ToList();
        var data = new TheatreListPdfData(clinic.Name, clinic.Address, clinic.Phone, logo, list.Date.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture),
            CareCalendar.Today(clock.GetUtcNow()).ToString("d MMMM yyyy", CultureInfo.InvariantCulture), rows);
        return (await pdf.TheatreListAsync(data, ct), $"theatre-list-{list.Date:yyyy-MM-dd}.pdf");
    }

    // ---------- Internals ----------

    private sealed record Plan(
        Guid RoomId, string ProcedureName, DateTimeOffset Start, DateTimeOffset End, Guid SurgeonId, Guid? AnaesthetistId, Guid? ScrubNurseId,
        List<Guid> Assistants, Guid? AdmissionId, Guid? VisitId, List<Guid> PriceItems);

    private async Task<Plan> ValidateAsync(Guid patientId, BookProcedureRequest r, CancellationToken ct)
    {
        if (r.RoomId is not { } roomId || !await db.TheatreRooms.AnyAsync(x => x.Id == roomId && x.Active, ct))
            throw BadRequestException.Field("roomId", "Choose an active theatre.");
        var name = Clean(r.ProcedureName, 300, "procedureName", "The procedure") ?? throw BadRequestException.Field("procedureName", "Name the planned procedure.");
        if (r.Start is not { } startAt) throw BadRequestException.Field("start", "Choose a start time.");
        if (r.End is not { } endAt) throw BadRequestException.Field("end", "Choose an end time.");
        var start = startAt.ToUniversalTime();
        var end = endAt.ToUniversalTime();
        if (end <= start) throw BadRequestException.Field("end", "The end must be after the start.");
        if (end - start > TimeSpan.FromHours(24)) throw BadRequestException.Field("end", "A booking is at most 24 hours long.");
        var now = clock.GetUtcNow();
        if (end <= now) throw BadRequestException.Field("start", "That time has passed. Choose a later one.");
        if (start > now + Horizon) throw BadRequestException.Field("start", "Book at most 90 days ahead.");
        if (end > now + Horizon) throw BadRequestException.Field("end", "Book at most 90 days ahead: the procedure must end within them.");

        var doctors = await ActiveStaffAsync(ct);
        if (r.SurgeonUserId is not { } surgeonId || doctors.GetValueOrDefault(surgeonId) != ClinicalRole.Doctor)
            throw BadRequestException.Field("surgeonUserId", "Choose a surgeon: one of the clinic's doctors.");
        bool Clinical(Guid id) => doctors.GetValueOrDefault(id) is ClinicalRole.Doctor or ClinicalRole.Nurse;
        if (r.AnaesthetistUserId is { } an && !Clinical(an)) throw BadRequestException.Field("anaesthetistUserId", "Choose a doctor or nurse.");
        if (r.ScrubNurseUserId is { } sn && !Clinical(sn)) throw BadRequestException.Field("scrubNurseUserId", "Choose a nurse or doctor.");
        var assistants = (r.AssistantUserIds ?? []).Distinct().ToList();
        if (assistants.Count > 6) throw BadRequestException.Field("assistantUserIds", "At most 6 assistants.");
        if (assistants.Any(a => !Clinical(a))) throw BadRequestException.Field("assistantUserIds", "Assistants are the clinic's doctors and nurses.");

        var (admissionId, visitId, items) = await ValidateLinksAsync(patientId, r.AdmissionId, r.VisitId, r.PriceItemIds, ct);
        return new Plan(roomId, name, start, end, surgeonId, r.AnaesthetistUserId, r.ScrubNurseUserId, assistants, admissionId, visitId, items);
    }

    /// <summary>The bill links (the patient's own admission or visit) and the charges (at most 10, on the active price list). 400 otherwise.</summary>
    private async Task<(Guid? AdmissionId, Guid? VisitId, List<Guid> Items)> ValidateLinksAsync(
        Guid patientId, Guid? admissionId, Guid? visitId, IReadOnlyList<Guid>? priceItemIds, CancellationToken ct)
    {
        if (admissionId is { } aid && !await db.Admissions.AnyAsync(a => a.Id == aid && a.PatientId == patientId, ct))
            throw BadRequestException.Field("admissionId", "That admission isn't this patient's.");
        if (visitId is { } vid && !await db.Visits.AnyAsync(v => v.Id == vid && v.PatientId == patientId, ct))
            throw BadRequestException.Field("visitId", "That visit isn't this patient's.");
        var items = (priceItemIds ?? []).Distinct().ToList();
        if (items.Count > 10) throw BadRequestException.Field("priceItemIds", "At most 10 charges.");
        if (items.Count > 0 && await db.PriceItems.CountAsync(i => items.Contains(i.Id) && i.Active, ct) != items.Count)
            throw BadRequestException.Field("priceItemIds", "Choose items on the active price list.");
        return (admissionId, visitId, items);
    }

    /// <summary>The clinic's active members with a clinical role, by user id.</summary>
    private async Task<Dictionary<Guid, ClinicalRole>> ActiveStaffAsync(CancellationToken ct) =>
        await (from p in db.CareStaffProfiles.AsNoTracking()
               join m in db.Memberships.AsNoTracking() on p.MembershipId equals m.Id
               where m.Status == MembershipStatus.Active && (p.ClinicalRole == ClinicalRole.Doctor || p.ClinicalRole == ClinicalRole.Nurse)
               select new { p.UserId, p.ClinicalRole }).ToDictionaryAsync(x => x.UserId, x => x.ClinicalRole, ct);

    /// <summary>The room and surgeon locks (and, on a change, the old ones too), in ascending key order so two bookings never deadlock.</summary>
    private async Task LockAsync(Guid roomId, Guid surgeonId, (Guid Room, Guid Surgeon)? previous, CancellationToken ct)
    {
        var keys = new List<long> { RoomLockKey(TenantId, roomId), SurgeonLockKey(TenantId, surgeonId) };
        if (previous is { } p) keys.AddRange([RoomLockKey(TenantId, p.Room), SurgeonLockKey(TenantId, p.Surgeon)]);
        foreach (var key in keys.Distinct().Order()) await db.LockAsync(key, ct);
    }

    private async Task EnsureFreeAsync(Plan plan, Guid? except, CancellationToken ct)
    {
        var skip = except ?? Guid.Empty;
        var live = db.TheatreProcedures.Where(p => p.Id != skip && p.Status != ProcedureStatus.Cancelled && p.Status != ProcedureStatus.Done
                                                   && p.Start < plan.End && p.End > plan.Start);
        if (await live.AnyAsync(p => p.RoomId == plan.RoomId, ct)) throw new ConflictException(RoomTaken, "room_taken");
        if (await live.AnyAsync(p => p.SurgeonUserId == plan.SurgeonId, ct)) throw new ConflictException(SurgeonBusy, "surgeon_busy");
    }

    private void Apply(TheatreProcedure p, Plan plan)
    {
        p.RoomId = plan.RoomId;
        p.ProcedureName = text.Protect(plan.ProcedureName)!;
        p.Start = plan.Start;
        p.End = plan.End;
        p.SurgeonUserId = plan.SurgeonId;
        p.AnaesthetistUserId = plan.AnaesthetistId;
        p.ScrubNurseUserId = plan.ScrubNurseId;
        p.AssistantUserIds = plan.Assistants;
        p.AdmissionId = plan.AdmissionId;
        p.VisitId = plan.VisitId;
        p.PriceItemIds = plan.PriceItems;
    }

    /// <summary>
    /// The team's care relationships for this procedure (TheatreTeam, with <see cref="CareAssignment.ProcedureId"/>, starting
    /// <see cref="TeamLead"/> before the procedure's start and ending 30 days after its end): added for new members, moved with the
    /// procedure for members who stay, ended now for members taken off.
    /// </summary>
    private async Task SyncTeamAsync(TheatreProcedure p, CancellationToken ct)
    {
        var team = TeamOf(p);
        var now = clock.GetUtcNow();
        var current = await db.CareAssignments.Where(a => a.PatientId == p.PatientId && a.Kind == CareAssignmentKind.TheatreTeam && a.ProcedureId == p.Id
                                                          && (a.EndedAt == null || a.EndedAt > now)).ToListAsync(ct);
        foreach (var a in current)
        {
            var stays = team.Contains(a.StaffUserId);
            a.EndedAt = stays ? p.End + FollowUp : now;
            if (stays) a.StartsAt = p.Start - TeamLead;
        }
        foreach (var member in team.Where(m => current.All(a => a.StaffUserId != m)))
            db.CareAssignments.Add(new CareAssignment
            {
                TenantId = TenantId, PatientId = p.PatientId, StaffUserId = member, Kind = CareAssignmentKind.TheatreTeam, ProcedureId = p.Id,
                StartsAt = p.Start - TeamLead, EndedAt = p.End + FollowUp,
            });
    }

    /// <summary>The procedure's team: the surgeon, anaesthetist, scrub nurse and assistants.</summary>
    private static List<Guid> TeamOf(TheatreProcedure p) =>
        new[] { p.SurgeonUserId }.Concat(new[] { p.AnaesthetistUserId, p.ScrubNurseUserId }.Where(x => x is not null).Select(x => x!.Value))
            .Concat(p.AssistantUserIds).Distinct().ToList();

    private static List<Guid> TeamOf(Plan plan) =>
        new[] { plan.SurgeonId }.Concat(new[] { plan.AnaesthetistId, plan.ScrubNurseId }.Where(x => x is not null).Select(x => x!.Value))
            .Concat(plan.Assistants).Distinct().ToList();

    /// <summary>
    /// Wave 4 review: a caller who reached the record only through an emergency open (no care relationship; not the director) can't put
    /// themselves on the team, which would give them a care relationship. 403. Staying on a team they were already on is fine.
    /// </summary>
    private async Task EnsureNoSelfAddAsync(CareCaller caller, Guid patientId, Plan plan, IReadOnlyCollection<Guid> previousTeam, CancellationToken ct)
    {
        if (caller.MemberRole == MemberRole.Owner || previousTeam.Contains(caller.UserId) || !TeamOf(plan).Contains(caller.UserId)) return;
        if (!await RecordGuard.HasRelationshipAsync(db, patientId, caller.UserId, clock.GetUtcNow(), ct)) throw new ForbiddenException(NoSelfAdd);
    }

    /// <summary>Clinical first (403 before any lookup), then the procedure (404), then the logged open of its patient.</summary>
    private async Task<TheatreProcedure> OpenAsync(Guid id, string? reason, CancellationToken ct, bool tracked = false)
    {
        access.EnsureClinical(await access.CallerAsync(ct));
        var query = tracked ? db.TheatreProcedures : db.TheatreProcedures.AsNoTracking();
        var procedure = await query.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Procedure");
        await guard.OpenAsync(procedure.PatientId, RecordGuard.Areas.Theatre, reason, ct);
        return procedure;
    }

    private static void EnsureOpen(TheatreProcedure p)
    {
        if (p.Status is ProcedureStatus.Cancelled or ProcedureStatus.Done)
            throw new ConflictException("This procedure is closed: it was completed or cancelled.", "procedure_closed");
    }

    private static void EnsureBooked(TheatreProcedure p)
    {
        if (p.Status != ProcedureStatus.Booked)
            throw new ConflictException("Only a booked procedure can be changed or cancelled (this one has started, finished or been cancelled).", "procedure_not_booked");
    }

    private static void EnsureSurgeon(CareCaller caller, TheatreProcedure p)
    {
        if (caller.MemberRole != MemberRole.Owner && caller.UserId != p.SurgeonUserId) throw new ForbiddenException(SurgeonOnly);
    }

    private static int PhaseIndex(string phase)
    {
        for (var i = 0; i < TheatreChecklist.Phases.Count; i++) if (TheatreChecklist.Phases[i].Phase == phase) return i;
        return 0;
    }

    private static long ProcedureLockKey(Guid id) => BitConverter.ToInt64(id.ToByteArray(), 8) ^ 0x7EA7_0003;

    private static string? Clean(string? raw, int max, string field, string what)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        if (value is { Length: var n } && n > max)
            throw BadRequestException.Field(field, $"{what} can have at most {max.ToString("N0", CultureInfo.InvariantCulture)} characters.");
        return value;
    }

    private string? Protected(string? raw, string field, string what) => Clean(raw, MaxNote, field, what) is { } v ? text.Protect(v) : null;

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private async Task<List<ProcedureListItemDto>> ListItemsAsync(IQueryable<TheatreProcedure> query, CancellationToken ct)
    {
        var rows = await (from p in query
                          join pt in db.Patients.AsNoTracking() on p.PatientId equals pt.Id
                          join r in db.TheatreRooms.AsNoTracking() on p.RoomId equals r.Id
                          orderby p.Start
                          select new { P = p, pt.Number, Name = pt.FirstName + " " + pt.LastName, Room = r.Name }).Take(500).ToListAsync(ct);
        var ids = rows.Select(x => x.P.Id).ToList();
        var ticks = (await db.TheatreChecklistTicks.AsNoTracking().Where(t => ids.Contains(t.ProcedureId)).Select(t => t.ProcedureId).ToListAsync(ct))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var names = await NamesAsync(rows.SelectMany(x => Team(x.P)), ct);
        string? Name(Guid? id) => id is { } v ? names.GetValueOrDefault(v, "") : null;
        return rows.Select(x => new ProcedureListItemDto(x.P.Id, x.P.PatientId, x.Number, x.Name, x.P.RoomId, x.Room, text.Read(x.P.ProcedureName) ?? "",
            x.P.Start, x.P.End, x.P.Status, Name(x.P.SurgeonUserId)!, Name(x.P.AnaesthetistUserId), Name(x.P.ScrubNurseUserId),
            x.P.AssistantUserIds.Select(a => names.GetValueOrDefault(a, "")).ToList(), ticks.GetValueOrDefault(x.P.Id), TheatreChecklist.Items.Count)).ToList();
    }

    private static IEnumerable<Guid> Team(TheatreProcedure p) =>
        new[] { p.SurgeonUserId, p.BookedByUserId }.Concat(new[] { p.AnaesthetistUserId, p.ScrubNurseUserId }.Where(x => x is not null).Select(x => x!.Value))
            .Concat(p.AssistantUserIds);

    private async Task<ProcedureDto> ReadAsync(Guid id, CancellationToken ct)
    {
        var p = await db.TheatreProcedures.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var patient = await db.Patients.AsNoTracking().Where(x => x.Id == p.PatientId).Select(x => new { x.Number, x.FirstName, x.LastName }).FirstAsync(ct);
        var room = await db.TheatreRooms.AsNoTracking().Where(r => r.Id == p.RoomId).Select(r => r.Name).FirstAsync(ct);
        var ticks = await db.TheatreChecklistTicks.AsNoTracking().Where(t => t.ProcedureId == id).ToListAsync(ct);
        var note = await db.OperationNotes.AsNoTracking().FirstOrDefaultAsync(n => n.ProcedureId == id, ct);
        var names = await NamesAsync(Team(p).Concat(ticks.Select(t => t.TickedBy)).Concat(note is null ? [] : [note.WrittenBy, note.SurgeonUserId]), ct);
        string Name(Guid u) => names.GetValueOrDefault(u, "");
        TeamMemberDto? Member(Guid? u) => u is { } v ? new TeamMemberDto(v, Name(v)) : null;
        var items = await db.PriceItems.AsNoTracking().Where(i => p.PriceItemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var checklist = TheatreChecklist.Phases.Select(phase =>
        {
            var phaseItems = TheatreChecklist.Items.Where(i => i.Phase == phase.Phase).Select(i =>
            {
                var tick = ticks.FirstOrDefault(t => t.Item == i.Key);
                return new ChecklistItemDto(i.Key, i.Label, tick is null ? null : Name(tick.TickedBy), tick?.TickedAt);
            }).ToList();
            return new ChecklistPhaseDto(phase.Phase, phase.Label, phaseItems.All(i => i.TickedAt is not null), phaseItems);
        }).ToList();
        return new ProcedureDto(p.Id, p.PatientId, patient.Number, $"{patient.FirstName} {patient.LastName}", p.RoomId, room, text.Read(p.ProcedureName) ?? "",
            p.Start, p.End, p.Status, Member(p.SurgeonUserId)!, Member(p.AnaesthetistUserId), Member(p.ScrubNurseUserId),
            p.AssistantUserIds.Select(a => new TeamMemberDto(a, Name(a))).ToList(), p.AdmissionId, p.VisitId,
            p.PriceItemIds.Where(items.ContainsKey).Select(i => new ProcedureChargeDto(i, items[i].Name, items[i].PriceMinor)).ToList(),
            Name(p.BookedByUserId), p.BookedAt, text.Read(p.CancelReason), p.CompletedAt, p.BillId, checklist,
            note is null ? null : new OperationNoteDto(note.SurgeonUserId, Name(note.SurgeonUserId), text.Read(note.Findings), text.Read(note.ProcedureDone),
                text.Read(note.Complications), note.BloodLossMl, text.Read(note.PostOpInstructions), note.Status, Name(note.WrittenBy), note.WrittenAt, note.SignedAt));
    }
}
