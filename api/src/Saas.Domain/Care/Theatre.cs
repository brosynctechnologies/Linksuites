using Saas.Domain.Common;

namespace Saas.Domain.Care;

// ---------- Theatre scheduling (wave 4, module 4c item 5) ----------

/// <summary>An operating theatre. Leadership sets them up; an inactive room keeps its old bookings but takes no new ones.</summary>
[Audited]
public class TheatreRoom : TenantEntity
{
    public required string Name { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>Booked (on the list), InProgress (the time out has started), Done (signed out and charged), or Cancelled.</summary>
public enum ProcedureStatus { Booked, InProgress, Done, Cancelled }

/// <summary>
/// A booked operation: the patient, the planned procedure (ClinicalText), the room and times (UTC), and the team. No room and no surgeon is
/// ever booked twice at once (advisory locks per room and per surgeon, checked under both). The price items are charged onto the bill of
/// the linked admission or visit when the procedure is completed. Clinical: read through RecordGuard (area theatre). Not [Audited].
/// </summary>
public class TheatreProcedure : TenantEntity
{
    public Guid PatientId { get; set; }
    public Guid RoomId { get; set; }
    /// <summary>The planned procedure (ClinicalText).</summary>
    public required string ProcedureName { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public Guid SurgeonUserId { get; set; }
    public Guid? AnaesthetistUserId { get; set; }
    public Guid? ScrubNurseUserId { get; set; }
    public List<Guid> AssistantUserIds { get; set; } = [];
    /// <summary>The admission (inpatient) or visit (day case) whose bill the charges go on; one of them is needed by completion.</summary>
    public Guid? AdmissionId { get; set; }
    public Guid? VisitId { get; set; }
    /// <summary>The price items charged at completion (one of each).</summary>
    public List<Guid> PriceItemIds { get; set; } = [];
    public ProcedureStatus Status { get; set; } = ProcedureStatus.Booked;
    public Guid BookedByUserId { get; set; }
    public DateTimeOffset BookedAt { get; set; }
    /// <summary>Why it was cancelled (ClinicalText).</summary>
    public string? CancelReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>The bill the charges went on at completion.</summary>
    public Guid? BillId { get; set; }
}

/// <summary>One ticked item of the WHO-style surgical safety checklist (sign in, time out, sign out): who ticked it and when. Ticks are final.</summary>
public class TheatreChecklistTick : TenantEntity
{
    public Guid ProcedureId { get; set; }
    /// <summary>The item's key (see <c>TheatreChecklist</c>).</summary>
    public required string Item { get; set; }
    public Guid TickedBy { get; set; }
    public DateTimeOffset TickedAt { get; set; }
}

/// <summary>
/// The operation note (one per procedure): surgeon, findings, the procedure done, complications, estimated blood loss and post-op
/// instructions. Free text through ClinicalText. A draft until the surgeon (or the director) signs it; a signed note is final. Not [Audited].
/// </summary>
public class OperationNote : TenantEntity
{
    public Guid ProcedureId { get; set; }
    public Guid PatientId { get; set; }
    public Guid SurgeonUserId { get; set; }
    public string? Findings { get; set; }
    public string? ProcedureDone { get; set; }
    public string? Complications { get; set; }
    public int? BloodLossMl { get; set; }
    public string? PostOpInstructions { get; set; }
    public NoteStatus Status { get; set; } = NoteStatus.Draft;
    public Guid WrittenBy { get; set; }
    public DateTimeOffset WrittenAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
}
