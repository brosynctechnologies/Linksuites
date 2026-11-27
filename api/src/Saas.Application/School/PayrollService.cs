using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.School;

public sealed record PayLineDto(string Name, long AmountMinor);
public sealed record StaffSalaryDto(
    Guid StaffId, string Name, string JobTitle, string? StaffNo, bool HasSalary, long BasicMinor, IReadOnlyList<PayLineDto> Allowances,
    IReadOnlyList<PayLineDto> Deductions, long GrossMinor, long NetMinor, string? BankName, string? AccountNumber, string? AccountName);
public sealed record SaveSalaryRequest(long BasicMinor, IReadOnlyList<PayLineDto>? Allowances, IReadOnlyList<PayLineDto>? Deductions, string? BankName, string? AccountNumber, string? AccountName);
public sealed record CreatePayrollRunRequest(int Year, int Month);
public sealed record PayslipDto(
    Guid Id, Guid RunId, int Year, int Month, string Label, PayrollRunStatus Status, Guid StaffId, string Name, string JobTitle, string? StaffNo,
    long BasicMinor, IReadOnlyList<PayLineDto> Allowances, IReadOnlyList<PayLineDto> Deductions, long GrossMinor, long DeductionsMinor, long NetMinor,
    string? BankName, string? AccountNumber, string? AccountName);
public sealed record PayrollRunDto(Guid Id, int Year, int Month, string Label, PayrollRunStatus Status, int Staff, long GrossMinor, long DeductionsMinor, long NetMinor, DateTimeOffset? FinalisedAt);
public sealed record PayrollRunDetailDto(
    Guid Id, int Year, int Month, string Label, PayrollRunStatus Status, int Staff, long GrossMinor, long DeductionsMinor, long NetMinor, DateTimeOffset? FinalisedAt,
    IReadOnlyList<PayslipDto> Payslips);

/// <summary>One payslip on A5, for the PDF.</summary>
public sealed record PayslipData(string SchoolName, string? Address, string Period, string Name, string JobTitle, string? StaffNo,
    IReadOnlyList<(string Label, string Amount)> Earnings, IReadOnlyList<(string Label, string Amount)> Deductions, string Gross, string TotalDeductions, string Net,
    string? BankLine, bool Draft);

/// <summary>
/// Payroll: each staff member's salary (basic plus allowances minus deductions), a monthly run that copies them into payslips, payslip
/// PDFs, a bank schedule (CSV) for the school to upload to its bank (no transfers are made), and the run's gross total as a "Payroll"
/// expense once finalised. A finalised run never changes. The proprietor and the bursar only (the route policy); every member reads
/// their own finalised payslips.
/// </summary>
public sealed class PayrollService(IAppDbContext db, ITenantContext tenant, ICurrentUser user, SchoolAccess access, ISchoolPdf pdf, IDbErrors dbErrors, TimeProvider clock)
{
    public const string ExpenseCategory = "Payroll";
    public const long MaxAmountMinor = 100_000_000_00; // ₦100,000,000 a month
    public const string RunFinalised = "This payroll run is finalised, so it can't change.";
    public const string BankScheduleHeader = "staff number,name,bank,account number,account name,amount,narration";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();

    // ---------- Salaries ----------

    public async Task<IReadOnlyList<StaffSalaryDto>> ListSalariesAsync(CancellationToken ct)
    {
        var staff = await ActiveStaffAsync(ct);
        var salaries = await db.StaffSalaries.AsNoTracking().ToDictionaryAsync(s => s.StaffId, ct);
        return staff.Select(s => ToDto(s.Id, s.Name, s.JobTitle, s.StaffNo, salaries.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<StaffSalaryDto> SaveSalaryAsync(Guid staffId, SaveSalaryRequest r, CancellationToken ct)
    {
        var staff = (await ActiveStaffAsync(ct)).FirstOrDefault(s => s.Id == staffId) ?? throw new NotFoundException("Staff member");
        if (r.BasicMinor < 0 || r.BasicMinor > MaxAmountMinor) throw BadRequestException.Field("basicMinor", "Enter the monthly basic pay in kobo.");
        var allowances = CleanLines(r.Allowances, "allowances");
        var deductions = CleanLines(r.Deductions, "deductions");
        var gross = r.BasicMinor + allowances.Sum(a => a.AmountMinor);
        if (gross > MaxAmountMinor) throw BadRequestException.Field("allowances", "That pay is too large.");
        if (deductions.Sum(d => d.AmountMinor) > gross) throw BadRequestException.Field("deductions", "Deductions can't be more than the basic pay and allowances.");
        var accountNumber = Text.Clean(r.AccountNumber, 10, "accountNumber", "the account number");
        if (accountNumber is not null && (accountNumber.Length != 10 || !accountNumber.All(char.IsAsciiDigit)))
            throw BadRequestException.Field("accountNumber", "Enter the 10-digit account number (NUBAN).");

        var salary = await db.StaffSalaries.FirstOrDefaultAsync(s => s.StaffId == staffId, ct);
        if (salary is null) db.StaffSalaries.Add(salary = new StaffSalary { TenantId = TenantId, StaffId = staffId });
        salary.BasicMinor = r.BasicMinor;
        salary.AllowancesJson = JsonSerializer.Serialize(allowances, Json);
        salary.DeductionsJson = JsonSerializer.Serialize(deductions, Json);
        salary.BankName = Text.Clean(r.BankName, 80, "bankName", "the bank name");
        salary.AccountNumber = accountNumber;
        salary.AccountName = Text.Clean(r.AccountName, 120, "accountName", "the account name");
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException("Someone else saved this salary at the same time. Reload and try again.", "salary_conflict"); }
        return ToDto(staff.Id, staff.Name, staff.JobTitle, staff.StaffNo, salary);
    }

    /// <summary>Takes the member off payroll (future runs). Finalised payslips stay.</summary>
    public async Task RemoveSalaryAsync(Guid staffId, CancellationToken ct)
    {
        var salary = await db.StaffSalaries.FirstOrDefaultAsync(s => s.StaffId == staffId, ct) ?? throw new NotFoundException("Salary");
        db.StaffSalaries.Remove(salary);
        await db.SaveChangesAsync(ct);
    }

    private static List<PayLineDto> CleanLines(IReadOnlyList<PayLineDto>? lines, string field)
    {
        var list = lines ?? [];
        if (list.Count > 20) throw BadRequestException.Field(field, "Use at most 20 lines.");
        return list.Select(l =>
        {
            var name = Text.Clean(l.Name, 60, field, "a line name") ?? throw BadRequestException.Field(field, "Give every line a name, such as Housing or Pension.");
            if (l.AmountMinor <= 0 || l.AmountMinor > MaxAmountMinor) throw BadRequestException.Field(field, $"Enter an amount above zero for {name}.");
            return new PayLineDto(name, l.AmountMinor);
        }).ToList();
    }

    private static IReadOnlyList<PayLineDto> Lines(string json) => JsonSerializer.Deserialize<List<PayLineDto>>(json, Json) ?? [];

    private static StaffSalaryDto ToDto(Guid staffId, string name, string jobTitle, string? staffNo, StaffSalary? s)
    {
        if (s is null) return new StaffSalaryDto(staffId, name, jobTitle, staffNo, false, 0, [], [], 0, 0, null, null, null);
        var allowances = Lines(s.AllowancesJson);
        var deductions = Lines(s.DeductionsJson);
        var gross = s.BasicMinor + allowances.Sum(a => a.AmountMinor);
        return new StaffSalaryDto(staffId, name, jobTitle, staffNo, true, s.BasicMinor, allowances, deductions, gross, gross - deductions.Sum(d => d.AmountMinor),
            s.BankName, s.AccountNumber, s.AccountName);
    }

    private sealed record StaffRow(Guid Id, string Name, string JobTitle, string? StaffNo);

    private async Task<List<StaffRow>> ActiveStaffAsync(CancellationToken ct) =>
        await (from p in db.StaffProfiles.AsNoTracking()
               join m in db.Memberships on p.MembershipId equals m.Id
               join u in db.Users on m.UserId equals u.Id
               where m.Status == MembershipStatus.Active
               orderby u.FullName
               select new StaffRow(p.Id, u.FullName, p.JobTitle, p.StaffNo)).ToListAsync(ct);

    // ---------- Runs ----------

    public async Task<IReadOnlyList<PayrollRunDto>> ListRunsAsync(CancellationToken ct)
    {
        var runs = await db.PayrollRuns.AsNoTracking().OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).ToListAsync(ct);
        var ids = runs.Select(r => r.Id).ToList();
        var totals = await db.Payslips.AsNoTracking().Where(p => ids.Contains(p.RunId)).GroupBy(p => p.RunId)
            .Select(g => new { g.Key, N = g.Count(), Gross = g.Sum(p => p.GrossMinor), Ded = g.Sum(p => p.DeductionsMinor), Net = g.Sum(p => p.NetMinor) })
            .ToDictionaryAsync(x => x.Key, ct);
        return runs.Select(r =>
        {
            var t = totals.GetValueOrDefault(r.Id);
            return new PayrollRunDto(r.Id, r.Year, r.Month, Label(r.Year, r.Month), r.Status, t?.N ?? 0, t?.Gross ?? 0, t?.Ded ?? 0, t?.Net ?? 0, r.FinalisedAt);
        }).ToList();
    }

    public async Task<PayrollRunDetailDto> GetRunAsync(Guid id, CancellationToken ct)
    {
        var run = await db.PayrollRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Payroll run");
        var slips = await db.Payslips.AsNoTracking().Where(p => p.RunId == id).OrderBy(p => p.Name).ToListAsync(ct);
        return new PayrollRunDetailDto(run.Id, run.Year, run.Month, Label(run.Year, run.Month), run.Status, slips.Count, slips.Sum(p => p.GrossMinor),
            slips.Sum(p => p.DeductionsMinor), slips.Sum(p => p.NetMinor), run.FinalisedAt, slips.Select(p => ToDto(p, run)).ToList());
    }

    /// <summary>Starts a month's run as a draft, with a payslip for each active member who has a salary. One run per month (409).</summary>
    public async Task<PayrollRunDetailDto> CreateRunAsync(CreatePayrollRunRequest r, CancellationToken ct)
    {
        if (r.Month is < 1 or > 12) throw BadRequestException.Field("month", "Choose a month.");
        var today = SchoolCalendar.Today(clock.GetUtcNow());
        var next = today.AddMonths(1);
        if (r.Year < 2000 || r.Year * 12 + r.Month > next.Year * 12 + next.Month) throw BadRequestException.Field("month", "Choose this month, next month or an earlier one.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        if (await db.PayrollRuns.AnyAsync(x => x.Year == r.Year && x.Month == r.Month, ct))
            throw new ConflictException($"There is already a payroll run for {Label(r.Year, r.Month)}.", "duplicate_payroll_run");
        var run = new PayrollRun { TenantId = TenantId, Year = r.Year, Month = r.Month, Status = PayrollRunStatus.Draft };
        db.PayrollRuns.Add(run);
        await BuildPayslipsAsync(run.Id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetRunAsync(run.Id, ct);
    }

    /// <summary>Rebuilds a draft's payslips from the salaries as they are now.</summary>
    public async Task<PayrollRunDetailDto> RefreshRunAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        await DraftAsync(id, ct);
        await db.Payslips.Where(p => p.RunId == id).ExecuteDeleteAsync(ct);
        await BuildPayslipsAsync(id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetRunAsync(id, ct);
    }

    public async Task DeleteRunAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var run = await DraftAsync(id, ct);
        db.PayrollRuns.Remove(run);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Finalises a draft: from then on it can't be rebuilt, deleted or edited, and its gross total is recorded as a "Payroll" expense dated
    /// the month's last day (today, when that is still ahead), so the expenses and finance reports include it. A conditional update under the
    /// payroll lock: finalising twice is 409.
    /// </summary>
    public async Task<PayrollRunDetailDto> FinaliseAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockAsync(LockKey(TenantId), ct);
        var run = await DraftAsync(id, ct);
        var slips = await db.Payslips.Where(p => p.RunId == id).ToListAsync(ct);
        if (slips.Count == 0) throw BadRequestException.Field("id", "This run has no payslips. Set salaries first, then refresh the run.");
        var today = SchoolCalendar.Today(clock.GetUtcNow());
        var monthEnd = new DateOnly(run.Year, run.Month, 1).AddMonths(1).AddDays(-1);
        var expense = new SchoolExpense
        {
            TenantId = TenantId, Category = ExpenseCategory, AmountMinor = slips.Sum(p => p.GrossMinor), Date = monthEnd > today ? today : monthEnd,
            Note = $"Payroll for {Label(run.Year, run.Month)}: {slips.Count} staff (finalised run)", RecordedBy = user.UserId, PayrollRunId = run.Id,
        };
        db.SchoolExpenses.Add(expense);
        run.Status = PayrollRunStatus.Finalised;
        run.FinalisedAt = clock.GetUtcNow();
        run.FinalisedByUserId = user.UserId;
        run.ExpenseId = expense.Id;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetRunAsync(id, ct);
    }

    /// <summary>The bank schedule of a finalised run: one row per payslip with pay to send, for the school to upload to its bank.</summary>
    public async Task<(byte[] Csv, string FileName)> BankScheduleAsync(Guid id, CancellationToken ct)
    {
        var run = await db.PayrollRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Payroll run");
        if (run.Status != PayrollRunStatus.Finalised)
            throw new ConflictException("Finalise the run first: the bank schedule is made from finalised payslips only.", "payroll_not_finalised");
        var slips = await db.Payslips.AsNoTracking().Where(p => p.RunId == id && p.NetMinor > 0).OrderBy(p => p.Name).ToListAsync(ct);
        var school = await db.SchoolProfiles.AsNoTracking().Select(p => p.Name).FirstOrDefaultAsync(ct) ?? "School";
        var sb = new StringBuilder();
        sb.Append(BankScheduleHeader).Append("\r\n");
        foreach (var p in slips)
            sb.Append(string.Join(',', new[]
            {
                Csv(p.StaffNo), Csv(p.Name), Csv(p.BankName), Csv(p.AccountNumber), Csv(p.AccountName),
                (p.NetMinor / 100m).ToString("0.00", CultureInfo.InvariantCulture), Csv($"{school} salary {Label(run.Year, run.Month)}"),
            })).Append("\r\n");
        return (new UTF8Encoding(true).GetBytes(sb.ToString()), $"bank-schedule-{run.Year}-{run.Month:D2}.csv");
    }

    /// <summary>A CSV cell: quoted when needed, and a leading = + - @ neutralised so a spreadsheet never runs it as a formula.</summary>
    private static string Csv(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    private async Task<PayrollRun> DraftAsync(Guid id, CancellationToken ct)
    {
        var run = await db.PayrollRuns.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Payroll run");
        if (run.Status != PayrollRunStatus.Draft) throw new ConflictException(RunFinalised, "payroll_finalised");
        return run;
    }

    private async Task BuildPayslipsAsync(Guid runId, CancellationToken ct)
    {
        var staff = (await ActiveStaffAsync(ct)).ToDictionary(s => s.Id);
        foreach (var s in await db.StaffSalaries.AsNoTracking().ToListAsync(ct))
        {
            if (!staff.TryGetValue(s.StaffId, out var who)) continue; // left the school
            var dto = ToDto(who.Id, who.Name, who.JobTitle, who.StaffNo, s);
            db.Payslips.Add(new Payslip
            {
                TenantId = TenantId, RunId = runId, StaffId = s.StaffId, Name = who.Name, JobTitle = who.JobTitle, StaffNo = who.StaffNo,
                BasicMinor = s.BasicMinor, AllowancesJson = s.AllowancesJson, DeductionsJson = s.DeductionsJson,
                GrossMinor = dto.GrossMinor, DeductionsMinor = dto.GrossMinor - dto.NetMinor, NetMinor = dto.NetMinor,
                BankName = s.BankName, AccountNumber = s.AccountNumber, AccountName = s.AccountName,
            });
        }
    }

    // ---------- Payslips ----------

    public async Task<(byte[] Pdf, string FileName)> PayslipPdfAsync(Guid payslipId, CancellationToken ct)
    {
        var slip = await db.Payslips.AsNoTracking().FirstOrDefaultAsync(p => p.Id == payslipId, ct) ?? throw new NotFoundException("Payslip");
        return await RenderAsync(slip, ct);
    }

    /// <summary>The signed-in member's own payslips from finalised runs, newest first.</summary>
    public async Task<IReadOnlyList<PayslipDto>> MyPayslipsAsync(CancellationToken ct)
    {
        if (await access.StaffIdAsync(ct) is not { } staffId) return [];
        var rows = await (from p in db.Payslips.AsNoTracking()
                          where p.StaffId == staffId
                          join r in db.PayrollRuns on p.RunId equals r.Id
                          where r.Status == PayrollRunStatus.Finalised
                          orderby r.Year descending, r.Month descending
                          select new { p, r }).Take(60).ToListAsync(ct);
        return rows.Select(x => ToDto(x.p, x.r)).ToList();
    }

    /// <summary>One of the member's own finalised payslips as PDF; anyone else's (or a draft's) is 404.</summary>
    public async Task<(byte[] Pdf, string FileName)> MyPayslipPdfAsync(Guid payslipId, CancellationToken ct)
    {
        var staffId = await access.StaffIdAsync(ct);
        var slip = await (from p in db.Payslips.AsNoTracking()
                          where p.Id == payslipId && staffId != null && p.StaffId == staffId
                          join r in db.PayrollRuns on p.RunId equals r.Id
                          where r.Status == PayrollRunStatus.Finalised
                          select p).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Payslip");
        return await RenderAsync(slip, ct);
    }

    private async Task<(byte[] Pdf, string FileName)> RenderAsync(Payslip slip, CancellationToken ct)
    {
        var run = await db.PayrollRuns.AsNoTracking().FirstAsync(r => r.Id == slip.RunId, ct);
        var profile = await db.SchoolProfiles.AsNoTracking().FirstOrDefaultAsync(ct);
        var currency = await db.Tenants.Where(t => t.Id == TenantId).Select(t => t.Currency).FirstAsync(ct);
        string M(long minor) => Money.Format(minor, currency);
        var earnings = new List<(string, string)> { ("Basic pay", M(slip.BasicMinor)) };
        earnings.AddRange(Lines(slip.AllowancesJson).Select(a => (a.Name, M(a.AmountMinor))));
        var deductions = Lines(slip.DeductionsJson).Select(d => (d.Name, M(d.AmountMinor))).ToList();
        var bank = slip.AccountNumber is null ? null : $"{slip.BankName ?? "Bank"} {slip.AccountNumber}{(slip.AccountName is null ? "" : $" ({slip.AccountName})")}";
        var data = new PayslipData(profile?.Name ?? "School", profile?.Address, Label(run.Year, run.Month), slip.Name, slip.JobTitle, slip.StaffNo,
            earnings, deductions, M(slip.GrossMinor), M(slip.DeductionsMinor), M(slip.NetMinor), bank, run.Status == PayrollRunStatus.Draft);
        return (await pdf.PayslipAsync(data, ct), $"payslip-{run.Year}-{run.Month:D2}.pdf");
    }

    private static PayslipDto ToDto(Payslip p, PayrollRun r) => new(p.Id, p.RunId, r.Year, r.Month, Label(r.Year, r.Month), r.Status, p.StaffId, p.Name, p.JobTitle, p.StaffNo,
        p.BasicMinor, Lines(p.AllowancesJson), Lines(p.DeductionsJson), p.GrossMinor, p.DeductionsMinor, p.NetMinor, p.BankName, p.AccountNumber, p.AccountName);

    public static string Label(int year, int month) => new DateOnly(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    internal static long LockKey(Guid tenantId) => BitConverter.ToInt64(tenantId.ToByteArray(), 0) ^ 0x50415952;
}
