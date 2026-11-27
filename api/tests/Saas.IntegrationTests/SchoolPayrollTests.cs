using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using static Saas.IntegrationTests.SchoolOpsKit;

namespace Saas.IntegrationTests;

/// <summary>
/// Payroll (wave 4, 4b item 6): salaries (basic + allowances − deductions), a monthly run with payslip PDFs, the gross in the expenses and
/// finance summary, a bank schedule CSV, and finalising that locks the run. The proprietor and the bursar only; every member sees their own
/// finalised payslips and nobody else's.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolPayrollTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);
    private readonly SchoolOpsKit ops = new(api);

    private sealed record Setup(SchoolKit.School School, HttpClient Bursar, HttpClient Admin, HttpClient Teacher, Guid TeacherStaffId, Guid OtherStaffId, HttpClient Other);

    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync($"{name} {Guid.NewGuid().ToString("N")[..6]}");
        var (bursar, _) = await kit.StaffAsync(school, MemberRole.Accountant, "Bursar");
        var (admin, _) = await kit.StaffAsync(school, MemberRole.Admin, "Principal");
        var (teacher, _, teacherStaff) = await ops.StaffWithDutiesAsync(kit, school, MemberRole.Staff, "Teacher");
        var (other, _, otherStaff) = await ops.StaffWithDutiesAsync(kit, school, MemberRole.Staff, "Teacher Two");
        return new Setup(school, bursar, admin, teacher, teacherStaff, otherStaff, other);
    }

    private static object Pay(long basic, long housing, long tax, string account = "0123456789") => new
    {
        basicMinor = basic,
        allowances = housing == 0 ? Array.Empty<object>() : new object[] { new { name = "Housing", amountMinor = housing } },
        deductions = tax == 0 ? Array.Empty<object>() : new object[] { new { name = "PAYE tax", amountMinor = tax } },
        bankName = "First Bank", accountNumber = account, accountName = "=Ada Teacher",
    };

    [Fact]
    public async Task A_run_makes_payslips_an_expense_and_a_bank_schedule_then_locks()
    {
        var s = await SetupAsync("Payroll Run School");
        var saved = await Json(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(10_000_000, 2_000_000, 1_500_000), Ct));
        Assert.Equal(12_000_000, saved.GetProperty("grossMinor").GetInt64());
        Assert.Equal(10_500_000, saved.GetProperty("netMinor").GetInt64());
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/payroll/salaries/{s.OtherStaffId}", Pay(8_000_000, 1_000_000, 500_000, "9876543210"), Ct));
        await ProblemAsync(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(100, 0, 1_000), Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(100, 10, 1, "12345"), Ct), HttpStatusCode.BadRequest);

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        var last = today.AddMonths(-1);
        var run = await Json(await s.Bursar.PostAsJsonAsync("/api/school/payroll/runs", new { year = last.Year, month = last.Month }, Ct));
        var runId = run.GetProperty("id").GetGuid();
        Assert.Equal("Draft", run.GetProperty("status").GetString());
        Assert.Equal(2, run.GetProperty("payslips").GetArrayLength());
        Assert.Equal(21_000_000, run.GetProperty("grossMinor").GetInt64());
        await ProblemAsync(await s.Bursar.PostAsJsonAsync("/api/school/payroll/runs", new { year = last.Year, month = last.Month }, Ct), HttpStatusCode.Conflict);

        // A draft follows salary changes on refresh; staff don't see drafts.
        await Json(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(11_000_000, 2_000_000, 1_500_000), Ct));
        Assert.Equal(22_000_000, (await Json(await s.Bursar.PostAsync($"/api/school/payroll/runs/{runId}/refresh", null, Ct))).GetProperty("grossMinor").GetInt64());
        Assert.Empty((await Json(await s.Teacher.GetAsync("/api/school/my-payslips", Ct))).EnumerateArray());
        await ProblemAsync(await s.Bursar.GetAsync($"/api/school/payroll/runs/{runId}/bank-schedule.csv", Ct), HttpStatusCode.Conflict);

        // Finalising twice at once: one wins. Then the run can't change.
        var finals = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => s.Bursar.PostAsync($"/api/school/payroll/runs/{runId}/finalise", null, Ct)));
        Assert.Equal(1, finals.Count(r => r.StatusCode == HttpStatusCode.OK));
        await ProblemAsync(await s.Bursar.PostAsync($"/api/school/payroll/runs/{runId}/refresh", null, Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.Bursar.DeleteAsync($"/api/school/payroll/runs/{runId}", Ct), HttpStatusCode.Conflict);
        await Json(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(50_000_000, 0, 0), Ct));
        Assert.Equal(22_000_000, (await Json(await s.Bursar.GetAsync($"/api/school/payroll/runs/{runId}", Ct))).GetProperty("grossMinor").GetInt64());

        // The gross is a Payroll expense in the expenses list and the finance summary, and can't be edited there.
        var expense = await api.WithDbAsync(db => db.SchoolExpenses.IgnoreQueryFilters().SingleAsync(x => x.TenantId == s.School.TenantId && x.PayrollRunId == runId, Ct));
        Assert.Equal(22_000_000, expense.AmountMinor);
        Assert.Equal("Payroll", expense.Category);
        await ProblemAsync(await s.Bursar.DeleteAsync($"/api/school/expenses/{expense.Id}", Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.Bursar.PutAsJsonAsync($"/api/school/expenses/{expense.Id}", new { category = "Payroll", amountMinor = 1, date = expense.Date }, Ct), HttpStatusCode.Conflict);
        var listed = await Json(await s.Bursar.GetAsync($"/api/school/expenses?from={expense.Date:yyyy-MM-dd}&to={expense.Date:yyyy-MM-dd}", Ct));
        Assert.Contains(listed.EnumerateArray(), x => x.GetProperty("id").GetGuid() == expense.Id);

        // The bank schedule: net pay per person, cells safe for spreadsheets.
        var csv = await s.Bursar.GetAsync($"/api/school/payroll/runs/{runId}/bank-schedule.csv", Ct);
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var text = await csv.Content.ReadAsStringAsync(Ct);
        Assert.Contains("staff number,name,bank,account number,account name,amount,narration", text);
        Assert.Contains("0123456789", text);
        Assert.Contains("115000.00", text); // 11,000,000 + 2,000,000 − 1,500,000 kobo
        Assert.Contains("'=Ada Teacher", text);

        // Payslip PDFs for the payroll roles; each member sees only their own finalised payslips.
        var slips = (await Json(await s.Bursar.GetAsync($"/api/school/payroll/runs/{runId}", Ct))).GetProperty("payslips").EnumerateArray().ToList();
        var mineId = slips.Single(p => p.GetProperty("staffId").GetGuid() == s.TeacherStaffId).GetProperty("id").GetGuid();
        var theirsId = slips.Single(p => p.GetProperty("staffId").GetGuid() == s.OtherStaffId).GetProperty("id").GetGuid();
        var pdf = await s.Bursar.GetAsync($"/api/school/payroll/payslips/{mineId}.pdf", Ct);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var mine = await Json(await s.Teacher.GetAsync("/api/school/my-payslips", Ct));
        var slip = Assert.Single(mine.EnumerateArray());
        Assert.Equal(11_500_000, slip.GetProperty("netMinor").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await s.Teacher.GetAsync($"/api/school/my-payslips/{mineId}.pdf", Ct)).StatusCode);
        await ProblemAsync(await s.Teacher.GetAsync($"/api/school/my-payslips/{theirsId}.pdf", Ct), HttpStatusCode.NotFound);
        Assert.DoesNotContain("11500000", await (await s.Other.GetAsync("/api/school/my-payslips", Ct)).Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Payroll_is_for_the_proprietor_and_the_bursar_only()
    {
        var s = await SetupAsync("Payroll Access School");
        await Json(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(10_000_000, 0, 0), Ct));
        foreach (var other in new[] { s.Admin, s.Teacher })
        {
            await ProblemAsync(await other.GetAsync("/api/school/payroll/salaries", Ct), HttpStatusCode.Forbidden);
            await ProblemAsync(await other.GetAsync("/api/school/payroll/runs", Ct), HttpStatusCode.Forbidden);
            await ProblemAsync(await other.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(1, 0, 0), Ct), HttpStatusCode.Forbidden);
        }
        // Another school's bursar sees nothing of this one.
        var o = await SetupAsync("Payroll Other School");
        await ProblemAsync(await o.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(1, 0, 0), Ct), HttpStatusCode.NotFound);
        Assert.DoesNotContain(s.TeacherStaffId.ToString(), await (await o.Bursar.GetAsync("/api/school/payroll/salaries", Ct)).Content.ReadAsStringAsync(Ct));
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        var run = await Json(await s.Bursar.PostAsJsonAsync("/api/school/payroll/runs", new { year = today.Year, month = today.Month }, Ct));
        await ProblemAsync(await o.Bursar.GetAsync($"/api/school/payroll/runs/{run.GetProperty("id").GetGuid()}", Ct), HttpStatusCode.NotFound);
        // A month too far ahead is refused.
        var ahead = today.AddMonths(3);
        await ProblemAsync(await s.Bursar.PostAsJsonAsync("/api/school/payroll/runs", new { year = ahead.Year, month = ahead.Month }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Every_bank_schedule_cell_is_quoted_and_formula_safe_including_tab_and_carriage_return()
    {
        var s = await SetupAsync("Payroll Csv School");
        await Json(await s.Bursar.PutAsJsonAsync($"/api/school/payroll/salaries/{s.TeacherStaffId}", Pay(10_000_000, 0, 0), Ct));
        var last = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)).AddMonths(-1);
        var runId = (await Json(await s.Bursar.PostAsJsonAsync("/api/school/payroll/runs", new { year = last.Year, month = last.Month }, Ct))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await s.Bursar.PostAsync($"/api/school/payroll/runs/{runId}/finalise", null, Ct)).StatusCode);
        // Values that reached a payslip some other way (an older save, an import): a leading tab or carriage return starts a formula too.
        await api.WithDbAsync(db => db.Payslips.IgnoreQueryFilters().Where(p => p.RunId == runId).ExecuteUpdateAsync(u => u
            .SetProperty(p => p.AccountName, "\t=HYPERLINK(1)")
            .SetProperty(p => p.BankName, "\r+SUM(1)"), Ct));

        var text = await (await s.Bursar.GetAsync($"/api/school/payroll/runs/{runId}/bank-schedule.csv", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"'\t=HYPERLINK(1)\"", text);
        Assert.Contains("\"'\r+SUM(1)\"", text);
        Assert.Contains("\"100000.00\"", text); // every cell, the amount too, goes through the shared cell writer
    }
}
