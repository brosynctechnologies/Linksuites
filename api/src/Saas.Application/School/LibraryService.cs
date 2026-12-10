using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.School;

public sealed record LibraryBookDto(Guid Id, string Title, string? Author, string? Isbn, string? Category, int Copies, int Available, int OnLoan);
/// <summary>One copy. <c>LoanId</c>, <c>Borrower</c> and <c>DueOn</c> describe its open loan, when it is out.</summary>
public sealed record LibraryCopyDto(Guid Id, string? AccessionNo, bool Withdrawn, Guid? LoanId, string? Borrower, DateOnly? DueOn);
public sealed record LibraryBookDetailDto(Guid Id, string Title, string? Author, string? Isbn, string? Category, IReadOnlyList<LibraryCopyDto> Copies);
/// <summary>A new book gets <c>Copies</c> unnumbered copies, or one copy per accession number given.</summary>
public sealed record SaveLibraryBookRequest(string? Title, string? Author, string? Isbn, string? Category, int? Copies, IReadOnlyList<string>? AccessionNos);
public sealed record AddLibraryCopyRequest(string? AccessionNo);
public sealed record SaveLibraryCopyRequest(string? AccessionNo, bool Withdrawn);
/// <summary>Exactly one of <c>StudentId</c> and <c>StaffId</c>. <c>DueOn</c> defaults to 14 days from today.</summary>
public sealed record LendRequest(Guid CopyId, Guid? StudentId, Guid? StaffId, DateOnly? DueOn);
/// <summary>An optional fine in kobo (students only) charged when the book comes back.</summary>
public sealed record ReturnLoanRequest(long? FineMinor, string? FineNote);
/// <summary>A fine in kobo on a student's loan; 0 removes it.</summary>
public sealed record LibraryFineRequest(long FineMinor, string? Note);
public sealed record LibraryLoanDto(
    Guid Id, Guid CopyId, Guid BookId, string Title, string? AccessionNo, LibraryBorrowerKind BorrowerKind, Guid? StudentId, Guid? StaffId,
    string Borrower, string? ClassName, DateOnly LoanedOn, DateOnly DueOn, DateOnly? ReturnedOn, int DaysOverdue, long? FineMinor, string? FineNote, int Reminders);
public sealed record LibraryBorrowerDto(LibraryBorrowerKind Kind, Guid Id, string Name, string Detail);
/// <summary>A child's loan as the parent portal shows it.</summary>
public sealed record ChildLibraryLoanDto(string Title, string? Author, DateOnly LoanedOn, DateOnly DueOn, DateOnly? ReturnedOn, int DaysOverdue, long? FineMinor, string? FineNote);

/// <summary>
/// The school library: a catalogue of books and their copies (accession numbers optional, no barcode hardware), loans to students or
/// staff with due dates, returns, overdue reminders to a student's parents (email and in-app) and optional fines, which go on the
/// student's invoice under the SchoolLink-managed "Library fines" item. The librarian (a duty leadership gives a member) and leadership
/// use it; everyone else is refused before anything is looked up. Parents see their own child's loans.
/// </summary>
public sealed class LibraryService(
    IAppDbContext db, ITenantContext tenant, ICurrentUser user, SchoolAccess access, ParentAccess parents, FeeService fees,
    NotificationQueue notifications, SchoolFeed feed, AppUrls urls, IDbErrors dbErrors, TimeProvider clock)
{
    public const int DefaultLoanDays = 14;
    public const int MaxCopiesAtOnce = 100;
    public const int MaxReminders = 6;
    public const long MaxFineMinor = 100_000_000; // ₦1,000,000
    public const string NotLibrarian = "Only the librarian or the principal can use the library.";
    public const string CopyOut = "This copy is already on loan. Return it first.";
    private Guid TenantId => tenant.TenantId ?? throw new ForbiddenException();
    private DateOnly Today => SchoolCalendar.Today(clock.GetUtcNow());

    private async Task RequireLibrarianAsync(CancellationToken ct)
    {
        if (!await access.IsLibrarianAsync(ct)) throw new ForbiddenException(NotLibrarian);
    }

    // ---------- Catalogue ----------

    public async Task<IReadOnlyList<LibraryBookDto>> ListBooksAsync(string? q, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var books = db.LibraryBooks.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = LikePattern.Contains(q.Trim().ToLower());
            const string esc = LikePattern.Escape;
            books = books.Where(b => EF.Functions.Like(b.Title.ToLower(), term, esc) || (b.Author != null && EF.Functions.Like(b.Author.ToLower(), term, esc))
                || (b.Isbn != null && EF.Functions.Like(b.Isbn.ToLower(), term, esc))
                || db.LibraryCopies.Any(c => c.BookId == b.Id && c.AccessionNo != null && EF.Functions.Like(c.AccessionNo.ToLower(), term, esc)));
        }
        return await books.OrderBy(b => b.Title).Take(500).Select(b => new LibraryBookDto(b.Id, b.Title, b.Author, b.Isbn, b.Category,
            db.LibraryCopies.Count(c => c.BookId == b.Id && !c.Withdrawn),
            db.LibraryCopies.Count(c => c.BookId == b.Id && !c.Withdrawn && !db.LibraryLoans.Any(l => l.CopyId == c.Id && l.ReturnedOn == null)),
            db.LibraryCopies.Count(c => c.BookId == b.Id && db.LibraryLoans.Any(l => l.CopyId == c.Id && l.ReturnedOn == null)))).ToListAsync(ct);
    }

    public async Task<LibraryBookDetailDto> GetBookAsync(Guid id, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var book = await db.LibraryBooks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Book");
        var copies = await db.LibraryCopies.AsNoTracking().Where(c => c.BookId == id).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var copyIds = copies.Select(c => c.Id).ToList();
        var open = await OpenLoansQuery().Where(l => copyIds.Contains(l.CopyId)).ToListAsync(ct);
        var names = await BorrowerNamesAsync(open, ct);
        return new LibraryBookDetailDto(book.Id, book.Title, book.Author, book.Isbn, book.Category, copies.Select(c =>
        {
            var loan = open.FirstOrDefault(l => l.CopyId == c.Id);
            return new LibraryCopyDto(c.Id, c.AccessionNo, c.Withdrawn, loan?.Id, loan is null ? null : names.GetValueOrDefault(loan.Id), loan?.DueOn);
        }).ToList());
    }

    public async Task<LibraryBookDetailDto> CreateBookAsync(SaveLibraryBookRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var book = new LibraryBook { TenantId = TenantId, Title = "" };
        Apply(book, r);
        var accession = (r.AccessionNos ?? []).Select(CleanAccession).Where(a => a is not null).Select(a => a!).ToList();
        var count = accession.Count > 0 ? accession.Count : r.Copies ?? 1;
        if (count < 1 || count > MaxCopiesAtOnce) throw BadRequestException.Field("copies", $"Add between 1 and {MaxCopiesAtOnce} copies at a time.");
        if (accession.Distinct(StringComparer.OrdinalIgnoreCase).Count() != accession.Count)
            throw BadRequestException.Field("accessionNos", "Each accession number can be used once.");
        await EnsureAccessionFreeAsync(accession, null, ct);
        db.LibraryBooks.Add(book);
        for (var i = 0; i < count; i++)
            db.LibraryCopies.Add(new LibraryCopy { TenantId = TenantId, BookId = book.Id, AccessionNo = accession.Count > 0 ? accession[i] : null });
        await SaveAccessionAsync(ct);
        return await GetBookAsync(book.Id, ct);
    }

    public async Task<LibraryBookDetailDto> UpdateBookAsync(Guid id, SaveLibraryBookRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var book = await db.LibraryBooks.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Book");
        Apply(book, r);
        await db.SaveChangesAsync(ct);
        return await GetBookAsync(id, ct);
    }

    public async Task DeleteBookAsync(Guid id, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var book = await db.LibraryBooks.FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Book");
        if (await db.LibraryLoans.AnyAsync(l => db.LibraryCopies.Any(c => c.Id == l.CopyId && c.BookId == id), ct))
            throw new ConflictException("This book has loans on record, so it can't be deleted. Withdraw its copies instead.", "book_has_loans");
        db.LibraryBooks.Remove(book);
        await db.SaveChangesAsync(ct);
    }

    public async Task<LibraryBookDetailDto> AddCopyAsync(Guid bookId, AddLibraryCopyRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        if (!await db.LibraryBooks.AnyAsync(b => b.Id == bookId, ct)) throw new NotFoundException("Book");
        var accession = CleanAccession(r.AccessionNo);
        await EnsureAccessionFreeAsync(accession is null ? [] : [accession], null, ct);
        db.LibraryCopies.Add(new LibraryCopy { TenantId = TenantId, BookId = bookId, AccessionNo = accession });
        await SaveAccessionAsync(ct);
        return await GetBookAsync(bookId, ct);
    }

    public async Task<LibraryBookDetailDto> UpdateCopyAsync(Guid copyId, SaveLibraryCopyRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var copy = await db.LibraryCopies.FirstOrDefaultAsync(c => c.Id == copyId, ct) ?? throw new NotFoundException("Copy");
        var accession = CleanAccession(r.AccessionNo);
        await EnsureAccessionFreeAsync(accession is null ? [] : [accession], copy.Id, ct);
        if (r.Withdrawn && !copy.Withdrawn && await db.LibraryLoans.AnyAsync(l => l.CopyId == copyId && l.ReturnedOn == null, ct))
            throw new ConflictException("This copy is on loan. Return it before you withdraw it.", "copy_on_loan");
        copy.AccessionNo = accession;
        copy.Withdrawn = r.Withdrawn;
        await SaveAccessionAsync(ct);
        return await GetBookAsync(copy.BookId, ct);
    }

    private static void Apply(LibraryBook book, SaveLibraryBookRequest r)
    {
        var title = Clean(r.Title, 200, "title", "the title");
        book.Title = title ?? throw BadRequestException.Field("title", "Enter the book's title.");
        book.Author = Clean(r.Author, 150, "author", "the author");
        book.Isbn = Clean(r.Isbn, 20, "isbn", "the ISBN");
        book.Category = Clean(r.Category, 60, "category", "the category");
    }

    private static string? Clean(string? value, int max, string field, string label)
    {
        var text = string.Join(' ', (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return null;
        if (text.Length > max) throw BadRequestException.Field(field, $"Use {max} characters or fewer for {label}.");
        return text;
    }

    private static string? CleanAccession(string? value) => Clean(value, 30, "accessionNo", "the accession number");

    private async Task EnsureAccessionFreeAsync(IReadOnlyList<string> numbers, Guid? exceptCopy, CancellationToken ct)
    {
        if (numbers.Count == 0) return;
        var lower = numbers.Select(n => n.ToLower()).ToList();
        if (await db.LibraryCopies.AnyAsync(c => c.Id != exceptCopy && c.AccessionNo != null && lower.Contains(c.AccessionNo.ToLower()), ct))
            throw new ConflictException(AccessionTaken, "duplicate_accession_no");
    }

    private const string AccessionTaken = "Another copy has that accession number. Use a different one.";

    private async Task SaveAccessionAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex)) { throw new ConflictException(AccessionTaken, "duplicate_accession_no"); }
    }

    // ---------- Borrowers ----------

    /// <summary>Active students of the current session and active staff whose name (or admission or staff number) matches; 20 at most.</summary>
    public async Task<IReadOnlyList<LibraryBorrowerDto>> BorrowersAsync(string? q, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var text = (q ?? "").Trim().ToLower();
        if (text.Length < 2) return [];
        var like = LikePattern.Contains(text);
        const string esc = LikePattern.Escape;
        var students = await (from s in db.Students.AsNoTracking()
                              where s.Status == StudentStatus.Active
                              && (EF.Functions.Like((s.FirstName + " " + s.LastName).ToLower(), like, esc) || EF.Functions.Like(s.AdmissionNo.ToLower(), like, esc))
                              let className = db.Enrolments.Where(e => e.StudentId == s.Id && db.AcademicSessions.Any(x => x.Id == e.SessionId && x.IsCurrent))
                                  .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => c.Name).FirstOrDefault()
                              orderby s.LastName, s.FirstName
                              select new { s.Id, s.FirstName, s.MiddleName, s.LastName, s.AdmissionNo, className }).Take(20).ToListAsync(ct);
        var staff = await (from p in db.StaffProfiles.AsNoTracking()
                           join m in db.Memberships on p.MembershipId equals m.Id
                           join u in db.Users on m.UserId equals u.Id
                           where m.Status == MembershipStatus.Active
                           && (EF.Functions.Like(u.FullName.ToLower(), like, esc) || (p.StaffNo != null && EF.Functions.Like(p.StaffNo.ToLower(), like, esc)))
                           orderby u.FullName
                           select new { p.Id, u.FullName, p.JobTitle }).Take(20).ToListAsync(ct);
        return students.Select(s => new LibraryBorrowerDto(LibraryBorrowerKind.Student, s.Id, ParentAccess.FullName(s.FirstName, s.MiddleName, s.LastName),
                $"{s.AdmissionNo}{(s.className is null ? "" : $", {s.className}")}"))
            .Concat(staff.Select(p => new LibraryBorrowerDto(LibraryBorrowerKind.Staff, p.Id, p.FullName, p.JobTitle)))
            .Take(20).ToList();
    }

    // ---------- Loans ----------

    private IQueryable<LibraryLoan> OpenLoansQuery() => db.LibraryLoans.AsNoTracking().Where(l => l.ReturnedOn == null);

    /// <summary>Open loans (default), only overdue ones, or returned ones; optionally one student's. 300 at most, oldest due first.</summary>
    public async Task<IReadOnlyList<LibraryLoanDto>> ListLoansAsync(string? status, Guid? studentId, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var today = Today;
        var loans = db.LibraryLoans.AsNoTracking();
        loans = (status ?? "open").ToLowerInvariant() switch
        {
            "open" => loans.Where(l => l.ReturnedOn == null),
            "overdue" => loans.Where(l => l.ReturnedOn == null && l.DueOn < today),
            "returned" => loans.Where(l => l.ReturnedOn != null),
            "all" => loans,
            _ => throw BadRequestException.Field("status", "Choose open, overdue, returned or all."),
        };
        if (studentId is { } sid) loans = loans.Where(l => l.StudentId == sid);
        var ordered = status?.ToLowerInvariant() == "returned" ? loans.OrderByDescending(l => l.ReturnedOn).ThenByDescending(l => l.Id) : loans.OrderBy(l => l.DueOn).ThenBy(l => l.Id);
        return await ToDtosAsync(await ordered.Take(300).ToListAsync(ct), ct);
    }

    public async Task<LibraryLoanDto> LendAsync(LendRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var copy = await db.LibraryCopies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == r.CopyId, ct) ?? throw new NotFoundException("Copy");
        if (copy.Withdrawn) throw new ConflictException("This copy has been withdrawn, so it can't be lent.", "copy_withdrawn");
        if ((r.StudentId is null) == (r.StaffId is null)) throw BadRequestException.Field("studentId", "Choose one borrower: a student or a member of staff.");
        if (r.StudentId is { } studentId && !await db.Students.AnyAsync(s => s.Id == studentId && s.Status == StudentStatus.Active, ct))
            throw BadRequestException.Field("studentId", "Choose an active student of this school.");
        if (r.StaffId is { } staffId)
            await StaffService.EnsureStaffAsync(db, staffId, ct);
        var today = Today;
        var due = r.DueOn ?? today.AddDays(DefaultLoanDays);
        if (due < today) throw BadRequestException.Field("dueOn", "The due date can't be in the past.");
        if (due > today.AddDays(366)) throw BadRequestException.Field("dueOn", "Choose a due date within a year.");
        if (await db.LibraryLoans.AnyAsync(l => l.CopyId == copy.Id && l.ReturnedOn == null, ct)) throw new ConflictException(CopyOut, "copy_on_loan");

        var loan = new LibraryLoan
        {
            TenantId = TenantId, CopyId = copy.Id, BorrowerKind = r.StudentId is not null ? LibraryBorrowerKind.Student : LibraryBorrowerKind.Staff,
            StudentId = r.StudentId, StaffId = r.StaffId, LoanedOn = today, DueOn = due, LentByUserId = user.UserId,
        };
        db.LibraryLoans.Add(loan);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (dbErrors.IsUniqueViolation(ex))
        {
            // Another librarian lent the same copy a moment ago (one open loan per copy).
            db.ChangeTracker.Clear();
            throw new ConflictException(CopyOut, "copy_on_loan");
        }
        return (await ToDtosAsync([loan], ct))[0];
    }

    /// <summary>
    /// Marks the loan returned today, with its fine if one is given. Returning twice is refused (a conditional update, so two clicks can't
    /// both count). The fine's preconditions (a student's loan, a current term) are checked first, and the return and the fine are saved in
    /// one transaction, so a return is never kept without the fine the librarian entered.
    /// </summary>
    public async Task<LibraryLoanDto> ReturnAsync(Guid loanId, ReturnLoanRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        var loan = await db.LibraryLoans.AsNoTracking().FirstOrDefaultAsync(l => l.Id == loanId, ct) ?? throw new NotFoundException("Loan");
        if (r.FineMinor is > 0 && loan.StudentId is null) throw BadRequestException.Field("fineMinor", "Fines are for students' loans only.");
        if (r.FineMinor is < 0 or > MaxFineMinor) throw BadRequestException.Field("fineMinor", "Enter a fine from 0 up to ₦1,000,000, in kobo.");
        var note = Clean(r.FineNote, 200, "fineNote", "the note");
        var fined = r.FineMinor is > 0;
        if (fined && loan.FineTermId is null && !await db.Terms.AnyAsync(t => t.IsCurrent, ct)) throw NoCurrentTerm();
        var today = Today;
        var userId = user.UserId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.LibraryLoans.Where(l => l.Id == loanId && l.ReturnedOn == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ReturnedOn, today).SetProperty(l => l.ReturnedByUserId, userId), ct);
        if (claimed == 0) throw new ConflictException("This loan has already been returned.", "loan_returned");
        var tracked = await db.LibraryLoans.FirstAsync(l => l.Id == loanId, ct);
        if (fined) await ApplyFineAsync(tracked, r.FineMinor!.Value, note, ct); // throws (and rolls the return back) if it can't be charged
        await tx.CommitAsync(ct);
        return (await ToDtosAsync([tracked], ct))[0];
    }

    /// <summary>
    /// Charges (or changes, or with 0 removes) a fine on a student's loan. It goes on the student's invoice for the current term (the term it
    /// was first charged in, on a change) under "Library fines", straight away when that invoice exists, else when invoices are generated.
    /// </summary>
    public async Task<LibraryLoanDto> SetFineAsync(Guid loanId, LibraryFineRequest r, CancellationToken ct)
    {
        await RequireLibrarianAsync(ct);
        if (r.FineMinor < 0 || r.FineMinor > MaxFineMinor) throw BadRequestException.Field("fineMinor", "Enter a fine from 0 up to ₦1,000,000, in kobo.");
        var note = Clean(r.Note, 200, "note", "the note");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var loan = await db.LibraryLoans.FirstOrDefaultAsync(l => l.Id == loanId, ct) ?? throw new NotFoundException("Loan");
        await ApplyFineAsync(loan, r.FineMinor, note, ct);
        await tx.CommitAsync(ct);
        return (await ToDtosAsync([loan], ct))[0];
    }

    /// <summary>Sets the fine on a tracked loan and syncs the student's invoice, inside the caller's transaction.</summary>
    private async Task ApplyFineAsync(LibraryLoan loan, long fineMinor, string? note, CancellationToken ct)
    {
        if (loan.StudentId is not { } studentId) throw BadRequestException.Field("fineMinor", "Fines are for students' loans only.");
        var termId = loan.FineTermId ?? await db.Terms.Where(t => t.IsCurrent).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) ?? throw NoCurrentTerm();
        loan.FineMinor = fineMinor == 0 ? null : fineMinor;
        loan.FineNote = fineMinor == 0 ? null : note;
        loan.FineTermId = fineMinor == 0 ? null : termId;
        await db.SaveChangesAsync(ct);
        await fees.SyncExtrasAsync(studentId, termId, ct);
    }

    private static BadRequestException NoCurrentTerm() =>
        BadRequestException.Field("fineMinor", "Set a current term first, so the fine has an invoice to go on.");

    // ---------- Parents ----------

    /// <summary>The child's open loans and the last 30 returned ones. 404 for a child the parent isn't linked to.</summary>
    public async Task<IReadOnlyList<ChildLibraryLoanDto>> ForChildAsync(Guid studentId, CancellationToken ct)
    {
        await parents.RequireChildAsync(studentId, ct);
        var today = Today;
        var rows = await (from l in db.LibraryLoans.AsNoTracking()
                          where l.StudentId == studentId
                          join c in db.LibraryCopies on l.CopyId equals c.Id
                          join b in db.LibraryBooks on c.BookId equals b.Id
                          orderby l.ReturnedOn == null descending, l.LoanedOn descending, l.Id descending
                          select new { l, b.Title, b.Author }).Take(60).ToListAsync(ct);
        var open = rows.Where(x => x.l.ReturnedOn == null);
        var returned = rows.Where(x => x.l.ReturnedOn != null).Take(30);
        return open.Concat(returned).Select(x => new ChildLibraryLoanDto(x.Title, x.Author, x.l.LoanedOn, x.l.DueOn, x.l.ReturnedOn,
            DaysOverdue(x.l, today), x.l.FineMinor, x.l.FineNote)).ToList();
    }

    // ---------- Overdue reminders ----------

    /// <summary>
    /// Reminds the parents of students with overdue books (open loans due before today): one email to the primary guardian with an email
    /// and an in-app notice to every linked parent account, per student, listing the overdue titles. A loan is reminded at most every
    /// <c>ReminderEveryDays</c> (the school's fee reminder setting) and at most <see cref="MaxReminders"/> times. Each loan is claimed with a
    /// conditional update first, so two runs on the same day can't both send. Returns how many students' parents were reminded.
    /// </summary>
    public async Task<int> SendOverdueRemindersAsync(DateOnly today, CancellationToken ct)
    {
        var profile = await db.SchoolProfiles.AsNoTracking().FirstOrDefaultAsync(ct);
        if (profile is null) return 0;
        var every = Math.Max(1, profile.ReminderEveryDays);
        var cutoff = today.AddDays(-every);
        var due = await (from l in db.LibraryLoans.AsNoTracking()
                         where l.ReturnedOn == null && l.StudentId != null && l.DueOn < today && l.Reminders < MaxReminders
                               && (l.LastReminderOn == null || l.LastReminderOn <= cutoff)
                         join s in db.Students on l.StudentId equals s.Id
                         where s.Status == StudentStatus.Active
                         join c in db.LibraryCopies on l.CopyId equals c.Id
                         join b in db.LibraryBooks on c.BookId equals b.Id
                         select new { l.Id, l.LastReminderOn, l.DueOn, StudentId = s.Id, s.FirstName, s.MiddleName, s.LastName, b.Title }).ToListAsync(ct);
        var sent = 0;
        foreach (var student in due.GroupBy(d => d.StudentId))
        {
            var claimed = new List<(string Title, DateOnly DueOn)>();
            foreach (var loan in student)
            {
                var last = loan.LastReminderOn;
                var n = await db.LibraryLoans.Where(l => l.Id == loan.Id && l.ReturnedOn == null && l.LastReminderOn == last)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastReminderOn, today).SetProperty(l => l.Reminders, l => l.Reminders + 1), ct);
                if (n == 1) claimed.Add((loan.Title, loan.DueOn));
            }
            if (claimed.Count == 0) continue;
            var first = student.First();
            var child = ParentAccess.FullName(first.FirstName, first.MiddleName, first.LastName);
            var books = string.Join("; ", claimed.Select(c => $"{c.Title} (due {c.DueOn.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)})"));
            var guardian = await (from link in db.StudentGuardians
                                  join g in db.Guardians on link.GuardianId equals g.Id
                                  where link.StudentId == student.Key && g.Email != null
                                  orderby link.IsPrimary descending, link.CreatedAt
                                  select new { g.FullName, g.Email }).FirstOrDefaultAsync(ct);
            if (guardian is not null)
                notifications.Email(guardian.Email!, "school.library_overdue", new()
                {
                    ["school"] = profile.Name,
                    ["guardian"] = guardian.FullName,
                    ["child"] = child,
                    ["books"] = books,
                    ["link"] = $"{urls.Web(Products.School)}/parent/library?child={student.Key}",
                }, TenantId);
            feed.Notify(await feed.GuardianUsersAsync(student.Key, ct), "school.library_overdue", $"{child} has an overdue library book",
                $"Please return: {books}.", SchoolFeed.ParentLink("library", student.Key));
            await db.SaveChangesAsync(ct);
            sent++;
        }
        return sent;
    }

    // ---------- Shared ----------

    private static int DaysOverdue(LibraryLoan l, DateOnly today) =>
        Math.Max(0, (l.ReturnedOn ?? today).DayNumber - l.DueOn.DayNumber);

    private async Task<Dictionary<Guid, string>> BorrowerNamesAsync(IReadOnlyList<LibraryLoan> loans, CancellationToken ct)
    {
        var studentIds = loans.Where(l => l.StudentId is not null).Select(l => l.StudentId!.Value).Distinct().ToList();
        var staffIds = loans.Where(l => l.StaffId is not null).Select(l => l.StaffId!.Value).Distinct().ToList();
        var students = await db.Students.AsNoTracking().Where(s => studentIds.Contains(s.Id))
            .Select(s => new { s.Id, s.FirstName, s.MiddleName, s.LastName }).ToDictionaryAsync(s => s.Id, s => ParentAccess.FullName(s.FirstName, s.MiddleName, s.LastName), ct);
        var staff = await (from p in db.StaffProfiles.AsNoTracking()
                           where staffIds.Contains(p.Id)
                           join u in db.Users on p.UserId equals u.Id
                           select new { p.Id, u.FullName }).ToDictionaryAsync(x => x.Id, x => x.FullName, ct);
        return loans.ToDictionary(l => l.Id, l => l.StudentId is { } s ? students.GetValueOrDefault(s, "Student") : staff.GetValueOrDefault(l.StaffId!.Value, "Staff member"));
    }

    private async Task<List<LibraryLoanDto>> ToDtosAsync(IReadOnlyList<LibraryLoan> loans, CancellationToken ct)
    {
        var copyIds = loans.Select(l => l.CopyId).Distinct().ToList();
        var copies = await (from c in db.LibraryCopies.AsNoTracking()
                            where copyIds.Contains(c.Id)
                            join b in db.LibraryBooks on c.BookId equals b.Id
                            select new { c.Id, c.BookId, c.AccessionNo, b.Title }).ToDictionaryAsync(x => x.Id, ct);
        var names = await BorrowerNamesAsync(loans, ct);
        var studentIds = loans.Where(l => l.StudentId is not null).Select(l => l.StudentId!.Value).Distinct().ToList();
        var classes = (await db.Enrolments.AsNoTracking()
                .Where(e => studentIds.Contains(e.StudentId) && db.AcademicSessions.Any(s => s.Id == e.SessionId && s.IsCurrent))
                .Join(db.SchoolClasses, e => e.ClassId, c => c.Id, (e, c) => new { e.StudentId, c.Name }).ToListAsync(ct))
            .GroupBy(x => x.StudentId).ToDictionary(g => g.Key, g => g.First().Name);
        var today = Today;
        return loans.Select(l =>
        {
            var copy = copies[l.CopyId];
            return new LibraryLoanDto(l.Id, l.CopyId, copy.BookId, copy.Title, copy.AccessionNo, l.BorrowerKind, l.StudentId, l.StaffId, names[l.Id],
                l.StudentId is { } s ? classes.GetValueOrDefault(s) : null, l.LoanedOn, l.DueOn, l.ReturnedOn, DaysOverdue(l, today), l.FineMinor, l.FineNote, l.Reminders);
        }).ToList();
    }
}
