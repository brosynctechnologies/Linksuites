using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Application.School;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.Application.Care;

/// <summary>
/// A patient as staff see them. Demographics go to every staff member; <see cref="BloodGroup"/>, <see cref="Genotype"/>,
/// <see cref="Allergies"/> and <see cref="Conditions"/> are filled only for clinical callers and left out of the JSON otherwise.
/// </summary>
public sealed record PatientDto(
    Guid Id, string Number, string FirstName, string? MiddleName, string LastName, string FullName, PatientSex Sex, DateOnly DateOfBirth,
    string? Phone, string? Email, string? Address, string? NextOfKinName, string? NextOfKinPhone, string? NextOfKinRelationship,
    PatientStatus Status, DateTimeOffset CreatedAt, string? Nin, string? NhiaNumber,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BloodGroup = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Genotype = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Allergies = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Conditions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FactsVersion = null);

public sealed record PatientSummaryDto(
    Guid Id, string Number, string FullName, PatientSex Sex, DateOnly DateOfBirth, string? Phone, PatientStatus Status);

public sealed record RegisterPatientResult(PatientDto Patient, IReadOnlyList<PatientSummaryDto> PossibleDuplicates);

/// <summary>Wave 1: what the registration form has so far, to check for the same person before saving.</summary>
public sealed record DuplicateCheckRequest(string? FirstName, string? LastName, DateOnly? DateOfBirth, string? Phone);

/// <summary>Wave 4: <c>Nin</c> and <c>NhiaNumber</c>, the national health ID, are optional; a full replace like the rest (blank clears).</summary>
public sealed record SavePatientRequest(
    string? FirstName, string? MiddleName, string? LastName, PatientSex? Sex, DateOnly? DateOfBirth, string? Phone, string? Email, string? Address,
    string? NextOfKinName, string? NextOfKinPhone, string? NextOfKinRelationship, string? Nin = null, string? NhiaNumber = null);

/// <summary>
/// A full replace of the clinical facts. <c>Version</c> is the <c>factsVersion</c> the client loaded (final review I1); left out it counts as
/// 0, a patient whose facts were never saved. A stale version gets 409 and nothing changes.
/// </summary>
public sealed record SaveClinicalFactsRequest(IReadOnlyList<string>? Allergies, IReadOnlyList<string>? Conditions, string? BloodGroup, string? Genotype, int? Version = null);

/// <summary>The unprotected clinical facts, for services that already checked clinical access (the allergy check in Task 7).</summary>
public sealed record PatientClinicalFacts(IReadOnlyList<string> Allergies, IReadOnlyList<string> Conditions, string? BloodGroup, string? Genotype);

/// <summary>
/// Patient registration, search and demographics (front desk and above; the cashier reads only), clinical facts (clinical staff only)
/// and going inactive. Patients are never deleted.
/// </summary>
public sealed class PatientService(
    IAppDbContext db, CareAccess access, RecordGuard guard, ClinicalText text, TimeProvider clock, ICurrentUser user, ITenantContext tenant, IDbErrors dbErrors)
{
    public static readonly string[] BloodGroups = ["A+", "A-", "B+", "B-", "AB+", "AB-", "O+", "O-"];
    public static readonly string[] Genotypes = ["AA", "AS", "AC", "SS", "SC", "CC"];
    private const int SearchLimit = 50;
    public const string StaleFacts = "These clinical details were changed by someone else. Reload and try again.";
    public const string NinTaken = "Another patient at this clinic has this NIN.";
    public const string NhiaTaken = "Another patient at this clinic has this NHIA number.";

    // ---------- Reads ----------

    /// <summary>
    /// Name, number or phone (contains), and Wave 4: the exact NIN or NHIA number. A search that found someone by their national health ID
    /// is written to the audit log (who searched and which patients matched, never the number).
    /// </summary>
    public async Task<IReadOnlyList<PatientSummaryDto>> SearchAsync(string? q, CancellationToken ct)
    {
        await access.CallerAsync(ct);
        var query = db.Patients.AsNoTracking();
        string? nin = null, nhia = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLower();
            var phone = StudentService.TryNormalisePhone(q, out var p) ? p : null;
            nin = NationalIds.TryNin(q, out var n) ? n : null;
            nhia = NationalIds.TryNhia(q, out var h) ? h : null;
            query = query.Where(x => x.Number.ToLower().Contains(term)
                || x.FirstName.ToLower().Contains(term) || x.LastName.ToLower().Contains(term)
                || (x.MiddleName != null && x.MiddleName.ToLower().Contains(term))
                || (x.FirstName + " " + x.LastName).ToLower().Contains(term)
                || (x.LastName + " " + x.FirstName).ToLower().Contains(term)
                || (phone != null && x.Phone == phone)
                || (x.Phone != null && x.Phone.Contains(term))
                || (nin != null && x.Nin == nin)
                || (nhia != null && x.NhiaNumber == nhia));
        }
        var found = await query.OrderBy(x => x.LastName).ThenBy(x => x.FirstName).ThenBy(x => x.Number).Take(SearchLimit)
            .Select(x => new { Summary = new PatientSummaryDto(x.Id, x.Number, x.FirstName + " " + x.LastName, x.Sex, x.DateOfBirth, x.Phone, x.Status),
                ById = (nin != null && x.Nin == nin) || (nhia != null && x.NhiaNumber == nhia) })
            .ToListAsync(ct);
        var byId = found.Where(f => f.ById).Select(f => f.Summary.Id).ToList();
        if (byId.Count > 0)
        {
            db.AuditLogs.Add(Audit("patient.searched_by_national_id", byId[0], new { patientIds = byId }));
            await db.SaveChangesAsync(ct);
        }
        return found.Select(f => f.Summary).ToList();
    }

    /// <summary>
    /// The patient. Non-clinical staff get demographics only and nothing is logged. A clinical caller opens the record through
    /// <see cref="RecordGuard"/> (area <c>record</c>): logged, and <paramref name="reason"/> is required without a care relationship.
    /// </summary>
    public async Task<PatientDto> GetAsync(Guid id, string? reason, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        if (caller.IsClinical) await guard.OpenAsync(id, RecordGuard.Areas.Record, reason, ct);
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Patient");
        return ToDto(patient, caller.IsClinical);
    }

    /// <summary>The patient's clinical facts, unprotected. No access check: the caller must already have checked clinical access.</summary>
    public async Task<PatientClinicalFacts> ClinicalFactsAsync(Guid patientId, CancellationToken ct)
    {
        var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId, ct) ?? throw new NotFoundException("Patient");
        return new PatientClinicalFacts(Read(patient.Allergies), Read(patient.Conditions), patient.BloodGroup, patient.Genotype);
    }

    /// <summary>
    /// Wave 1 (ledger gap): the registration form's duplicate check, before anything is saved. Front desk and above (the cashier gets 403).
    /// The same rule as <see cref="RegisterAsync"/>'s warning: the same first and last name (any case) and date of birth, or the same phone
    /// (normalised). Demographics only, at most 10. Sent in the body, so names never travel in an address.
    /// </summary>
    public async Task<IReadOnlyList<PatientSummaryDto>> DuplicatesAsync(DuplicateCheckRequest r, CancellationToken ct)
    {
        EnsureDesk(await access.CallerAsync(ct));
        var first = r.FirstName?.Trim().ToLower();
        var last = r.LastName?.Trim().ToLower();
        var byName = !string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(last) && r.DateOfBirth is not null;
        var phone = StudentService.TryNormalisePhone(r.Phone, out var p) ? p : null;
        if (!byName && phone is null) return [];
        var dob = r.DateOfBirth ?? default;
        return await db.Patients.AsNoTracking()
            .Where(x => (byName && x.FirstName.ToLower() == first && x.LastName.ToLower() == last && x.DateOfBirth == dob) || (phone != null && x.Phone == phone))
            .OrderBy(x => x.Number).Take(10)
            .Select(x => new PatientSummaryDto(x.Id, x.Number, x.FirstName + " " + x.LastName, x.Sex, x.DateOfBirth, x.Phone, x.Status))
            .ToListAsync(ct);
    }

    // ---------- Writes ----------

    public async Task<RegisterPatientResult> RegisterAsync(SavePatientRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        EnsureDesk(caller);
        var patient = new Patient { Number = "", FirstName = "", LastName = "" };
        Apply(patient, r);

        // Warn, don't block: the same name and date of birth, or the same phone, may be the same person registered twice.
        var first = patient.FirstName.ToLower();
        var last = patient.LastName.ToLower();
        var dob = patient.DateOfBirth;
        var phone = patient.Phone;
        var duplicates = await db.Patients.AsNoTracking()
            .Where(x => (x.FirstName.ToLower() == first && x.LastName.ToLower() == last && x.DateOfBirth == dob) || (phone != null && x.Phone == phone))
            .OrderBy(x => x.Number).Take(10)
            .Select(x => new PatientSummaryDto(x.Id, x.Number, x.FirstName + " " + x.LastName, x.Sex, x.DateOfBirth, x.Phone, x.Status))
            .ToListAsync(ct);

        await EnsureNationalIdsFreeAsync(patient, ct);
        var prefix = await db.ClinicProfiles.Select(c => c.PatientPrefix).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Clinic");
        var number = await db.NextDocumentNumberAsync(DocumentCounter.CarePatient, ct);
        patient.Number = $"{prefix}-{number.ToString("D6", CultureInfo.InvariantCulture)}";
        db.Patients.Add(patient);
        db.AuditLogs.Add(Audit("patient.registered", patient.Id, new { number = patient.Number, fields = Fields(patient) }));
        await SaveAsync(ct);
        return new RegisterPatientResult(ToDto(patient, clinical: false), duplicates);
    }

    public async Task<PatientDto> UpdateAsync(Guid id, SavePatientRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        EnsureDesk(caller);
        var patient = await db.Patients.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Patient");
        var before = Fields(patient, values: true);
        Apply(patient, r);
        await EnsureNationalIdsFreeAsync(patient, ct);
        var after = Fields(patient, values: true);
        var changed = after.Where((v, i) => v != before[i]).Select(v => v.Split('=', 2)[0]).ToList();
        if (changed.Count > 0) db.AuditLogs.Add(Audit("patient.updated", patient.Id, new { changed }));
        await SaveAsync(ct);
        // Demographic writes answer with demographics only: clinical facts are read through GET, which goes through RecordGuard.
        return ToDto(patient, clinical: false);
    }

    /// <summary>Wave 4: 400 on the field when another patient of the clinic already has this NIN or NHIA number.</summary>
    private async Task EnsureNationalIdsFreeAsync(Patient p, CancellationToken ct)
    {
        if (p.Nin is { } nin && await db.Patients.AnyAsync(x => x.Id != p.Id && x.Nin == nin, ct)) throw BadRequestException.Field("nin", NinTaken);
        if (p.NhiaNumber is { } nhia && await db.Patients.AnyAsync(x => x.Id != p.Id && x.NhiaNumber == nhia, ct))
            throw BadRequestException.Field("nhiaNumber", NhiaTaken);
    }

    /// <summary>Saves a registration or demographics change; two desks saving the same national health ID at once get 409 for the second.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // Only the national ID indexes; any other unique index (the patient number, ...) keeps its own handling.
        catch (Exception ex) when (dbErrors.IsUniqueViolationOf(ex, "ix_patients_tenant_id_nin", "ix_patients_tenant_id_nhia_number"))
        {
            throw new ConflictException("Another patient at this clinic has this NIN or NHIA number.", "national_id_taken");
        }
    }

    public async Task<PatientDto> SaveClinicalFactsAsync(Guid id, SaveClinicalFactsRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureClinical(caller);
        var patient = await db.Patients.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Patient");

        var allergies = CleanList(r.Allergies, "allergies", "allergy");
        var conditions = CleanList(r.Conditions, "conditions", "condition");
        var bloodGroup = Clean(r.BloodGroup)?.ToUpperInvariant();
        if (bloodGroup is not null && !BloodGroups.Contains(bloodGroup))
            throw BadRequestException.Field("bloodGroup", "Choose a blood group such as O+ or AB-.");
        var genotype = Clean(r.Genotype)?.ToUpperInvariant();
        if (genotype is not null && !Genotypes.Contains(genotype))
            throw BadRequestException.Field("genotype", "Choose a genotype: AA, AS, AC, SS, SC or CC.");

        // Final review I1 (ruling): never a blind replace. Under the patient's lock, the stored version must be the one the client loaded;
        // otherwise someone saved in between (an allergy the client never saw would be dropped, and the allergy check would then miss it).
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(AdmissionService.PatientLockKey(tenant.TenantId ?? throw new ForbiddenException(), id), ct);
        await db.Entry(patient).ReloadAsync(ct);
        if (patient.FactsVersion != (r.Version ?? 0)) throw new ConflictException(StaleFacts, "clinical_facts_stale");

        // Clinical free text is stored protected through ClinicalText; each entry on its own so the list reads back.
        // A full replace: the response echoes only what this caller just wrote, so the write isn't a record open (no RecordGuard).
        patient.Allergies = text.ProtectAll(allergies);
        patient.Conditions = text.ProtectAll(conditions);
        patient.BloodGroup = bloodGroup;
        patient.Genotype = genotype;
        patient.FactsVersion++;
        db.AuditLogs.Add(Audit("patient.clinical_facts", patient.Id, new { change = "clinical facts updated" }));
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return ToDto(patient, true);
    }

    public async Task<PatientDto> SetInactiveAsync(Guid id, bool inactive, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        EnsureDesk(caller);
        if (!await db.Patients.AnyAsync(p => p.Id == id, ct)) throw new NotFoundException("Patient");
        // Task 16 fix round 1 (M8): under the patient's admission lock (the lock a Died discharge holds while it records the death), so the
        // status is re-read after any death commits and a Deceased patient is never overwritten.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(AdmissionService.PatientLockKey(tenant.TenantId ?? throw new ForbiddenException(), id), ct);
        var patient = await db.Patients.FirstAsync(p => p.Id == id, ct);
        if (patient.Status == PatientStatus.Deceased) throw new ConflictException(AppointmentService.PatientDeceased, "patient_deceased");
        var was = patient.Status;
        patient.Status = inactive ? PatientStatus.Inactive : PatientStatus.Active;
        if (was != patient.Status)
            db.AuditLogs.Add(Audit(inactive ? "patient.inactive" : "patient.active", patient.Id, new { status = patient.Status.ToString() }, new { status = was.ToString() }));
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return ToDto(patient, clinical: false);
    }

    // ---------- Helpers ----------

    /// <summary>Registration and demographics: everyone but the cashier (front desk, clinical staff, leadership).</summary>
    public static void EnsureDesk(CareCaller c)
    {
        if (c.IsCashier) throw new ForbiddenException();
    }

    /// <summary>
    /// Validates a registration or demographics request and copies the cleaned values onto <paramref name="p"/>; 400 with the field's sentence
    /// otherwise. The patient import checks each row with this, on a scratch patient, so a file follows the screen's rules exactly.
    /// </summary>
    internal void Apply(Patient p, SavePatientRequest r)
    {
        var first = Name(r.FirstName, "firstName", "Enter the first name.", required: true)!;
        var middle = Name(r.MiddleName, "middleName", null, required: false);
        var last = Name(r.LastName, "lastName", "Enter the last name.", required: true)!;
        if (r.Sex is not { } sex || !Enum.IsDefined(sex)) throw BadRequestException.Field("sex", "Choose Female or Male.");
        if (r.DateOfBirth is not { } dob) throw BadRequestException.Field("dateOfBirth", "Enter the date of birth.");
        if (dob > CareCalendar.Today(clock.GetUtcNow())) throw BadRequestException.Field("dateOfBirth", "The date of birth can't be in the future.");
        if (dob.Year < 1900) throw BadRequestException.Field("dateOfBirth", "Check the date of birth.");
        if (!StudentService.TryNormalisePhone(r.Phone, out var phone)) throw BadRequestException.Field("phone", "Enter a valid phone number.");
        var email = StudentService.NormaliseEmail(r.Email);
        if (email is not null && (email.Length > 200 || !email.Contains('@'))) throw BadRequestException.Field("email", "Enter a valid email address.");
        var address = Clean(r.Address);
        if (address is { Length: > 300 }) throw BadRequestException.Field("address", "The address can have at most 300 characters.");
        var kinName = Clean(r.NextOfKinName);
        if (kinName is { Length: > 120 }) throw BadRequestException.Field("nextOfKinName", "The next of kin's name can have at most 120 characters.");
        if (!StudentService.TryNormalisePhone(r.NextOfKinPhone, out var kinPhone))
            throw BadRequestException.Field("nextOfKinPhone", "Enter a valid phone number.");
        var kinRelationship = Clean(r.NextOfKinRelationship);
        if (kinRelationship is { Length: > 40 }) throw BadRequestException.Field("nextOfKinRelationship", "The relationship can have at most 40 characters.");
        string? nin = null, nhia = null;
        if (Clean(r.Nin) is not null && !NationalIds.TryNin(r.Nin, out nin)) throw BadRequestException.Field("nin", NationalIds.BadNin);
        if (Clean(r.NhiaNumber) is not null && !NationalIds.TryNhia(r.NhiaNumber, out nhia)) throw BadRequestException.Field("nhiaNumber", NationalIds.BadNhia);

        p.Nin = nin;
        p.NhiaNumber = nhia;
        p.FirstName = first;
        p.MiddleName = middle;
        p.LastName = last;
        p.Sex = sex;
        p.DateOfBirth = dob;
        p.Phone = phone;
        p.Email = email;
        p.Address = address;
        p.NextOfKinName = kinName;
        p.NextOfKinPhone = kinPhone;
        p.NextOfKinRelationship = kinRelationship;
    }

    private static string? Name(string? raw, string field, string? missing, bool required)
    {
        var s = Clean(raw);
        if (s is null)
        {
            if (required) throw BadRequestException.Field(field, missing!);
            return null;
        }
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 60) throw BadRequestException.Field(field, "A name can have at most 60 characters.");
        return s;
    }

    private static List<string> CleanList(IReadOnlyList<string>? raw, string field, string what)
    {
        var list = new List<string>();
        foreach (var item in raw ?? [])
        {
            var s = Clean(item);
            if (s is null) continue;
            if (s.Length > 100) throw BadRequestException.Field(field, $"Each {what} can have at most 100 characters.");
            if (!list.Contains(s, StringComparer.OrdinalIgnoreCase)) list.Add(s);
        }
        if (list.Count > 30) throw BadRequestException.Field(field, $"Record at most 30 entries.");
        return list;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// Demographic field names that hold a value (or "name=value" pairs when <paramref name="values"/>, for change detection only).
    /// Never includes clinical facts; values never leave this class.
    /// </summary>
    private static List<string> Fields(Patient p, bool values = false)
    {
        (string Name, string? Value)[] all =
        [
            ("firstName", p.FirstName), ("middleName", p.MiddleName), ("lastName", p.LastName), ("sex", p.Sex.ToString()),
            ("dateOfBirth", p.DateOfBirth.ToString("O", CultureInfo.InvariantCulture)), ("phone", p.Phone), ("email", p.Email), ("address", p.Address),
            ("nextOfKinName", p.NextOfKinName), ("nextOfKinPhone", p.NextOfKinPhone), ("nextOfKinRelationship", p.NextOfKinRelationship),
            ("nin", p.Nin), ("nhiaNumber", p.NhiaNumber),
        ];
        return values ? all.Select(f => $"{f.Name}={f.Value}").ToList() : all.Where(f => f.Value is not null).Select(f => f.Name).ToList();
    }

    /// <summary>An explicit audit row for a patient (Patient isn't [Audited]): the action and field names, never clinical values.</summary>
    private AuditLog Audit(string action, Guid patientId, object after, object? before = null) => new()
    {
        TenantId = tenant.TenantId, ActorId = user.UserId, Action = action, EntityType = nameof(Patient), EntityId = patientId.ToString(),
        BeforeJson = before is null ? null : JsonSerializer.Serialize(before), AfterJson = JsonSerializer.Serialize(after),
        Ip = user.IpAddress, CreatedAt = clock.GetUtcNow(),
    };

    private List<string> Read(List<string> stored) => text.ReadAll(stored);

    internal PatientDto ToDto(Patient p, bool clinical) => new(
        p.Id, p.Number, p.FirstName, p.MiddleName, p.LastName, $"{p.FirstName} {p.LastName}", p.Sex, p.DateOfBirth, p.Phone, p.Email, p.Address,
        p.NextOfKinName, p.NextOfKinPhone, p.NextOfKinRelationship, p.Status, p.CreatedAt, p.Nin, p.NhiaNumber,
        clinical ? p.BloodGroup : null, clinical ? p.Genotype : null,
        clinical ? Read(p.Allergies) : null, clinical ? Read(p.Conditions) : null, clinical ? p.FactsVersion : null);
}

/// <summary>
/// Wave 4: the national health ID formats. Checked for shape only: there is no licensed lookup to confirm a number belongs to the person.
/// </summary>
public static class NationalIds
{
    public const string BadNin = "Enter the NIN as its 11 digits.";
    public const string BadNhia = "Enter the NHIA number as printed: 6 to 20 letters, digits, / or -, with at least 4 digits.";

    /// <summary>A NIN is exactly 11 digits; spaces and hyphens typed between them are dropped.</summary>
    public static bool TryNin(string? raw, out string? nin)
    {
        nin = null;
        var s = string.Concat((raw ?? "").Where(c => c is not (' ' or '-')));
        if (s.Length != 11 || !s.All(char.IsAsciiDigit)) return false;
        nin = s;
        return true;
    }

    /// <summary>
    /// An NHIA (formerly NHIS) number varies by scheme and HMO, so the rule is its printed shape: upper-cased, spaces dropped, 6 to 20
    /// characters of A-Z, 0-9, '/' and '-', starting and ending with a letter or digit, and at least 4 digits.
    /// </summary>
    public static bool TryNhia(string? raw, out string? nhia)
    {
        nhia = null;
        var s = string.Concat((raw ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (s.Length is < 6 or > 20) return false;
        if (!s.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '/' or '-')) return false;
        if (!char.IsAsciiLetterOrDigit(s[0]) || !char.IsAsciiLetterOrDigit(s[^1]) || s.Count(char.IsAsciiDigit) < 4) return false;
        nhia = s;
        return true;
    }
}
