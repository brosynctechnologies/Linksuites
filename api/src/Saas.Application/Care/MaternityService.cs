using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.Application.Care;

/// <summary>A new pregnancy (or its corrected dates): the LMP or the EDD (the EDD is LMP + 280 days when only the LMP is given).</summary>
public sealed record SavePregnancyRequest(DateOnly? Lmp, DateOnly? Edd, int? Gravida, int? Parity, string? Notes);
public sealed record EndPregnancyRequest(string? Reason);
public sealed record AntenatalVisitRequest(
    DateOnly? VisitDate, decimal? FundalHeightCm, int? FoetalHeartRate, int? Systolic, int? Diastolic, decimal? WeightKg, string? Urinalysis, string? Notes);
public sealed record DeliveryBabyRequest(PatientSex? Sex, int? WeightGrams, int? Apgar1, int? Apgar5, BabyOutcome? Outcome);
public sealed record DeliveryRequest(DateTimeOffset? DeliveredAt, DeliveryMode? Mode, IReadOnlyList<DeliveryBabyRequest>? Babies, string? MotherCondition, string? Notes);
public sealed record PostnatalCheckRequest(DateOnly? CheckDate, int? Systolic, int? Diastolic, decimal? TemperatureC, string? MotherNotes, string? BabyNotes);

/// <summary>A pregnancy in the patient's list. <c>GestationDays</c> is today's while it is active (null otherwise).</summary>
public sealed record PregnancySummaryDto(
    Guid Id, Guid PatientId, DateOnly? Lmp, DateOnly Edd, int? Gravida, int? Parity, PregnancyStatus Status, int? GestationDays, DateTimeOffset BookedAt,
    int Visits, IReadOnlyList<string> RiskFlags);

public sealed record AntenatalVisitDto(
    Guid Id, DateOnly VisitDate, int GestationDays, string Gestation, decimal? FundalHeightCm, int? FoetalHeartRate, int? Systolic, int? Diastolic,
    decimal? WeightKg, string? Urinalysis, string? Notes, IReadOnlyList<string> Flags, string RecordedByName, DateTimeOffset RecordedAt,
    string? ReviewedByName, DateTimeOffset? ReviewedAt);

public sealed record DeliveryBabyDto(PatientSex Sex, int? WeightGrams, int? Apgar1, int? Apgar5, BabyOutcome Outcome);
public sealed record DeliveryDto(
    DateTimeOffset DeliveredAt, int GestationDays, string Gestation, DeliveryMode Mode, IReadOnlyList<DeliveryBabyDto> Babies, string? MotherCondition,
    string? Notes, string RecordedByName, DateTimeOffset RecordedAt);
public sealed record PostnatalCheckDto(
    Guid Id, DateOnly CheckDate, int DaysAfterDelivery, int? Systolic, int? Diastolic, decimal? TemperatureC, string? MotherNotes, string? BabyNotes,
    IReadOnlyList<string> Flags, string RecordedByName, DateTimeOffset RecordedAt);

/// <summary>The antenatal card: the pregnancy, its visits (oldest first), the delivery and the postnatal checks, and every risk flag raised.</summary>
public sealed record AntenatalCardDto(
    Guid Id, Guid PatientId, string PatientNumber, string PatientName, int AgeYears, DateOnly? Lmp, DateOnly Edd, int? Gravida, int? Parity,
    PregnancyStatus Status, int? GestationDays, string? Gestation, string? Notes, string? EndReason, DateTimeOffset BookedAt, string BookedByName,
    IReadOnlyList<AntenatalVisitDto> Visits, DeliveryDto? Delivery, IReadOnlyList<PostnatalCheckDto> PostnatalChecks, IReadOnlyList<string> RiskFlags);

/// <summary>
/// The portal's antenatal card: the dates and the visits a doctor has reviewed, measurements and risk flags only (no staff names or ids, no
/// free-text notes, no urinalysis).
/// </summary>
public sealed record PortalAntenatalVisitDto(
    DateOnly VisitDate, string Gestation, decimal? FundalHeightCm, int? FoetalHeartRate, int? Systolic, int? Diastolic, decimal? WeightKg,
    IReadOnlyList<string> Flags);
public sealed record PortalAntenatalCardDto(Guid Id, DateOnly? Lmp, DateOnly Edd, PregnancyStatus Status, IReadOnlyList<PortalAntenatalVisitDto> Visits);

/// <summary>Gestation and the maternity risk flags: the one place their thresholds live.</summary>
public static class MaternityRules
{
    public const string HighBp = "High blood pressure";
    public const string SevereBp = "Severe high blood pressure";
    public const string FoetalHeart = "Foetal heart rate outside 110–160";
    public const string FundalHeight = "Fundal height differs from gestation";
    public const string Fever = "High temperature";

    /// <summary>The flags that tell the patient's doctors (as critical vitals do).</summary>
    public static readonly IReadOnlySet<string> Risks = new HashSet<string>(StringComparer.Ordinal) { HighBp, SevereBp, FoetalHeart, Fever };

    /// <summary>Days of gestation on <paramref name="on"/> from the EDD (280 days at the EDD).</summary>
    public static int GestationDays(DateOnly edd, DateOnly on) => 280 - (edd.DayNumber - on.DayNumber);

    /// <summary>"32w 4d".</summary>
    public static string Label(int days) => $"{days / 7}w {days % 7}d";

    /// <summary>
    /// Blood pressure: 160/110 or above is severe, 140/90 or above high (either number). Foetal heart rate outside 110–160. Fundal height
    /// more than 3 cm from the weeks of gestation between 20 and 40 weeks.
    /// </summary>
    public static List<string> AntenatalFlags(int gestationDays, decimal? fundalHeightCm, int? foetalHeartRate, int? systolic, int? diastolic)
    {
        var flags = BpFlags(systolic, diastolic);
        if (foetalHeartRate is { } fhr && (fhr < 110 || fhr > 160)) flags.Add(FoetalHeart);
        var weeks = gestationDays / 7m;
        if (fundalHeightCm is { } fh && weeks >= 20 && weeks <= 40 && Math.Abs(fh - weeks) > 3) flags.Add(FundalHeight);
        return flags;
    }

    /// <summary>Postnatal: blood pressure as antenatal, and a temperature of 38 °C or above.</summary>
    public static List<string> PostnatalFlags(int? systolic, int? diastolic, decimal? temperatureC)
    {
        var flags = BpFlags(systolic, diastolic);
        if (temperatureC is >= 38m) flags.Add(Fever);
        return flags;
    }

    private static List<string> BpFlags(int? systolic, int? diastolic) =>
        systolic >= 160 || diastolic >= 110 ? [SevereBp]
        : systolic >= 140 || diastolic >= 90 ? [HighBp]
        : [];
}

/// <summary>
/// Wave 4, CareLink module 4c item 4: maternity. Pregnancies with the antenatal card (visits with gestation, fundal height, foetal heart rate,
/// blood pressure, weight, urinalysis and notes, with risk flags), the delivery record and postnatal checks. All of it is clinical: doctors,
/// nurses (midwives join as nurses) and the medical director, and every read or write opens the record through
/// <see cref="RecordGuard.OpenAsync(Guid, string, string?, CancellationToken)"/> (area maternity): a care relationship, or the emergency
/// reason header with the director's notice. A risk flag (high blood pressure, the foetal heart rate, a postnatal fever) tells the patient's
/// doctors in-app, with no value, as critical vitals do (the medical director when no doctor is caring for her). A doctor reviews each
/// antenatal visit before the patient's portal shows it, as results are. Free text through <see cref="ClinicalText"/>; not audited automatically.
/// </summary>
public sealed class MaternityService(
    IAppDbContext db, CareAccess access, RecordGuard guard, ClinicalText text, CareNotices notices, TimeProvider clock)
{
    public const string DoctorsReview = "Only doctors review antenatal visits.";
    public const int MaxNote = 4000;

    private DateOnly Today => CareCalendar.Today(clock.GetUtcNow());

    // ---------- Reads ----------

    /// <summary>The patient's pregnancies, newest first (a logged open).</summary>
    public async Task<IReadOnlyList<PregnancySummaryDto>> ListAsync(Guid patientId, string? reason, CancellationToken ct)
    {
        await guard.OpenAsync(patientId, RecordGuard.Areas.Maternity, reason, ct);
        var pregnancies = await db.Pregnancies.AsNoTracking().Where(p => p.PatientId == patientId).OrderByDescending(p => p.BookedAt).ToListAsync(ct);
        var ids = pregnancies.Select(p => p.Id).ToList();
        var visits = (await db.AntenatalVisits.AsNoTracking().Where(v => ids.Contains(v.PregnancyId)).Select(v => new { v.PregnancyId, v.Flags }).ToListAsync(ct))
            .ToLookup(v => v.PregnancyId);
        var checks = (await db.PostnatalChecks.AsNoTracking().Where(v => ids.Contains(v.PregnancyId)).Select(v => new { v.PregnancyId, v.Flags }).ToListAsync(ct))
            .ToLookup(v => v.PregnancyId);
        return pregnancies.Select(p => new PregnancySummaryDto(p.Id, p.PatientId, p.Lmp, p.Edd, p.Gravida, p.Parity, p.Status,
                p.Status == PregnancyStatus.Active ? MaternityRules.GestationDays(p.Edd, Today) : null, p.BookedAt, visits[p.Id].Count(),
                visits[p.Id].SelectMany(v => v.Flags).Concat(checks[p.Id].SelectMany(c => c.Flags)).Distinct().ToList()))
            .ToList();
    }

    /// <summary>The antenatal card (a logged open). 403 for non-clinical staff before the pregnancy is looked up; 404 for another clinic's.</summary>
    public async Task<AntenatalCardDto> CardAsync(Guid pregnancyId, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        return await ReadCardAsync(pregnancy.Id, ct);
    }

    // ---------- Writes ----------

    /// <summary>Books a pregnancy for a female patient with no active one (409 <c>not_female</c>, <c>pregnancy_active</c>).</summary>
    public async Task<AntenatalCardDto> CreateAsync(Guid patientId, SavePregnancyRequest r, string? reason, CancellationToken ct)
    {
        var caller = await guard.OpenAsync(patientId, RecordGuard.Areas.Maternity, reason, ct);
        var sex = await db.Patients.Where(p => p.Id == patientId).Select(p => p.Sex).FirstAsync(ct);
        if (sex != PatientSex.Female) throw new ConflictException("A pregnancy can only be recorded for a female patient.", "not_female");
        if (await db.Pregnancies.AnyAsync(p => p.PatientId == patientId && p.Status == PregnancyStatus.Active, ct))
            throw new ConflictException("This patient already has an active pregnancy. Record its delivery or end it first.", "pregnancy_active");
        var pregnancy = new Pregnancy { PatientId = patientId, BookedByUserId = caller.UserId, BookedAt = clock.GetUtcNow() };
        Apply(pregnancy, r);
        db.Pregnancies.Add(pregnancy);
        await db.SaveChangesAsync(ct);
        return await ReadCardAsync(pregnancy.Id, ct);
    }

    /// <summary>Corrects the dates, gravida, parity and booking notes of an active pregnancy (409 <c>pregnancy_closed</c> otherwise).</summary>
    public async Task<AntenatalCardDto> UpdateAsync(Guid pregnancyId, SavePregnancyRequest r, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        EnsureActive(pregnancy);
        Apply(pregnancy, r);
        await db.SaveChangesAsync(ct);
        return await ReadCardAsync(pregnancyId, ct);
    }

    /// <summary>Ends an active pregnancy without a delivery here (a miscarriage, a transfer), with a reason (ClinicalText).</summary>
    public async Task<AntenatalCardDto> EndAsync(Guid pregnancyId, EndPregnancyRequest r, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        EnsureActive(pregnancy);
        var why = Text(r.Reason, 1000, "reason", "The reason") ?? throw BadRequestException.Field("reason", "Say why the pregnancy ended.");
        pregnancy.Status = PregnancyStatus.Ended;
        pregnancy.EndReason = text.Protect(why);
        pregnancy.EndedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await ReadCardAsync(pregnancyId, ct);
    }

    /// <summary>
    /// Records an antenatal visit on an active pregnancy: gestation from the EDD at the visit date (0 to 45 weeks), the readings within
    /// plausible ranges, the flags computed; a risk flag tells the patient's doctors in-app (no value).
    /// </summary>
    public async Task<AntenatalCardDto> AddVisitAsync(Guid pregnancyId, AntenatalVisitRequest r, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        EnsureActive(pregnancy);
        var caller = await access.CallerAsync(ct);
        var date = r.VisitDate ?? Today;
        if (date > Today) throw BadRequestException.Field("visitDate", "The visit date can't be in the future.");
        var gestation = MaternityRules.GestationDays(pregnancy.Edd, date);
        if (gestation is < 0 or > 315) throw BadRequestException.Field("visitDate", "That date is outside this pregnancy (0 to 45 weeks).");
        Range(r.FundalHeightCm, 5, 50, "fundalHeightCm", "Fundal height is 5 to 50 cm.");
        Range(r.FoetalHeartRate, 50, 220, "foetalHeartRate", "The foetal heart rate is 50 to 220 a minute.");
        Range(r.Systolic, 50, 260, "systolic", "Systolic pressure is 50 to 260.");
        Range(r.Diastolic, 20, 180, "diastolic", "Diastolic pressure is 20 to 180.");
        Range(r.WeightKg, 25, 250, "weightKg", "Weight is 25 to 250 kg.");
        var flags = MaternityRules.AntenatalFlags(gestation, r.FundalHeightCm, r.FoetalHeartRate, r.Systolic, r.Diastolic);
        db.AntenatalVisits.Add(new AntenatalVisit
        {
            PregnancyId = pregnancyId, PatientId = pregnancy.PatientId, VisitDate = date, GestationDays = gestation, FundalHeightCm = r.FundalHeightCm,
            FoetalHeartRate = r.FoetalHeartRate, Systolic = r.Systolic, Diastolic = r.Diastolic, WeightKg = r.WeightKg,
            Urinalysis = Protected(r.Urinalysis, 200, "urinalysis", "The urinalysis"), Notes = Protected(r.Notes, MaxNote, "notes", "The notes"),
            Flags = flags, RecordedBy = caller.UserId, RecordedAt = clock.GetUtcNow(),
        });
        await NotifyRiskAsync(pregnancy, flags, caller, ct);
        await db.SaveChangesAsync(ct);
        return await ReadCardAsync(pregnancyId, ct);
    }

    /// <summary>A doctor (or the director) reviews an antenatal visit; the patient's portal shows it from then on. Reviewing again keeps the first.</summary>
    public async Task<AntenatalCardDto> ReviewAsync(Guid visitId, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        CareOrders.EnsureDoctor(access, caller, DoctorsReview);
        var visit = await db.AntenatalVisits.FirstOrDefaultAsync(v => v.Id == visitId, ct) ?? throw new NotFoundException("Antenatal visit");
        await guard.OpenAsync(visit.PatientId, RecordGuard.Areas.Maternity, reason, ct);
        if (visit.ReviewedAt is null)
        {
            visit.ReviewedAt = clock.GetUtcNow();
            visit.ReviewedBy = caller.UserId;
            await db.SaveChangesAsync(ct);
        }
        return await ReadCardAsync(visit.PregnancyId, ct);
    }

    /// <summary>Records the delivery of an active pregnancy (one per pregnancy; 409 <c>pregnancy_closed</c>), which marks it Delivered.</summary>
    public async Task<AntenatalCardDto> DeliverAsync(Guid pregnancyId, DeliveryRequest r, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        EnsureActive(pregnancy);
        var caller = await access.CallerAsync(ct);
        var now = clock.GetUtcNow();
        if (r.DeliveredAt is not { } at) throw BadRequestException.Field("deliveredAt", "Enter the date and time of the delivery.");
        if (at > now.AddMinutes(5)) throw BadRequestException.Field("deliveredAt", "The delivery can't be in the future.");
        if (MaternityRules.GestationDays(pregnancy.Edd, CareCalendar.Today(at)) is < 0 or > 315)
            throw BadRequestException.Field("deliveredAt", "That date is outside this pregnancy.");
        if (r.Mode is not { } mode || !Enum.IsDefined(mode)) throw BadRequestException.Field("mode", "Choose how the baby was delivered.");
        var babies = r.Babies ?? [];
        if (babies.Count is < 1 or > 6) throw BadRequestException.Field("babies", "Record each baby (1 to 6).");
        foreach (var b in babies)
        {
            if (b.Sex is not { } sex || !Enum.IsDefined(sex)) throw BadRequestException.Field("babies", "Give each baby's sex.");
            if (b.Outcome is not { } outcome || !Enum.IsDefined(outcome)) throw BadRequestException.Field("babies", "Give each baby's outcome.");
            Range(b.WeightGrams, 300, 7000, "babies", "Birth weight is 300 to 7,000 g.");
            Range(b.Apgar1, 0, 10, "babies", "Apgar scores are 0 to 10.");
            Range(b.Apgar5, 0, 10, "babies", "Apgar scores are 0 to 10.");
        }
        db.DeliveryRecords.Add(new DeliveryRecord
        {
            PregnancyId = pregnancyId, PatientId = pregnancy.PatientId, DeliveredAt = at, Mode = mode,
            Babies = babies.Select(b => new DeliveryBaby { Sex = b.Sex!.Value, WeightGrams = b.WeightGrams, Apgar1 = b.Apgar1, Apgar5 = b.Apgar5, Outcome = b.Outcome!.Value }).ToList(),
            MotherCondition = Protected(r.MotherCondition, MaxNote, "motherCondition", "The mother's condition"), Notes = Protected(r.Notes, MaxNote, "notes", "The notes"),
            RecordedBy = caller.UserId, RecordedAt = now,
        });
        pregnancy.Status = PregnancyStatus.Delivered;
        await db.SaveChangesAsync(ct); // the unique pregnancy index is the backstop against a second delivery
        return await ReadCardAsync(pregnancyId, ct);
    }

    /// <summary>A postnatal check after the delivery (409 <c>not_delivered</c> before it), on or after the delivery date, with flags.</summary>
    public async Task<AntenatalCardDto> AddPostnatalAsync(Guid pregnancyId, PostnatalCheckRequest r, string? reason, CancellationToken ct)
    {
        var pregnancy = await OpenAsync(pregnancyId, reason, ct);
        var delivery = await db.DeliveryRecords.AsNoTracking().FirstOrDefaultAsync(d => d.PregnancyId == pregnancyId, ct);
        if (delivery is null) throw new ConflictException("Record the delivery before a postnatal check.", "not_delivered");
        var caller = await access.CallerAsync(ct);
        var date = r.CheckDate ?? Today;
        if (date > Today) throw BadRequestException.Field("checkDate", "The check date can't be in the future.");
        if (date < CareCalendar.Today(delivery.DeliveredAt)) throw BadRequestException.Field("checkDate", "The check is on or after the delivery.");
        Range(r.Systolic, 50, 260, "systolic", "Systolic pressure is 50 to 260.");
        Range(r.Diastolic, 20, 180, "diastolic", "Diastolic pressure is 20 to 180.");
        Range(r.TemperatureC, 30, 45, "temperatureC", "Temperature is 30 to 45 °C.");
        var flags = MaternityRules.PostnatalFlags(r.Systolic, r.Diastolic, r.TemperatureC);
        db.PostnatalChecks.Add(new PostnatalCheck
        {
            PregnancyId = pregnancyId, PatientId = pregnancy.PatientId, CheckDate = date, Systolic = r.Systolic, Diastolic = r.Diastolic,
            TemperatureC = r.TemperatureC, MotherNotes = Protected(r.MotherNotes, MaxNote, "motherNotes", "The notes on the mother"),
            BabyNotes = Protected(r.BabyNotes, MaxNote, "babyNotes", "The notes on the baby"), Flags = flags, RecordedBy = caller.UserId, RecordedAt = clock.GetUtcNow(),
        });
        await NotifyRiskAsync(pregnancy, flags, caller, ct);
        await db.SaveChangesAsync(ct);
        return await ReadCardAsync(pregnancyId, ct);
    }

    // ---------- Portal ----------

    /// <summary>The patient's antenatal cards for the portal: reviewed visits only. The caller has passed the portal check and logged the read.</summary>
    /// <summary>
    /// The portal's antenatal cards: dates, measurements and risk flags of the reviewed visits only. The clinicians' free-text visit notes
    /// and the urinalysis are never read here (they stay in the clinic, as the booking notes do), so any linked portal account sees no
    /// free text.
    /// </summary>
    public static async Task<IReadOnlyList<PortalAntenatalCardDto>> PortalCardsAsync(IAppDbContext db, Guid patientId, CancellationToken ct)
    {
        var pregnancies = await db.Pregnancies.AsNoTracking().Where(p => p.PatientId == patientId).OrderByDescending(p => p.BookedAt).ToListAsync(ct);
        var ids = pregnancies.Select(p => p.Id).ToList();
        var visits = (await db.AntenatalVisits.AsNoTracking().Where(v => ids.Contains(v.PregnancyId) && v.ReviewedAt != null)
            .OrderBy(v => v.VisitDate).ThenBy(v => v.RecordedAt)
            .Select(v => new { v.PregnancyId, v.VisitDate, v.GestationDays, v.FundalHeightCm, v.FoetalHeartRate, v.Systolic, v.Diastolic, v.WeightKg, v.Flags })
            .ToListAsync(ct)).ToLookup(v => v.PregnancyId);
        return pregnancies.Where(p => visits[p.Id].Any())
            .Select(p => new PortalAntenatalCardDto(p.Id, p.Lmp, p.Edd, p.Status, visits[p.Id].Select(v => new PortalAntenatalVisitDto(v.VisitDate,
                MaternityRules.Label(v.GestationDays), v.FundalHeightCm, v.FoetalHeartRate, v.Systolic, v.Diastolic, v.WeightKg, v.Flags)).ToList()))
            .ToList();
    }

    // ---------- Internals ----------

    /// <summary>Clinical first (403 before any lookup), then the pregnancy (404), then the logged open of its patient. Returns it tracked.</summary>
    private async Task<Pregnancy> OpenAsync(Guid pregnancyId, string? reason, CancellationToken ct)
    {
        access.EnsureClinical(await access.CallerAsync(ct));
        var pregnancy = await db.Pregnancies.FirstOrDefaultAsync(p => p.Id == pregnancyId, ct) ?? throw new NotFoundException("Pregnancy");
        await guard.OpenAsync(pregnancy.PatientId, RecordGuard.Areas.Maternity, reason, ct);
        return pregnancy;
    }

    private static void EnsureActive(Pregnancy p)
    {
        if (p.Status != PregnancyStatus.Active) throw new ConflictException("This pregnancy is closed: it was delivered or ended.", "pregnancy_closed");
    }

    private void Apply(Pregnancy p, SavePregnancyRequest r)
    {
        if (r.Lmp is null && r.Edd is null) throw BadRequestException.Field("edd", "Enter the last menstrual period or the expected delivery date.");
        if (r.Lmp is { } lmp && lmp > Today) throw BadRequestException.Field("lmp", "The last menstrual period can't be in the future.");
        var edd = r.Edd ?? r.Lmp!.Value.AddDays(280);
        if (edd < Today.AddDays(-90) || edd > Today.AddDays(300)) throw BadRequestException.Field("edd", "The expected delivery date must be within the next 43 weeks.");
        Range(r.Gravida, 1, 30, "gravida", "Gravida is 1 to 30.");
        Range(r.Parity, 0, 30, "parity", "Parity is 0 to 30.");
        p.Lmp = r.Lmp;
        p.Edd = edd;
        p.Gravida = r.Gravida;
        p.Parity = r.Parity;
        p.Notes = Protected(r.Notes, MaxNote, "notes", "The notes");
    }

    /// <summary>
    /// A risk flag tells the doctors caring for the patient (a live visit, admitting or covering doctor assignment), never the one who took
    /// the reading; with none, the medical director. In-app, the fixed sentence with no value.
    /// </summary>
    private async Task NotifyRiskAsync(Pregnancy pregnancy, IReadOnlyList<string> flags, CareCaller caller, CancellationToken ct)
    {
        if (!flags.Any(MaternityRules.Risks.Contains)) return;
        var now = clock.GetUtcNow();
        var doctors = await db.CareAssignments.AsNoTracking()
            .Where(a => a.PatientId == pregnancy.PatientId && (a.EndedAt == null || a.EndedAt > now)
                        && (a.Kind == CareAssignmentKind.VisitDoctor || a.Kind == CareAssignmentKind.AdmittingDoctor || a.Kind == CareAssignmentKind.CoveringDoctor))
            .Select(a => a.StaffUserId).Distinct().ToListAsync(ct);
        if (doctors.Count == 0)
            doctors = await db.Memberships.AsNoTracking().Where(m => m.Role == MemberRole.Owner && m.Status == MembershipStatus.Active).Select(m => m.UserId).ToListAsync(ct);
        foreach (var userId in doctors.Where(d => d != caller.UserId)) notices.MaternityRiskFor(userId, pregnancy.Id);
    }

    private async Task<AntenatalCardDto> ReadCardAsync(Guid pregnancyId, CancellationToken ct)
    {
        var p = await db.Pregnancies.AsNoTracking().FirstAsync(x => x.Id == pregnancyId, ct);
        var patient = await db.Patients.AsNoTracking().Where(x => x.Id == p.PatientId)
            .Select(x => new { x.Number, x.FirstName, x.LastName, x.DateOfBirth }).FirstAsync(ct);
        var visits = await db.AntenatalVisits.AsNoTracking().Where(v => v.PregnancyId == pregnancyId).OrderBy(v => v.VisitDate).ThenBy(v => v.RecordedAt).ToListAsync(ct);
        var delivery = await db.DeliveryRecords.AsNoTracking().FirstOrDefaultAsync(d => d.PregnancyId == pregnancyId, ct);
        var checks = await db.PostnatalChecks.AsNoTracking().Where(c => c.PregnancyId == pregnancyId).OrderBy(c => c.CheckDate).ThenBy(c => c.RecordedAt).ToListAsync(ct);
        var userIds = visits.Select(v => v.RecordedBy).Concat(visits.Where(v => v.ReviewedBy != null).Select(v => v.ReviewedBy!.Value))
            .Concat(checks.Select(c => c.RecordedBy)).Append(p.BookedByUserId).Concat(delivery is null ? [] : [delivery.RecordedBy]).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string Name(Guid id) => names.GetValueOrDefault(id, "");
        var today = Today;
        var age = today.Year - patient.DateOfBirth.Year - (today < patient.DateOfBirth.AddYears(today.Year - patient.DateOfBirth.Year) ? 1 : 0);
        int? gestation = p.Status == PregnancyStatus.Active ? MaternityRules.GestationDays(p.Edd, today) : null;
        DeliveryDto? deliveryDto = null;
        if (delivery is not null)
        {
            var days = MaternityRules.GestationDays(p.Edd, CareCalendar.Today(delivery.DeliveredAt));
            deliveryDto = new DeliveryDto(delivery.DeliveredAt, days, MaternityRules.Label(days), delivery.Mode,
                delivery.Babies.Select(b => new DeliveryBabyDto(b.Sex, b.WeightGrams, b.Apgar1, b.Apgar5, b.Outcome)).ToList(),
                text.Read(delivery.MotherCondition), text.Read(delivery.Notes), Name(delivery.RecordedBy), delivery.RecordedAt);
        }
        var deliveredOn = delivery is null ? (DateOnly?)null : CareCalendar.Today(delivery.DeliveredAt);
        return new AntenatalCardDto(p.Id, p.PatientId, patient.Number, $"{patient.FirstName} {patient.LastName}", age, p.Lmp, p.Edd, p.Gravida, p.Parity,
            p.Status, gestation, gestation is { } g ? MaternityRules.Label(g) : null, text.Read(p.Notes), text.Read(p.EndReason), p.BookedAt, Name(p.BookedByUserId),
            visits.Select(v => new AntenatalVisitDto(v.Id, v.VisitDate, v.GestationDays, MaternityRules.Label(v.GestationDays), v.FundalHeightCm, v.FoetalHeartRate,
                v.Systolic, v.Diastolic, v.WeightKg, text.Read(v.Urinalysis), text.Read(v.Notes), v.Flags, Name(v.RecordedBy), v.RecordedAt,
                v.ReviewedBy is { } by ? Name(by) : null, v.ReviewedAt)).ToList(),
            deliveryDto,
            checks.Select(c => new PostnatalCheckDto(c.Id, c.CheckDate, c.CheckDate.DayNumber - deliveredOn!.Value.DayNumber, c.Systolic, c.Diastolic, c.TemperatureC,
                text.Read(c.MotherNotes), text.Read(c.BabyNotes), c.Flags, Name(c.RecordedBy), c.RecordedAt)).ToList(),
            visits.SelectMany(v => v.Flags).Concat(checks.SelectMany(c => c.Flags)).Distinct().ToList());
    }

    private static void Range(decimal? value, decimal min, decimal max, string field, string message)
    {
        if (value is { } v && (v < min || v > max)) throw BadRequestException.Field(field, message);
    }

    private static void Range(int? value, int min, int max, string field, string message)
    {
        if (value is { } v && (v < min || v > max)) throw BadRequestException.Field(field, message);
    }

    private static string? Text(string? raw, int max, string field, string what)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        if (value is { Length: var n } && n > max) throw BadRequestException.Field(field, $"{what} can have at most {max.ToString("N0", CultureInfo.InvariantCulture)} characters.");
        return value;
    }

    private string? Protected(string? raw, int max, string field, string what) => Text(raw, max, field, what) is { } v ? text.Protect(v) : null;
}
