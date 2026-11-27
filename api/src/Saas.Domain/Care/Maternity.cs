using Saas.Domain.Common;

namespace Saas.Domain.Care;

// ---------- Maternity (wave 4, module 4c item 4) ----------

/// <summary>Active (antenatal), Delivered (a delivery is recorded), or Ended without a delivery here (a miscarriage, a transfer).</summary>
public enum PregnancyStatus { Active, Delivered, Ended }

/// <summary>
/// One pregnancy: the dates (LMP, EDD: from the LMP + 280 days when not given), gravida and parity, and booking notes. Clinical: read
/// through RecordGuard (area maternity). Free text through <c>ClinicalText</c>. Not [Audited].
/// </summary>
public class Pregnancy : TenantEntity
{
    public Guid PatientId { get; set; }
    public DateOnly? Lmp { get; set; }
    public DateOnly Edd { get; set; }
    public int? Gravida { get; set; }
    public int? Parity { get; set; }
    public PregnancyStatus Status { get; set; } = PregnancyStatus.Active;
    public string? Notes { get; set; }
    public Guid BookedByUserId { get; set; }
    public DateTimeOffset BookedAt { get; set; }
    /// <summary>Why it ended without a delivery here (ClinicalText).</summary>
    public string? EndReason { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>
/// An antenatal visit on the antenatal card: gestation (days, from the EDD at the visit date), fundal height, foetal heart rate, blood
/// pressure, weight, urinalysis and notes (ClinicalText), with the risk flags computed when it was recorded. The patient's portal shows it
/// once a doctor has reviewed it. Not [Audited].
/// </summary>
public class AntenatalVisit : TenantEntity
{
    public Guid PregnancyId { get; set; }
    public Guid PatientId { get; set; }
    public DateOnly VisitDate { get; set; }
    public int GestationDays { get; set; }
    public decimal? FundalHeightCm { get; set; }
    public int? FoetalHeartRate { get; set; }
    public int? Systolic { get; set; }
    public int? Diastolic { get; set; }
    public decimal? WeightKg { get; set; }
    public string? Urinalysis { get; set; }
    public string? Notes { get; set; }
    public List<string> Flags { get; set; } = [];
    public Guid RecordedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

public enum DeliveryMode { Vaginal, AssistedVaginal, Caesarean }

public enum BabyOutcome { LiveBirth, Stillbirth, NeonatalDeath }

/// <summary>One baby of a delivery: sex, birth weight, Apgar at 1 and 5 minutes, outcome.</summary>
public class DeliveryBaby
{
    public PatientSex Sex { get; set; }
    public int? WeightGrams { get; set; }
    public int? Apgar1 { get; set; }
    public int? Apgar5 { get; set; }
    public BabyOutcome Outcome { get; set; }
}

/// <summary>The delivery of a pregnancy (one per pregnancy): when, how, the babies and the mother's condition (ClinicalText). Not [Audited].</summary>
public class DeliveryRecord : TenantEntity
{
    public Guid PregnancyId { get; set; }
    public Guid PatientId { get; set; }
    public DateTimeOffset DeliveredAt { get; set; }
    public DeliveryMode Mode { get; set; }
    public List<DeliveryBaby> Babies { get; set; } = [];
    public string? MotherCondition { get; set; }
    public string? Notes { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>A postnatal check after the delivery: the mother's blood pressure and temperature, notes on mother and baby (ClinicalText), flags.</summary>
public class PostnatalCheck : TenantEntity
{
    public Guid PregnancyId { get; set; }
    public Guid PatientId { get; set; }
    public DateOnly CheckDate { get; set; }
    public int? Systolic { get; set; }
    public int? Diastolic { get; set; }
    public decimal? TemperatureC { get; set; }
    public string? MotherNotes { get; set; }
    public string? BabyNotes { get; set; }
    public List<string> Flags { get; set; } = [];
    public Guid RecordedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}
