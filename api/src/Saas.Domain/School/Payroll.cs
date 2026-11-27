using Saas.Domain.Common;

namespace Saas.Domain.School;

/// <summary>
/// One staff member's pay: basic plus named allowances minus named deductions (kobo, monthly), and the bank account for the schedule.
/// Seen only by the proprietor and the bursar. Not audited: the audit log is read by more people than payroll is.
/// </summary>
public class StaffSalary : TenantEntity
{
    public Guid StaffId { get; set; }
    public long BasicMinor { get; set; }
    /// <summary>JSON: [{ "name", "amountMinor" }].</summary>
    public string AllowancesJson { get; set; } = "[]";
    /// <summary>JSON: [{ "name", "amountMinor" }].</summary>
    public string DeductionsJson { get; set; } = "[]";
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? AccountName { get; set; }
}

public enum PayrollRunStatus { Draft, Finalised }

/// <summary>
/// A month's payroll. A draft is built from the salaries and can be rebuilt or deleted; once finalised it never changes, and its gross
/// total is recorded as a school expense (category "Payroll") so the finance reports include it. One run per month.
/// </summary>
public class PayrollRun : TenantEntity
{
    public int Year { get; set; }
    public int Month { get; set; }
    public PayrollRunStatus Status { get; set; }
    public DateTimeOffset? FinalisedAt { get; set; }
    public Guid? FinalisedByUserId { get; set; }
    public Guid? ExpenseId { get; set; }
}

/// <summary>One staff member's pay for one run, copied from the salary when the run was built (names and bank too), so later salary
/// changes never change a payslip.</summary>
public class Payslip : TenantEntity
{
    public Guid RunId { get; set; }
    public Guid StaffId { get; set; }
    public required string Name { get; set; }
    public required string JobTitle { get; set; }
    public string? StaffNo { get; set; }
    public long BasicMinor { get; set; }
    public string AllowancesJson { get; set; } = "[]";
    public string DeductionsJson { get; set; } = "[]";
    public long GrossMinor { get; set; }
    public long DeductionsMinor { get; set; }
    public long NetMinor { get; set; }
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? AccountName { get; set; }
}
