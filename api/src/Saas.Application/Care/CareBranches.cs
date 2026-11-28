using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Branches;
using Saas.Application.Common;
using Saas.Domain.Care;

namespace Saas.Application.Care;

/// <summary>
/// Wave 4 multi-branch: one clinic's figures for the group dashboard, read as that clinic (the group service sets the tenant). Takings and
/// debtors come from the clinic's own reports, so the dashboard always agrees with them. Counts and money only, nothing clinical.
/// </summary>
public sealed class CareBranchFigures(IAppDbContext db, CareReportService reports, TimeProvider clock)
{
    private static DateTimeOffset Start(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), CareCalendar.LagosOffset).ToUniversalTime();

    public async Task<CareBranchFiguresDto> GetAsync(CancellationToken ct)
    {
        var today = CareCalendar.Today(clock.GetUtcNow());
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        DateTimeOffset todayFrom = Start(today), end = Start(today.AddDays(1)), monthFrom = Start(monthStart);
        var seenToday = await db.Visits.Where(v => v.ArrivedAt >= todayFrom && v.ArrivedAt < end).Select(v => v.PatientId).Distinct().CountAsync(ct);
        var seenMonth = await db.Visits.Where(v => v.ArrivedAt >= monthFrom && v.ArrivedAt < end).Select(v => v.PatientId).Distinct().CountAsync(ct);
        var admitted = await db.Admissions.CountAsync(a => a.Status == AdmissionStatus.Admitted, ct);
        var admissionsMonth = await db.Admissions.CountAsync(a => a.AdmittedAt >= monthFrom && a.AdmittedAt < end, ct);
        var takingsToday = await reports.TakingsAsync(today, today, ct);
        var takingsMonth = await reports.TakingsAsync(monthStart, today, ct);
        var debtors = await reports.DebtorsAsync(ct);
        return new CareBranchFiguresDto(seenToday, seenMonth, admitted, admissionsMonth, takingsToday.TotalMinor, takingsMonth.TotalMinor, debtors.Count, debtors.TotalMinor);
    }

    public static CareBranchFiguresDto Total(IReadOnlyList<CareBranchFiguresDto> rows) => new(
        rows.Sum(r => r.PatientsSeenToday), rows.Sum(r => r.PatientsSeenThisMonth), rows.Sum(r => r.Admitted), rows.Sum(r => r.AdmissionsThisMonth),
        rows.Sum(r => r.TakingsToday), rows.Sum(r => r.TakingsThisMonth), rows.Sum(r => r.Debtors), rows.Sum(r => r.DebtorsOwedMinor));
}

/// <summary>
/// Copies a clinic's setup into a new branch: its price list (inactive items too, as they are) and its wards with their bed price item,
/// minimum deposit and kind, plus the clinic's registration and consultation items and deposit settings. No beds (beds count against the
/// branch's own plan), no ward nurses, no staff, patients or money.
/// </summary>
public sealed class CareSetupCopier(IAppDbContext db, ITenantContext tenant) : IBranchSetupCopier
{
    public string Product => Products.Care;

    public async Task CopyAsync(Guid fromTenantId, CancellationToken ct)
    {
        var to = tenant.TenantId ?? throw new ForbiddenException();
        var items = await db.PriceItems.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == fromTenantId).ToListAsync(ct);
        var wards = await db.Wards.IgnoreQueryFilters().AsNoTracking().Where(w => w.TenantId == fromTenantId).ToListAsync(ct);
        var source = await db.ClinicProfiles.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(p => p.TenantId == fromTenantId, ct);

        var itemMap = new Dictionary<Guid, Guid>();
        foreach (var p in items)
        {
            var copy = new PriceItem { TenantId = to, Name = p.Name, Category = p.Category, PriceMinor = p.PriceMinor, Active = p.Active };
            itemMap[p.Id] = copy.Id;
            db.PriceItems.Add(copy);
        }
        foreach (var w in wards.Where(w => itemMap.ContainsKey(w.BedPriceItemId)))
            db.Wards.Add(new Ward { TenantId = to, Name = w.Name, Kind = w.Kind, BedPriceItemId = itemMap[w.BedPriceItemId], MinDepositMinor = w.MinDepositMinor });
        if (source is not null && await db.ClinicProfiles.FirstOrDefaultAsync(ct) is { } profile)
        {
            profile.MinDepositMinor = source.MinDepositMinor;
            profile.LowDepositThresholdMinor = source.LowDepositThresholdMinor;
            profile.DispensesDrugs = source.DispensesDrugs;
            if (source.RegistrationPriceItemId is { } reg && itemMap.TryGetValue(reg, out var regCopy)) profile.RegistrationPriceItemId = regCopy;
            if (source.ConsultationPriceItemId is { } con && itemMap.TryGetValue(con, out var conCopy)) profile.ConsultationPriceItemId = conCopy;
        }
        await db.SaveChangesAsync(ct);
    }
}
