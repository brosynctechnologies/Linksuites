using Saas.Domain.Common;

namespace Saas.Domain.Care;

// ---------- HMO claims (wave 4, module 4c item 3) ----------

/// <summary>
/// A health maintenance organisation the clinic bills: its name, contact, the email claims go to and the clinic's own notes on its tariff.
/// The owner chose one generic claim file for every HMO, so nothing here describes a file format. Not patient data.
/// </summary>
[Audited]
public class HmoProvider : TenantEntity
{
    public required string Name { get; set; }
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? ClaimEmail { get; set; }
    public string? TariffNotes { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>
/// A patient's HMO cover (one per patient): the HMO, the scheme (plan), the member number, the expiry and whether the patient is the
/// principal member or a dependant (with the principal's name). Patient data: reads are written to the access log, and it is never
/// [Audited] (the automatic audit would copy the member number); the service writes ids-only audit rows.
/// </summary>
public class PatientHmoCover : TenantEntity
{
    public Guid PatientId { get; set; }
    public Guid ProviderId { get; set; }
    public required string Scheme { get; set; }
    public required string MemberNumber { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public bool Principal { get; set; } = true;
    public string? PrincipalName { get; set; }
}

/// <summary>Draft (still being put together), Submitted (sent to the HMO), PartPaid, Paid or Rejected. Moved by hand.</summary>
public enum HmoClaimStatus { Draft, Submitted, PartPaid, Paid, Rejected }

/// <summary>
/// One monthly claim to one HMO: the encounters (bills) with an HMO share in that Lagos month that weren't already on an open claim,
/// frozen into <see cref="HmoClaimLine"/> rows when the claim is made. Money in kobo. <see cref="WrittenOffMinor"/> is what the HMO
/// will not pay (set when the claim is closed as Paid or Rejected: total − paid).
/// </summary>
[Audited]
public class HmoClaim : TenantEntity
{
    public Guid ProviderId { get; set; }
    /// <summary>The first day of the claimed month.</summary>
    public DateOnly Month { get; set; }
    public HmoClaimStatus Status { get; set; } = HmoClaimStatus.Draft;
    public int Encounters { get; set; }
    public long TotalMinor { get; set; }
    public long PaidMinor { get; set; }
    public long WrittenOffMinor { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>The note given with the last status change.</summary>
    public string? Note { get; set; }
}

/// <summary>
/// One encounter on a claim, frozen when the claim is made: the patient's name, number and member number, the service date, the bill,
/// the diagnosis codes (codes only, never the diagnosis text) and the covered services with their amounts. Not [Audited]: it holds
/// diagnosis codes.
/// </summary>
public class HmoClaimLine : TenantEntity
{
    public Guid ClaimId { get; set; }
    public Guid BillId { get; set; }
    public Guid PatientId { get; set; }
    public required string PatientName { get; set; }
    public required string PatientNumber { get; set; }
    public required string MemberNumber { get; set; }
    public string? Scheme { get; set; }
    public required string BillNumber { get; set; }
    public DateOnly ServiceDate { get; set; }
    public List<string> DiagnosisCodes { get; set; } = [];
    public List<HmoClaimService> Services { get; set; } = [];
    /// <summary>The HMO's share of the bill (the sum of <see cref="Services"/>' shares).</summary>
    public long AmountMinor { get; set; }
}

/// <summary>A covered service on a claim line: the bill line's name, quantity, amount and the HMO's share of it.</summary>
public class HmoClaimService
{
    public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public long AmountMinor { get; set; }
    public long HmoMinor { get; set; }
}

/// <summary>A status change on a claim, with its note, by whom and when.</summary>
public class HmoClaimEvent : TenantEntity
{
    public Guid ClaimId { get; set; }
    public HmoClaimStatus From { get; set; }
    public HmoClaimStatus To { get; set; }
    public string? Note { get; set; }
    public Guid ByUserId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>Money an HMO paid against a claim (by transfer usually), recorded by the cashier or the medical director.</summary>
[Audited]
public class HmoPayment : TenantEntity
{
    public Guid ClaimId { get; set; }
    public Guid ProviderId { get; set; }
    public long AmountMinor { get; set; }
    public DateOnly ReceivedOn { get; set; }
    public PayMethod Method { get; set; } = PayMethod.Transfer;
    public string? Reference { get; set; }
    public Guid RecordedByUserId { get; set; }
    public DateTimeOffset At { get; set; }
}
