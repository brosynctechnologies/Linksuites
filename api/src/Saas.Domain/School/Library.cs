using Saas.Domain.Common;

namespace Saas.Domain.School;

/// <summary>A title in the school library's catalogue. Its copies are the things lent out.</summary>
[Audited]
public class LibraryBook : TenantEntity
{
    public required string Title { get; set; }
    public string? Author { get; set; }
    public string? Isbn { get; set; }
    public string? Category { get; set; }
}

/// <summary>
/// One physical copy of a book. <see cref="AccessionNo"/> is optional (no barcode hardware needed) and unique in the school when given.
/// A withdrawn copy (lost, damaged, given away) stays listed for its loan history but can't be lent.
/// </summary>
[Audited]
public class LibraryCopy : TenantEntity
{
    public Guid BookId { get; set; }
    public string? AccessionNo { get; set; }
    public bool Withdrawn { get; set; }
}

/// <summary>Who has a loan: a student of the school, or a member of staff.</summary>
public enum LibraryBorrowerKind { Student, Staff }

/// <summary>
/// One copy lent to one borrower. A copy has at most one open loan (<see cref="ReturnedOn"/> null), enforced by a partial unique index, so
/// two librarians lending the same copy at once can't both succeed. Overdue reminders go to a student's parents at most every
/// <c>ReminderEveryDays</c>. A fine (students only) is charged on the student's invoice for <see cref="FineTermId"/>.
/// </summary>
[Audited]
public class LibraryLoan : TenantEntity
{
    public Guid CopyId { get; set; }
    public LibraryBorrowerKind BorrowerKind { get; set; }
    public Guid? StudentId { get; set; }
    public Guid? StaffId { get; set; }
    public DateOnly LoanedOn { get; set; }
    public DateOnly DueOn { get; set; }
    public DateOnly? ReturnedOn { get; set; }
    public Guid? LentByUserId { get; set; }
    public Guid? ReturnedByUserId { get; set; }
    /// <summary>The school day (Africa/Lagos) the last overdue reminder went to the parents.</summary>
    public DateOnly? LastReminderOn { get; set; }
    public int Reminders { get; set; }
    /// <summary>A fine in kobo, or null for none. Students only.</summary>
    public long? FineMinor { get; set; }
    public string? FineNote { get; set; }
    /// <summary>The term whose invoice carries the fine (the current term when it was charged).</summary>
    public Guid? FineTermId { get; set; }
}
