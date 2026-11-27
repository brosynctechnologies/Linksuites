using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.Application.Care;

/// <summary>An HMO as the clinic keeps it. <c>Tariff</c> is the clinic's own notes on what the HMO pays.</summary>
public sealed record HmoProviderDto(Guid Id, string Name, string? ContactName, string? Phone, string? ClaimEmail, string? Tariff, bool Active);
public sealed record SaveHmoProviderRequest(string? Name, string? ContactName, string? Phone, string? ClaimEmail, string? Tariff, bool? Active);

/// <summary>A patient's HMO cover. <c>Expired</c>: the expiry date is before today (Lagos).</summary>
public sealed record HmoCoverDto(
    Guid PatientId, Guid ProviderId, string ProviderName, string Scheme, string MemberNumber, DateOnly? ExpiresOn, bool Principal, string? PrincipalName,
    bool Expired);
public sealed record SaveHmoCoverRequest(Guid? ProviderId, string? Scheme, string? MemberNumber, DateOnly? ExpiresOn, bool? Principal, string? PrincipalName);

/// <summary>
/// The cashier's split of a bill: the HMO, and for each covered line either the HMO's amount (<c>HmoMinor</c>) or its share in percent
/// (<c>SharePercent</c>, rounded to the kobo). Lines left out are the patient's. No HMO (null) puts the whole bill back on the patient.
/// </summary>
public sealed record HmoSplitRequest(Guid? HmoProviderId, IReadOnlyList<HmoSplitLine>? Lines);
public sealed record HmoSplitLine(Guid? LineId, long? HmoMinor, decimal? SharePercent);

/// <summary>A monthly claim to one HMO: <c>Month</c> is "yyyy-MM" (a Lagos month, not in the future).</summary>
public sealed record CreateHmoClaimRequest(Guid? HmoProviderId, string? Month);
public sealed record HmoClaimStatusRequest(HmoClaimStatus? Status, string? Comment);
public sealed record HmoPaymentRequest(long? AmountMinor, DateOnly? ReceivedOn, PayMethod? Method, string? Reference);

/// <summary>A claim in the list. Outstanding = total − paid − written off.</summary>
public sealed record HmoClaimSummaryDto(
    Guid Id, Guid ProviderId, string ProviderName, DateOnly Month, HmoClaimStatus Status, int Encounters, long TotalMinor, long PaidMinor,
    long WrittenOffMinor, long OutstandingMinor, DateTimeOffset CreatedAt, DateTimeOffset? SubmittedAt, DateTimeOffset? ClosedAt, string? Comment);

public sealed record HmoClaimServiceDto(string Description, int Quantity, long AmountMinor, long HmoMinor);

/// <summary>One encounter on a claim: the patient, member number, date, the bill, diagnosis codes (codes only) and the covered services.</summary>
public sealed record HmoClaimLineDto(
    Guid Id, Guid BillId, Guid PatientId, string PatientName, string PatientNumber, string MemberNumber, string? Scheme, string BillNumber,
    DateOnly ServiceDate, IReadOnlyList<string> DiagnosisCodes, IReadOnlyList<HmoClaimServiceDto> Services, long AmountMinor);

public sealed record HmoClaimEventDto(HmoClaimStatus From, HmoClaimStatus To, string? Comment, string ByName, DateTimeOffset At);
public sealed record HmoPaymentDto(Guid Id, long AmountMinor, DateOnly ReceivedOn, PayMethod Method, string? Reference, string RecordedByName, DateTimeOffset At);

/// <param name="BillsToMoveToPatient">
/// A rejected claim with no payments: how many of its bills still carry an HMO portion (and are on no other claim). Above 0, the app prompts
/// the cashier to move those portions to the patient (<c>POST …/move-to-patient</c>). Always 0 for any other claim.
/// </param>
public sealed record HmoClaimDto(
    HmoClaimSummaryDto Claim, string? ClaimEmail, IReadOnlyList<HmoClaimLineDto> Lines, IReadOnlyList<HmoClaimEventDto> Events,
    IReadOnlyList<HmoPaymentDto> Payments, int BillsToMoveToPatient);

/// <summary>
/// One HMO on the debtors report: open claims (Submitted or PartPaid) with what was claimed, paid and is still owed; drafts not yet sent;
/// and the HMO portion of bills not yet on any claim. Money only, no patient.
/// </summary>
public sealed record HmoDebtorDto(
    Guid ProviderId, string ProviderName, int OpenClaims, long ClaimedMinor, long PaidMinor, long OutstandingMinor, long DraftMinor, long UnclaimedMinor,
    DateTimeOffset? OldestSubmittedAt);
public sealed record HmoDebtorsReportDto(long OutstandingMinor, long DraftMinor, long UnclaimedMinor, IReadOnlyList<HmoDebtorDto> Providers);

/// <summary>What the claim PDF prints, already formatted (generic for every HMO, the owner's choice).</summary>
public sealed record HmoClaimPdfData(
    string ClinicName, string? Address, string? Phone, byte[]? Logo, string ProviderName, string Period, string Status, string PrintedOn,
    IReadOnlyList<HmoClaimPdfLine> Lines, string Total, int Encounters);
public sealed record HmoClaimPdfLine(
    string PatientName, string PatientNumber, string MemberNumber, string? Scheme, string ServiceDate, string BillNumber, string DiagnosisCodes,
    IReadOnlyList<(string Description, int Quantity, string Amount, string HmoAmount)> Services, string Total);

/// <summary>
/// Wave 4, CareLink module 4c item 3: HMO claims, one generic file for any HMO (the owner's choice).
/// <list type="bullet">
/// <item>HMO providers: every member reads the list (the desk picks one for a patient's cover); the cashier and the director edit it.</item>
/// <item>A patient's cover: the desk, the cashier and leadership read and record it; every read is written to the patient's access log
/// (area hmo-cover). Audited with ids only (never the member number).</item>
/// <item>The bill split: the cashier or the director marks lines covered with the HMO's amount or percentage, under the bill lock. The
/// patient's portion (total − HMO portion) is what discounts, payments, the balance and the patient debtors report use. A bill on an open
/// claim (not Rejected) can't be split again: discard the draft, or the HMO rejected it.</item>
/// <item>Claims: one per HMO and Lagos month, made from the bills with an HMO share opened that month and not already on an open claim, frozen
/// into lines (patient, member number, date, diagnosis codes, covered services). PDF and CSV. The status moves by hand: Draft → Submitted →
/// PartPaid → Paid, or Rejected while nothing is paid; closing (Paid or Rejected) writes off what wasn't paid. A rejected claim offers to
/// move its bills' HMO portions to the patients. A claim with payments keeps its bills claimed. Payments from the HMO are recorded against a
/// Submitted or PartPaid claim, up to what is outstanding. Every claim read logs each patient on it (area hmo-claim).</item>
/// <item>The HMO debtors report and its CSV: money per HMO, no patient.</item>
/// </list>
/// The cashier and the director only (the owner's role choice), never the support view, except the providers list and the debtors report.
/// </summary>
public sealed class HmoService(
    IAppDbContext db, ITenantContext tenant, CareAccess access, RecordGuard guard, BillingService billing, ICurrentUser user, TimeProvider clock,
    ICarePdf pdf, IFileStorage storage, IDbErrors dbErrors)
{
    public const string ProviderTaken = "There is already an HMO with that name.";
    public const string BillOnClaim = "This bill is on an HMO claim. Discard the draft claim first, or wait for the HMO's answer.";
    public const string NothingToClaim = "No bills with an HMO share are waiting to be claimed for that month.";
    public const string ClaimHasPayments =
        "The HMO has paid part of this claim, so it can't be rejected. Close it as paid instead: what the HMO didn't pay is written off, with your comment as the reason.";
    public const string WriteOffReason = "Say why the rest is written off, such as the HMO's reason for not paying it.";
    public const int MaxComment = 500;

    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    // ---------- Providers ----------

    /// <summary>Every member: the HMOs (active only with <paramref name="active"/>), by name. No patient data.</summary>
    public async Task<IReadOnlyList<HmoProviderDto>> ProvidersAsync(bool? active, CancellationToken ct)
    {
        await access.CallerAsync(ct);
        return await db.HmoProviders.AsNoTracking().Where(h => active == null || h.Active == active).OrderBy(h => h.Name)
            .Select(h => new HmoProviderDto(h.Id, h.Name, h.ContactName, h.Phone, h.ClaimEmail, h.TariffNotes, h.Active)).ToListAsync(ct);
    }

    public async Task<HmoProviderDto> CreateProviderAsync(SaveHmoProviderRequest r, CancellationToken ct)
    {
        access.EnsureHmo(await access.CallerAsync(ct));
        var provider = new HmoProvider { Name = "" };
        await ApplyAsync(provider, r, ct);
        db.HmoProviders.Add(provider);
        await SaveProviderAsync(ct);
        return ToDto(provider);
    }

    public async Task<HmoProviderDto> UpdateProviderAsync(Guid id, SaveHmoProviderRequest r, CancellationToken ct)
    {
        access.EnsureHmo(await access.CallerAsync(ct));
        var provider = await db.HmoProviders.FirstOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("HMO");
        await ApplyAsync(provider, r, ct);
        await SaveProviderAsync(ct);
        return ToDto(provider);
    }

    private async Task ApplyAsync(HmoProvider provider, SaveHmoProviderRequest r, CancellationToken ct)
    {
        var name = (r.Name ?? "").Trim();
        if (name.Length == 0) throw BadRequestException.Field("name", "Enter the HMO's name.");
        if (name.Length > 120) throw BadRequestException.Field("name", "The name can have at most 120 characters.");
        var lower = name.ToLower();
        if (await db.HmoProviders.AnyAsync(h => h.Id != provider.Id && h.Name.ToLower() == lower, ct)) throw new ConflictException(ProviderTaken, "hmo_exists");
        var email = Optional(r.ClaimEmail, 200, "claimEmail", "The claim email");
        if (email is not null && (!email.Contains('@') || email.Contains(' '))) throw BadRequestException.Field("claimEmail", "Enter a valid email address.");
        provider.Name = name;
        provider.ContactName = Optional(r.ContactName, 120, "contactName", "The contact's name");
        provider.Phone = Optional(r.Phone, 30, "phone", "The phone number");
        provider.ClaimEmail = email;
        provider.TariffNotes = Optional(r.Tariff, 2000, "tariff", "The tariff notes");
        provider.Active = r.Active ?? provider.Active;
    }

    private async Task SaveProviderAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException(ProviderTaken, "hmo_exists"); }
    }

    private static HmoProviderDto ToDto(HmoProvider h) => new(h.Id, h.Name, h.ContactName, h.Phone, h.ClaimEmail, h.TariffNotes, h.Active);

    // ---------- A patient's cover ----------

    /// <summary>The patient's cover, or null when they have none. A logged read (area hmo-cover). 404 for another clinic's patient.</summary>
    public async Task<HmoCoverDto?> CoverAsync(Guid patientId, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureCover(caller);
        if (!await db.Patients.AnyAsync(p => p.Id == patientId, ct)) throw new NotFoundException("Patient");
        await guard.LogReadAsync(caller, [patientId], RecordGuard.Areas.HmoCover, ct);
        return await ReadCoverAsync(patientId, ct);
    }

    /// <summary>Records or replaces the patient's cover. Audited with ids only. 400 for an unknown or inactive HMO and the fields.</summary>
    public async Task<HmoCoverDto> SaveCoverAsync(Guid patientId, SaveHmoCoverRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureCover(caller);
        if (!await db.Patients.AnyAsync(p => p.Id == patientId, ct)) throw new NotFoundException("Patient");
        if (r.ProviderId is not { } providerId || !await db.HmoProviders.AnyAsync(h => h.Id == providerId && h.Active, ct))
            throw BadRequestException.Field("providerId", "Choose an HMO from the list.");
        var scheme = (r.Scheme ?? "").Trim();
        if (scheme.Length == 0) throw BadRequestException.Field("scheme", "Enter the plan.");
        if (scheme.Length > 80) throw BadRequestException.Field("scheme", "The plan can have at most 80 characters.");
        var member = (r.MemberNumber ?? "").Trim();
        if (member.Length == 0) throw BadRequestException.Field("memberNumber", "Enter the member number.");
        if (member.Length > 60) throw BadRequestException.Field("memberNumber", "The member number can have at most 60 characters.");
        var principal = r.Principal ?? true;
        var principalName = principal ? null : Optional(r.PrincipalName, 120, "principalName", "The principal's name");

        var cover = await db.PatientHmoCovers.FirstOrDefaultAsync(c => c.PatientId == patientId, ct);
        var created = cover is null;
        cover ??= db.PatientHmoCovers.Add(new PatientHmoCover { PatientId = patientId, Scheme = scheme, MemberNumber = member }).Entity;
        cover.ProviderId = providerId;
        cover.Scheme = scheme;
        cover.MemberNumber = member;
        cover.ExpiresOn = r.ExpiresOn;
        cover.Principal = principal;
        cover.PrincipalName = principalName;
        Audit(caller, created ? "care.hmo_cover_added" : "care.hmo_cover_changed", nameof(Patient), patientId, new { patientId, providerId });
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException("The cover was changed at the same time. Try again.", "hmo_cover_conflict"); }
        return (await ReadCoverAsync(patientId, ct))!;
    }

    /// <summary>Removes the patient's cover (bills already split keep their split). Audited with ids only.</summary>
    public async Task RemoveCoverAsync(Guid patientId, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureCover(caller);
        if (!await db.Patients.AnyAsync(p => p.Id == patientId, ct)) throw new NotFoundException("Patient");
        var cover = await db.PatientHmoCovers.FirstOrDefaultAsync(c => c.PatientId == patientId, ct);
        if (cover is null) return;
        db.PatientHmoCovers.Remove(cover);
        Audit(caller, "care.hmo_cover_removed", nameof(Patient), patientId, new { patientId, providerId = cover.ProviderId });
        await db.SaveChangesAsync(ct);
    }

    private async Task<HmoCoverDto?> ReadCoverAsync(Guid patientId, CancellationToken ct)
    {
        var today = CareCalendar.Today(clock.GetUtcNow());
        var row = await (from c in db.PatientHmoCovers.AsNoTracking()
                         join h in db.HmoProviders.AsNoTracking() on c.ProviderId equals h.Id
                         where c.PatientId == patientId
                         select new { c, h.Name }).FirstOrDefaultAsync(ct);
        return row is null ? null
            : new HmoCoverDto(row.c.PatientId, row.c.ProviderId, row.Name, row.c.Scheme, row.c.MemberNumber, row.c.ExpiresOn, row.c.Principal,
                row.c.PrincipalName, row.c.ExpiresOn is { } e && e < today);
    }

    // ---------- The bill split ----------

    /// <summary>
    /// Splits a bill between an HMO and the patient (the cashier or the director), under the bill lock. Every line listed gets the HMO's
    /// share (an amount from 0 to the line's amount, or a percentage rounded to the kobo); lines left out are the patient's. The patient must
    /// have cover with that HMO that hadn't expired on the bill's date (409 <c>no_hmo_cover</c>, <c>hmo_cover_expired</c>). A bill on an
    /// open claim is 409 <c>bill_on_claim</c>. With no HMO the whole bill goes back to the patient. Audited with ids and amounts.
    /// </summary>
    public async Task<BillDto> SplitAsync(Guid billId, HmoSplitRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        var requested = r.Lines ?? [];
        if (r.HmoProviderId is null && requested.Any(l => (l.HmoMinor ?? 0) > 0 || (l.SharePercent ?? 0) > 0))
            throw BadRequestException.Field("hmoProviderId", "Choose the HMO that covers these lines.");
        if (requested.Count > 500) throw BadRequestException.Field("lines", "A bill can have at most 500 covered lines.");

        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var bill = await db.PatientBills.AsNoTracking().FirstOrDefaultAsync(b => b.Id == billId, ct) ?? throw new NotFoundException("Bill");
        if (await OpenClaimIdAsync(db, billId, ct) is not null) throw new ConflictException(BillOnClaim, "bill_on_claim");

        if (r.HmoProviderId is { } providerId)
        {
            if (!await db.HmoProviders.AnyAsync(h => h.Id == providerId && h.Active, ct)) throw BadRequestException.Field("hmoProviderId", "Choose an HMO from the list.");
            var cover = await db.PatientHmoCovers.AsNoTracking().FirstOrDefaultAsync(c => c.PatientId == bill.PatientId, ct);
            if (cover is null || cover.ProviderId != providerId)
                throw new ConflictException("This patient has no cover with that HMO. Record the cover on the patient first.", "no_hmo_cover");
            if (cover.ExpiresOn is { } expires && expires < CareCalendar.Today(bill.CreatedAt))
                throw new ConflictException($"This patient's cover expired on {expires.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}, before this bill.", "hmo_cover_expired");
        }

        var lines = await db.BillLines.Where(l => l.BillId == billId).ToListAsync(ct);
        var shares = new Dictionary<Guid, long>();
        foreach (var l in requested)
        {
            if (l.LineId is not { } lineId || lines.FirstOrDefault(x => x.Id == lineId) is not { } line)
                throw BadRequestException.Field("lines", "A covered line isn't on this bill.");
            if (line.RemovedAt is not null) throw BadRequestException.Field("lines", "A removed line can't be covered.");
            if (shares.ContainsKey(lineId)) throw BadRequestException.Field("lines", "Each line can be listed once.");
            if ((l.HmoMinor is null) == (l.SharePercent is null)) throw BadRequestException.Field("lines", "Give each covered line an amount or a percentage.");
            long share;
            if (l.SharePercent is { } percent)
            {
                if (percent is < 0 or > 100) throw BadRequestException.Field("lines", "A percentage is from 0 to 100.");
                share = (long)Math.Round(line.AmountMinor * percent / 100m, 0, MidpointRounding.AwayFromZero);
            }
            else share = l.HmoMinor!.Value;
            if (share < 0 || share > line.AmountMinor) throw BadRequestException.Field("lines", "The HMO's amount on a line is from 0 to the line's amount.");
            shares[lineId] = share;
        }

        foreach (var line in lines) line.HmoMinor = line.RemovedAt is null ? shares.GetValueOrDefault(line.Id) : 0;
        var hmoTotal = shares.Values.Sum();
        var tracked = await db.PatientBills.FirstAsync(b => b.Id == billId, ct);
        tracked.HmoProviderId = hmoTotal > 0 ? r.HmoProviderId : null; // nothing covered: the whole bill is the patient's
        Audit(caller, "care.bill_hmo_split", nameof(PatientBill), billId,
            new { billId, patientId = bill.PatientId, hmoProviderId = tracked.HmoProviderId, hmoMinor = hmoTotal, hmoBeforeMinor = bill.HmoMinor });
        await db.SaveChangesAsync(ct);
        await billing.RecalculateAsync(billId, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await billing.ReadAsync(billId, caller, ct);
    }

    /// <summary>
    /// The claim that holds the bill, or null: any claim but a rejected one, and a rejected one the HMO paid part of (only claims rejected
    /// before that was refused), so a bill the HMO put money towards is never claimed again in full or re-split.
    /// </summary>
    public static Task<Guid?> OpenClaimIdAsync(IAppDbContext db, Guid billId, CancellationToken ct) =>
        (from l in db.HmoClaimLines
         join c in db.HmoClaims on l.ClaimId equals c.Id
         where l.BillId == billId && (c.Status != HmoClaimStatus.Rejected || c.PaidMinor > 0)
         select (Guid?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>Bills on no claim that holds them (see <see cref="OpenClaimIdAsync"/>).</summary>
    private IQueryable<PatientBill> Unheld(IQueryable<PatientBill> bills) =>
        bills.Where(b => !db.HmoClaimLines.Any(l => l.BillId == b.Id
            && db.HmoClaims.Any(c => c.Id == l.ClaimId && (c.Status != HmoClaimStatus.Rejected || c.PaidMinor > 0))));

    // ---------- Claims ----------

    public async Task<IReadOnlyList<HmoClaimSummaryDto>> ClaimsAsync(Guid? providerId, HmoClaimStatus? status, CancellationToken ct)
    {
        access.EnsureHmo(await access.CallerAsync(ct));
        var claims = await db.HmoClaims.AsNoTracking().Where(c => (providerId == null || c.ProviderId == providerId) && (status == null || c.Status == status))
            .OrderByDescending(c => c.Month).ThenByDescending(c => c.CreatedAt).Take(500).ToListAsync(ct);
        return await SummariesAsync(claims, ct);
    }

    private async Task<List<HmoClaimSummaryDto>> SummariesAsync(IReadOnlyList<HmoClaim> claims, CancellationToken ct)
    {
        var ids = claims.Select(c => c.ProviderId).Distinct().ToList();
        var names = await db.HmoProviders.AsNoTracking().Where(h => ids.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        return claims.Select(c => new HmoClaimSummaryDto(c.Id, c.ProviderId, names.GetValueOrDefault(c.ProviderId, ""), c.Month, c.Status, c.Encounters,
            c.TotalMinor, c.PaidMinor, c.WrittenOffMinor, c.TotalMinor - c.PaidMinor - c.WrittenOffMinor, c.CreatedAt, c.SubmittedAt, c.ClosedAt, c.Note)).ToList();
    }

    /// <summary>
    /// Makes a Draft claim for one HMO and Lagos month from the bills split with that HMO, opened in that month, with an HMO share and not on
    /// an open claim, under the bill lock. 409 <c>nothing_to_claim</c> when there are none. Each patient on it is logged (area hmo-claim).
    /// </summary>
    public async Task<HmoClaimDto> CreateClaimAsync(CreateHmoClaimRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        if (r.HmoProviderId is not { } providerId || !await db.HmoProviders.AnyAsync(h => h.Id == providerId, ct))
            throw BadRequestException.Field("hmoProviderId", "Choose an HMO from the list.");
        if (string.IsNullOrWhiteSpace(r.Month)
            || !DateOnly.TryParseExact(r.Month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            throw BadRequestException.Field("month", "Choose the month, such as 2026-11.");
        var now = clock.GetUtcNow();
        if (month > CareCalendar.Today(now)) throw BadRequestException.Field("month", "A claim can't be for a future month.");
        var start = new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), CareCalendar.LagosOffset).ToUniversalTime();
        var end = new DateTimeOffset(month.AddMonths(1).ToDateTime(TimeOnly.MinValue), CareCalendar.LagosOffset).ToUniversalTime();

        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var bills = await (from b in Unheld(db.PatientBills.AsNoTracking())
                           join p in db.Patients.AsNoTracking() on b.PatientId equals p.Id
                           where b.HmoProviderId == providerId && b.HmoMinor > 0 && b.CreatedAt >= start && b.CreatedAt < end
                           orderby b.CreatedAt, b.Number
                           select new { Bill = b, p.FirstName, p.MiddleName, p.LastName, PatientNumber = p.Number }).ToListAsync(ct);
        if (bills.Count == 0) throw new ConflictException(NothingToClaim, "nothing_to_claim");

        var billIds = bills.Select(b => b.Bill.Id).ToList();
        var patientIds = bills.Select(b => b.Bill.PatientId).Distinct().ToList();
        var covered = (await db.BillLines.AsNoTracking().Where(l => billIds.Contains(l.BillId) && l.RemovedAt == null && l.HmoMinor > 0)
            .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct)).ToLookup(l => l.BillId);
        var covers = await db.PatientHmoCovers.AsNoTracking().Where(c => patientIds.Contains(c.PatientId)).ToDictionaryAsync(c => c.PatientId, ct);
        var codes = await DiagnosisCodesAsync(bills.Select(b => b.Bill).ToList(), ct);

        var claim = new HmoClaim { ProviderId = providerId, Month = month, CreatedByUserId = caller.UserId };
        db.HmoClaims.Add(claim);
        foreach (var row in bills)
        {
            var services = covered[row.Bill.Id].Select(l => new HmoClaimService
            {
                Description = l.Description, Quantity = l.Quantity, AmountMinor = l.AmountMinor, HmoMinor = l.HmoMinor,
            }).ToList();
            var cover = covers.GetValueOrDefault(row.Bill.PatientId);
            db.HmoClaimLines.Add(new HmoClaimLine
            {
                ClaimId = claim.Id, BillId = row.Bill.Id, PatientId = row.Bill.PatientId,
                PatientName = string.Join(' ', new[] { row.FirstName, row.MiddleName, row.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
                PatientNumber = row.PatientNumber, MemberNumber = cover?.ProviderId == providerId ? cover.MemberNumber : "",
                Scheme = cover?.ProviderId == providerId ? cover.Scheme : null, BillNumber = row.Bill.Number, ServiceDate = CareCalendar.Today(row.Bill.CreatedAt),
                DiagnosisCodes = codes.GetValueOrDefault(row.Bill.Id) ?? [], Services = services, AmountMinor = services.Sum(s => s.HmoMinor),
            });
            claim.TotalMinor += services.Sum(s => s.HmoMinor);
            claim.Encounters++;
        }
        Audit(caller, "care.hmo_claim_created", nameof(HmoClaim), claim.Id,
            new { claimId = claim.Id, providerId, month = month.ToString("yyyy-MM", CultureInfo.InvariantCulture), claim.Encounters, claim.TotalMinor });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await GetClaimAsync(claim.Id, ct); // logs each patient put on the claim
    }

    /// <summary>
    /// Each bill's diagnosis codes, codes only (never the text), the primary first: a visit bill's from its consultation, an admission
    /// bill's from the admission and the consultation it was admitted from.
    /// </summary>
    private async Task<Dictionary<Guid, List<string>>> DiagnosisCodesAsync(IReadOnlyList<PatientBill> bills, CancellationToken ct)
    {
        var visitIds = bills.Where(b => b.VisitId != null).Select(b => b.VisitId!.Value).ToList();
        var admissionIds = bills.Where(b => b.AdmissionId != null).Select(b => b.AdmissionId!.Value).ToList();
        var consultations = await db.Consultations.AsNoTracking().Where(c => visitIds.Contains(c.VisitId)).Select(c => new { c.Id, c.VisitId }).ToListAsync(ct);
        var admissions = await db.Admissions.AsNoTracking().Where(a => admissionIds.Contains(a.Id)).Select(a => new { a.Id, a.ConsultationId }).ToListAsync(ct);
        var consultationIds = consultations.Select(c => c.Id).Concat(admissions.Where(a => a.ConsultationId != null).Select(a => a.ConsultationId!.Value)).ToList();
        var diagnoses = await db.Diagnoses.AsNoTracking()
            .Where(d => d.Code != null && ((d.ConsultationId != null && consultationIds.Contains(d.ConsultationId.Value)) || (d.AdmissionId != null && admissionIds.Contains(d.AdmissionId.Value))))
            .Select(d => new { d.ConsultationId, d.AdmissionId, d.Code, d.Primary, d.CreatedAt }).ToListAsync(ct);
        var result = new Dictionary<Guid, List<string>>();
        foreach (var bill in bills)
        {
            var noteIds = bill.VisitId is { } visitId
                ? consultations.Where(c => c.VisitId == visitId).Select(c => (Guid?)c.Id).ToHashSet()
                : admissions.Where(a => a.Id == bill.AdmissionId && a.ConsultationId != null).Select(a => a.ConsultationId).ToHashSet();
            result[bill.Id] = diagnoses.Where(d => (d.ConsultationId != null && noteIds.Contains(d.ConsultationId)) || (bill.AdmissionId != null && d.AdmissionId == bill.AdmissionId))
                .OrderByDescending(d => d.Primary).ThenBy(d => d.CreatedAt).Select(d => d.Code!.Trim()).Where(c => c.Length > 0).Distinct().ToList();
        }
        return result;
    }

    /// <summary>One claim with its lines, status history and HMO payments. Logs each patient on it (area hmo-claim).</summary>
    public async Task<HmoClaimDto> GetClaimAsync(Guid id, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        var dto = await ClaimAsync(id, ct);
        await guard.LogReadAsync(caller, dto.Lines.Select(l => l.PatientId), RecordGuard.Areas.HmoClaim, ct);
        return dto;
    }

    private async Task<HmoClaimDto> ClaimAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.HmoClaims.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Claim");
        var summary = (await SummariesAsync([entity], ct))[0];
        var email = await db.HmoProviders.AsNoTracking().Where(h => h.Id == summary.ProviderId).Select(h => h.ClaimEmail).FirstOrDefaultAsync(ct);
        var lines = await db.HmoClaimLines.AsNoTracking().Where(l => l.ClaimId == id).OrderBy(l => l.ServiceDate).ThenBy(l => l.BillNumber).ToListAsync(ct);
        var events = await (from e in db.HmoClaimEvents.AsNoTracking()
                            where e.ClaimId == id
                            orderby e.At, e.Id
                            select new HmoClaimEventDto(e.From, e.To, e.Note, db.Users.Where(u => u.Id == e.ByUserId).Select(u => u.FullName).FirstOrDefault() ?? "", e.At))
            .ToListAsync(ct);
        var payments = await (from p in db.HmoPayments.AsNoTracking()
                              where p.ClaimId == id
                              orderby p.ReceivedOn, p.At
                              select new HmoPaymentDto(p.Id, p.AmountMinor, p.ReceivedOn, p.Method, p.Reference,
                                  db.Users.Where(u => u.Id == p.RecordedByUserId).Select(u => u.FullName).FirstOrDefault() ?? "", p.At))
            .ToListAsync(ct);
        var toMove = await BillsToMoveToPatient(entity, lines.Select(l => l.BillId).Distinct().ToList()).CountAsync(ct);
        return new HmoClaimDto(summary, email,
            lines.Select(l => new HmoClaimLineDto(l.Id, l.BillId, l.PatientId, l.PatientName, l.PatientNumber, l.MemberNumber, l.Scheme, l.BillNumber,
                l.ServiceDate, l.DiagnosisCodes, l.Services.Select(s => new HmoClaimServiceDto(s.Description, s.Quantity, s.AmountMinor, s.HmoMinor)).ToList(),
                l.AmountMinor)).ToList(),
            events, payments, toMove);
    }

    /// <summary>
    /// The bills of a rejected claim with no payments that still carry this HMO's portion and are on no claim that holds them (not claimed
    /// again since). Nothing for any other claim.
    /// </summary>
    private IQueryable<PatientBill> BillsToMoveToPatient(HmoClaim claim, IReadOnlyList<Guid> billIds) =>
        claim.Status != HmoClaimStatus.Rejected || claim.PaidMinor > 0
            ? db.PatientBills.Where(_ => false)
            : Unheld(db.PatientBills).Where(b => billIds.Contains(b.Id) && b.HmoProviderId == claim.ProviderId && b.HmoMinor > 0);

    /// <summary>
    /// After a rejection with no payments: moves the HMO portion of each of the claim's bills (<see cref="BillsToMoveToPatient"/>) to the
    /// patient's portion, under the bill lock: every line's HMO amount back to 0 and the bill's HMO cleared, then the bill recalculated.
    /// Audited per bill (ids and amounts). 409 <c>claim_not_rejected</c> for a claim that isn't rejected, <c>claim_has_payments</c> for one
    /// the HMO paid towards. Bills already moved, re-split or claimed again are left alone, so a second call moves nothing.
    /// </summary>
    public async Task<HmoClaimDto> MoveToPatientAsync(Guid id, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var claim = await db.HmoClaims.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Claim");
        if (claim.Status != HmoClaimStatus.Rejected)
            throw new ConflictException("Only a rejected claim's bills can be moved to the patients.", "claim_not_rejected");
        if (claim.PaidMinor > 0) throw new ConflictException(ClaimHasPayments, "claim_has_payments");
        var billIds = await db.HmoClaimLines.Where(l => l.ClaimId == id).Select(l => l.BillId).Distinct().ToListAsync(ct);
        var bills = await BillsToMoveToPatient(claim, billIds).ToListAsync(ct);
        foreach (var bill in bills)
        {
            var before = bill.HmoMinor;
            await db.BillLines.Where(l => l.BillId == bill.Id && l.HmoMinor != 0).ExecuteUpdateAsync(s => s.SetProperty(l => l.HmoMinor, 0L), ct);
            bill.HmoProviderId = null;
            Audit(caller, "care.bill_hmo_moved_to_patient", nameof(PatientBill), bill.Id,
                new { billId = bill.Id, patientId = bill.PatientId, claimId = id, hmoProviderId = claim.ProviderId, hmoBeforeMinor = before });
            await db.SaveChangesAsync(ct);
            await billing.RecalculateAsync(bill.Id, ct);
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return await GetClaimAsync(id, ct);
    }

    /// <summary>Discards a Draft claim (409 <c>claim_not_draft</c> otherwise): its bills can be claimed again.</summary>
    public async Task DiscardClaimAsync(Guid id, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var claim = await db.HmoClaims.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Claim");
        await db.Entry(claim).ReloadAsync(ct);
        if (claim.Status != HmoClaimStatus.Draft) throw new ConflictException("Only a draft claim can be discarded.", "claim_not_draft");
        await db.HmoClaimLines.Where(l => l.ClaimId == id).ExecuteDeleteAsync(ct);
        await db.HmoClaimEvents.Where(e => e.ClaimId == id).ExecuteDeleteAsync(ct);
        db.HmoClaims.Remove(claim);
        Audit(caller, "care.hmo_claim_discarded", nameof(HmoClaim), id, new { claimId = id, claim.ProviderId, claim.TotalMinor });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    /// <summary>The moves a claim's status may make by hand.</summary>
    public static bool CanMove(HmoClaimStatus from, HmoClaimStatus to) => (from, to) switch
    {
        (HmoClaimStatus.Draft, HmoClaimStatus.Submitted) => true,
        (HmoClaimStatus.Submitted, HmoClaimStatus.PartPaid or HmoClaimStatus.Paid or HmoClaimStatus.Rejected) => true,
        (HmoClaimStatus.PartPaid, HmoClaimStatus.Paid or HmoClaimStatus.Rejected) => true,
        _ => false,
    };

    /// <summary>
    /// Moves the claim's status by hand with an optional comment (at most 500 characters): Draft → Submitted → PartPaid → Paid, or Rejected
    /// from Submitted. Paid and Rejected close the claim and write off what the HMO didn't pay (total − paid); closing as Paid with something
    /// written off needs the comment as the reason (400 <c>comment</c>). PartPaid needs a recorded payment. Rejected is refused once the HMO
    /// paid anything (409 <c>claim_has_payments</c>: close it as Paid). 409 <c>claim_status</c> for any other move. A rejected claim's
    /// <see cref="HmoClaimDto.BillsToMoveToPatient"/> prompts moving its bills' HMO portions to the patients. Under the bill lock; audited
    /// with ids and amounts.
    /// </summary>
    public async Task<HmoClaimDto> SetStatusAsync(Guid id, HmoClaimStatusRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        if (r.Status is not { } to || !Enum.IsDefined(to)) throw BadRequestException.Field("status", "Choose the claim's new status.");
        var comment = Optional(r.Comment, MaxComment, "comment", "The comment");

        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var claim = await db.HmoClaims.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Claim");
        await db.Entry(claim).ReloadAsync(ct);
        var from = claim.Status;
        if (!CanMove(from, to)) throw new ConflictException($"A {Label(from).ToLowerInvariant()} claim can't be marked {Label(to).ToLowerInvariant()}.", "claim_status");
        if (to == HmoClaimStatus.PartPaid && claim.PaidMinor <= 0) throw new ConflictException("Record the HMO's payment first.", "claim_no_payment");
        // A claim the HMO paid towards is never rejected: that would free its bills to be claimed again in full.
        if (to == HmoClaimStatus.Rejected && claim.PaidMinor > 0) throw new ConflictException(ClaimHasPayments, "claim_has_payments");
        if (to == HmoClaimStatus.Paid && claim.TotalMinor > claim.PaidMinor && comment is null) throw BadRequestException.Field("comment", WriteOffReason);
        var now = clock.GetUtcNow();
        claim.Status = to;
        claim.Note = comment;
        if (to == HmoClaimStatus.Submitted) claim.SubmittedAt = now;
        if (to is HmoClaimStatus.Paid or HmoClaimStatus.Rejected)
        {
            claim.ClosedAt = now;
            claim.WrittenOffMinor = Math.Max(0, claim.TotalMinor - claim.PaidMinor);
        }
        db.HmoClaimEvents.Add(new HmoClaimEvent { ClaimId = id, From = from, To = to, Note = comment, ByUserId = caller.UserId, At = now });
        Audit(caller, "care.hmo_claim_status", nameof(HmoClaim), id,
            new { claimId = id, from = from.ToString(), to = to.ToString(), claim.TotalMinor, claim.PaidMinor, claim.WrittenOffMinor });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await GetClaimAsync(id, ct);
    }

    /// <summary>
    /// Records money the HMO paid against a Submitted or PartPaid claim (409 <c>claim_not_open</c> otherwise), up to what is outstanding
    /// (400 <c>amountMinor</c>), under the bill lock. The status stays as it is: the cashier moves it. Audited with ids and amounts.
    /// </summary>
    public async Task<HmoClaimDto> RecordPaymentAsync(Guid id, HmoPaymentRequest r, CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        access.EnsureHmo(caller);
        if (r.AmountMinor is not { } amount || amount < 1) throw BadRequestException.Field("amountMinor", "Enter an amount above zero.");
        var method = r.Method ?? PayMethod.Transfer;
        if (method is not (PayMethod.Cash or PayMethod.Pos or PayMethod.Transfer)) throw BadRequestException.Field("method", "Choose transfer, cash or POS.");
        var reference = Optional(r.Reference, 100, "reference", "The reference");
        var today = CareCalendar.Today(clock.GetUtcNow());
        var receivedOn = r.ReceivedOn ?? today;
        if (receivedOn > today) throw BadRequestException.Field("receivedOn", "The date can't be in the future.");

        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.LockAsync(BillingService.LockKey(TenantId), ct);
        var claim = await db.HmoClaims.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Claim");
        await db.Entry(claim).ReloadAsync(ct);
        if (claim.Status is not (HmoClaimStatus.Submitted or HmoClaimStatus.PartPaid))
            throw new ConflictException("Payments are recorded on a submitted or part-paid claim.", "claim_not_open");
        var outstanding = claim.TotalMinor - claim.PaidMinor;
        if (amount > outstanding)
            throw BadRequestException.Field("amountMinor", $"The claim has {Money.Format(outstanding, "NGN")} outstanding. Enter that amount or less.");
        var payment = new HmoPayment
        {
            ClaimId = id, ProviderId = claim.ProviderId, AmountMinor = amount, ReceivedOn = receivedOn, Method = method, Reference = reference,
            RecordedByUserId = caller.UserId, At = clock.GetUtcNow(),
        };
        db.HmoPayments.Add(payment);
        claim.PaidMinor = checked(claim.PaidMinor + amount);
        Audit(caller, "care.hmo_payment", nameof(HmoClaim), id, new { claimId = id, paymentId = payment.Id, amountMinor = amount, claim.PaidMinor });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await GetClaimAsync(id, ct);
    }

    // ---------- Files ----------

    /// <summary>The claim's PDF (generic for every HMO): clinic, HMO, period, each encounter with its codes and services, totals. Logged.</summary>
    public async Task<(byte[] Pdf, string FileName)> ClaimPdfAsync(Guid id, CancellationToken ct)
    {
        var (claim, clinic) = await FileDataAsync(id, ct);
        var logo = await PrescriptionService.LogoAsync(storage, clinic.LogoKey, ct);
        var c = claim.Claim;
        var data = new HmoClaimPdfData(clinic.Name, clinic.Address, clinic.Phone, logo, c.ProviderName, Period(c.Month), Label(c.Status),
            CareCalendar.Today(clock.GetUtcNow()).ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
            claim.Lines.Select(l => new HmoClaimPdfLine(l.PatientName, l.PatientNumber, l.MemberNumber, l.Scheme,
                l.ServiceDate.ToString("d MMM yyyy", CultureInfo.InvariantCulture), l.BillNumber, string.Join(", ", l.DiagnosisCodes),
                l.Services.Select(s => (s.Description, s.Quantity, Money.Format(s.AmountMinor, "NGN"), Money.Format(s.HmoMinor, "NGN"))).ToList(),
                Money.Format(l.AmountMinor, "NGN"))).ToList(),
            Money.Format(c.TotalMinor, "NGN"), c.Encounters);
        return (await pdf.HmoClaimAsync(data, ct), FileName(c, "pdf"));
    }

    /// <summary>
    /// The claim's CSV: one row per covered service with the encounter's columns repeated (clinic, HMO, period, patient, member number, date,
    /// bill, diagnosis codes), then a total row. Formula-safe cells, a byte order mark, CRLF. Logged.
    /// </summary>
    public async Task<(byte[] Csv, string FileName)> ClaimCsvAsync(Guid id, CancellationToken ct)
    {
        var (claim, clinic) = await FileDataAsync(id, ct);
        var c = claim.Claim;
        var period = c.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("clinic,hmo,period,patient_name,patient_number,member_number,plan,service_date,bill_number,diagnosis_codes,service,quantity,amount,hmo_amount\r\n");
        foreach (var l in claim.Lines)
            foreach (var s in l.Services)
                sb.Append(CultureInfo.InvariantCulture,
                    $"{Cell(clinic.Name)},{Cell(c.ProviderName)},{Cell(period)},{Cell(l.PatientName)},{Cell(l.PatientNumber)},{Cell(l.MemberNumber)},{Cell(l.Scheme)},{l.ServiceDate:yyyy-MM-dd},{Cell(l.BillNumber)},{Cell(string.Join("; ", l.DiagnosisCodes))},{Cell(s.Description)},{s.Quantity},{Major(s.AmountMinor)},{Major(s.HmoMinor)}\r\n");
        sb.Append(CultureInfo.InvariantCulture, $"{Cell(clinic.Name)},{Cell(c.ProviderName)},{Cell(period)},{Cell("Total")},,,,,,,{Cell($"{c.Encounters} encounters")},,,{Major(c.TotalMinor)}\r\n");
        return ([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())], FileName(c, "csv"));
    }

    private async Task<(HmoClaimDto Claim, ClinicProfile Clinic)> FileDataAsync(Guid id, CancellationToken ct)
    {
        var claim = await GetClaimAsync(id, ct); // the role check and the access-log rows
        var clinic = await db.ClinicProfiles.AsNoTracking().FirstAsync(ct);
        return (claim, clinic);
    }

    private static string FileName(HmoClaimSummaryDto c, string extension)
    {
        var name = new string(c.ProviderName.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        return $"claim-{(name.Length == 0 ? "hmo" : name)}-{c.Month:yyyy-MM}.{extension}";
    }

    // ---------- Debtors ----------

    /// <summary>What each HMO owes (open claims), has in drafts and has not been claimed yet. The cashier and the director (and the support view).</summary>
    public async Task<HmoDebtorsReportDto> DebtorsAsync(CancellationToken ct)
    {
        var caller = await access.CallerAsync(ct);
        if (!caller.CanReadHmoMoney) throw new ForbiddenException(CareAccess.HmoRefused);
        var providers = await db.HmoProviders.AsNoTracking().OrderBy(h => h.Name).Select(h => new { h.Id, h.Name }).ToListAsync(ct);
        var claims = await db.HmoClaims.AsNoTracking().Where(c => c.Status == HmoClaimStatus.Draft || c.Status == HmoClaimStatus.Submitted || c.Status == HmoClaimStatus.PartPaid)
            .Select(c => new { c.ProviderId, c.Status, c.TotalMinor, c.PaidMinor, c.SubmittedAt }).ToListAsync(ct);
        var unclaimed = await Unheld(db.PatientBills.AsNoTracking())
            .Where(b => b.HmoProviderId != null && b.HmoMinor > 0)
            .GroupBy(b => b.HmoProviderId!.Value).Select(g => new { ProviderId = g.Key, Minor = g.Sum(b => b.HmoMinor) }).ToDictionaryAsync(g => g.ProviderId, g => g.Minor, ct);
        var rows = providers.Select(p =>
            {
                var open = claims.Where(c => c.ProviderId == p.Id && c.Status != HmoClaimStatus.Draft).ToList();
                var claimed = open.Sum(c => c.TotalMinor);
                var paid = open.Sum(c => c.PaidMinor);
                return new HmoDebtorDto(p.Id, p.Name, open.Count, claimed, paid, claimed - paid,
                    claims.Where(c => c.ProviderId == p.Id && c.Status == HmoClaimStatus.Draft).Sum(c => c.TotalMinor), unclaimed.GetValueOrDefault(p.Id),
                    open.Min(c => c.SubmittedAt));
            })
            .Where(r => r.OutstandingMinor > 0 || r.DraftMinor > 0 || r.UnclaimedMinor > 0)
            .OrderByDescending(r => r.OutstandingMinor).ThenBy(r => r.ProviderName).ToList();
        return new HmoDebtorsReportDto(rows.Sum(r => r.OutstandingMinor), rows.Sum(r => r.DraftMinor), rows.Sum(r => r.UnclaimedMinor), rows);
    }

    public async Task<byte[]> DebtorsCsvAsync(CancellationToken ct)
    {
        var report = await DebtorsAsync(ct);
        var sb = new StringBuilder("hmo,open_claims,claimed,paid,outstanding,drafts,unclaimed,oldest_submitted\r\n");
        foreach (var r in report.Providers)
            sb.Append(CultureInfo.InvariantCulture,
                $"{Cell(r.ProviderName)},{r.OpenClaims},{Major(r.ClaimedMinor)},{Major(r.PaidMinor)},{Major(r.OutstandingMinor)},{Major(r.DraftMinor)},{Major(r.UnclaimedMinor)},{(r.OldestSubmittedAt is { } at ? CareCalendar.Today(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "")}\r\n");
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    // ---------- Helpers ----------

    public static string Label(HmoClaimStatus status) => status switch
    {
        HmoClaimStatus.PartPaid => "Partly paid",
        _ => status.ToString(),
    };

    private static string Period(DateOnly month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private static string Cell(string? value) => Platform.Csv.Cell(value);

    private static string Major(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    private static string? Optional(string? raw, int max, string field, string what)
    {
        var value = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        if (value is { Length: var n } && n > max) throw BadRequestException.Field(field, $"{what} can have at most {max} characters.");
        return value;
    }

    /// <summary>An explicit audit row with ids and amounts only (never a member number, a code or a name).</summary>
    private void Audit(CareCaller caller, string action, string entityType, Guid entityId, object after) =>
        db.AuditLogs.Add(new AuditLog
        {
            TenantId = TenantId, ActorId = caller.UserId, Action = action, EntityType = entityType, EntityId = entityId.ToString(),
            AfterJson = JsonSerializer.Serialize(after), Ip = user.IpAddress, CreatedAt = clock.GetUtcNow(),
        });
}
