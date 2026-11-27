using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.School;
using Saas.Domain.Core;
using static Saas.IntegrationTests.SchoolOpsKit;

namespace Saas.IntegrationTests;

/// <summary>
/// The library (wave 4, 4b item 3): a catalogue of books and copies (accession numbers optional), loans to students or staff with due
/// dates, returns, overdue reminders to parents (email and in-app), optional fines on the student's invoice, and the librarian duty.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolLibraryTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);
    private readonly SchoolOpsKit ops = new(api);

    private sealed record Setup(SchoolKit.School School, Guid ClassId, Guid StudentId, HttpClient Parent, Guid ParentUserId, string GuardianEmail, HttpClient Librarian, Guid LibrarianStaffId);

    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync($"{name} {Guid.NewGuid().ToString("N")[..6]}");
        var classId = await kit.ClassAsync(school);
        var studentId = await kit.StudentAsync(school, classId, "Ada");
        var email = $"ada-parent-{Guid.NewGuid():N}@example.com";
        var guardianId = await kit.GuardianAsync(school, studentId, "Ngozi Obi", "08031234567", email);
        var (parent, parentUserId) = await kit.ParentAsync(school, guardianId);
        var (librarian, _, staffId) = await ops.StaffWithDutiesAsync(kit, school, MemberRole.Staff, "Librarian", librarian: true);
        return new Setup(school, classId, studentId, parent, parentUserId, email, librarian, staffId);
    }

    private static async Task<JsonElement> BookAsync(HttpClient client, string title, params string[] accession) =>
        await Json(await client.PostAsJsonAsync("/api/school/library/books",
            new { title, author = "Chinua Achebe", isbn = "9780385474542", category = "Fiction", copies = accession.Length == 0 ? 2 : (int?)null, accessionNos = accession }, Ct));

    private static Guid CopyId(JsonElement book, int i = 0) => book.GetProperty("copies")[i].GetProperty("id").GetGuid();

    [Fact]
    public async Task Only_the_librarian_or_leadership_runs_the_library()
    {
        var s = await SetupAsync("Library Duty School");
        var (teacher, _) = await kit.StaffAsync(s.School, MemberRole.Staff, "Teacher");
        var (bursar, _) = await kit.StaffAsync(s.School, MemberRole.Accountant, "Bursar");
        var book = await BookAsync(s.Librarian, "Things Fall Apart", "ACC-001", "ACC-002");
        Assert.Equal(2, book.GetProperty("copies").GetArrayLength());

        // A teacher or the bursar without the duty is refused before anything is looked up, even for a real book.
        foreach (var other in new[] { teacher, bursar })
        {
            await ProblemAsync(await other.GetAsync("/api/school/library/books", Ct), HttpStatusCode.Forbidden);
            await ProblemAsync(await other.GetAsync($"/api/school/library/books/{book.GetProperty("id").GetGuid()}", Ct), HttpStatusCode.Forbidden);
            await ProblemAsync(await other.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct), HttpStatusCode.Forbidden);
        }
        // Leadership always can; staff/me tells the app the duty.
        Assert.Equal(HttpStatusCode.OK, (await s.School.Owner.GetAsync("/api/school/library/books", Ct)).StatusCode);
        Assert.True((await Json(await s.Librarian.GetAsync("/api/school/staff/me", Ct))).GetProperty("isLibrarian").GetBoolean());
        Assert.False((await Json(await teacher.GetAsync("/api/school/staff/me", Ct))).GetProperty("isLibrarian").GetBoolean());

        // Only leadership gives duties.
        var membership = await api.WithDbAsync(db => db.StaffProfiles.IgnoreQueryFilters().Where(p => p.Id == s.LibrarianStaffId).Select(p => p.MembershipId).FirstAsync(Ct));
        await ProblemAsync(await s.Librarian.PutAsJsonAsync($"/api/school/staff/{membership}/duties", new { isLibrarian = false, isHouseMaster = true }, Ct), HttpStatusCode.Forbidden);
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/staff/{membership}/duties", new { isLibrarian = false, isHouseMaster = false }, Ct));
        await ProblemAsync(await s.Librarian.GetAsync("/api/school/library/books", Ct), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Catalogue_keeps_accession_numbers_unique_and_withdrawn_copies_out_of_loans()
    {
        var s = await SetupAsync("Library Catalogue School");
        var book = await BookAsync(s.Librarian, "Arrow of God", "LIB-10");
        await ProblemAsync(await s.Librarian.PostAsJsonAsync($"/api/school/library/books/{book.GetProperty("id").GetGuid()}/copies", new { accessionNo = "lib-10" }, Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/books", new { title = "Dup", accessionNos = new[] { "X1", "x1" } }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/books", new { title = " " }, Ct), HttpStatusCode.BadRequest);
        var withCopy = await Json(await s.Librarian.PostAsJsonAsync($"/api/school/library/books/{book.GetProperty("id").GetGuid()}/copies", new { accessionNo = (string?)null }, Ct));
        Assert.Equal(2, withCopy.GetProperty("copies").GetArrayLength());

        // Search by title or accession number.
        var found = await Json(await s.Librarian.GetAsync("/api/school/library/books?q=lib-10", Ct));
        var row = Assert.Single(found.EnumerateArray());
        Assert.Equal(2, row.GetProperty("copies").GetInt32());
        Assert.Equal(2, row.GetProperty("available").GetInt32());

        // A withdrawn copy can't be lent; a copy on loan can't be withdrawn.
        var first = CopyId(withCopy);
        var second = CopyId(withCopy, 1);
        await Json(await s.Librarian.PutAsJsonAsync($"/api/school/library/copies/{first}", new { accessionNo = "LIB-10", withdrawn = true }, Ct));
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = first, studentId = s.StudentId }, Ct), HttpStatusCode.Conflict);
        await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = second, staffId = s.LibrarianStaffId }, Ct));
        await ProblemAsync(await s.Librarian.PutAsJsonAsync($"/api/school/library/copies/{second}", new { accessionNo = (string?)null, withdrawn = true }, Ct), HttpStatusCode.Conflict);
        // A book with loans on record can't be deleted.
        await ProblemAsync(await s.Librarian.DeleteAsync($"/api/school/library/books/{book.GetProperty("id").GetGuid()}", Ct), HttpStatusCode.Conflict);
        var spare = await BookAsync(s.Librarian, "Spare");
        Assert.Equal(HttpStatusCode.NoContent, (await s.Librarian.DeleteAsync($"/api/school/library/books/{spare.GetProperty("id").GetGuid()}", Ct)).StatusCode);

        // Borrower search finds students and staff for a librarian who teaches no class.
        var borrowers = await Json(await s.Librarian.GetAsync("/api/school/library/borrowers?q=ada", Ct));
        Assert.Contains(borrowers.EnumerateArray(), b => b.GetProperty("kind").GetString() == "Student" && b.GetProperty("id").GetGuid() == s.StudentId);
    }

    [Fact]
    public async Task Loans_returns_and_fines_go_on_the_students_invoice()
    {
        var s = await SetupAsync("Library Fine School");
        await ops.TuitionAsync(s.School, s.ClassId);
        await ops.GenerateAsync(s.School);
        var book = await BookAsync(s.Librarian, "No Longer at Ease");
        var loan = await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct));
        Assert.Equal("Student", loan.GetProperty("borrowerKind").GetString());
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)).AddDays(LibraryService.DefaultLoanDays), DateOnly.Parse(loan.GetProperty("dueOn").GetString()!));
        // The same copy can't go out twice; a past due date is refused; one borrower only.
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), staffId = s.LibrarianStaffId }, Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book, 1), studentId = s.StudentId, dueOn = "2020-01-01" }, Ct), HttpStatusCode.BadRequest);
        await ProblemAsync(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book, 1), studentId = s.StudentId, staffId = s.LibrarianStaffId }, Ct), HttpStatusCode.BadRequest);

        var loanId = loan.GetProperty("id").GetGuid();
        var returned = await Json(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { fineMinor = 50_000L, fineNote = "Torn cover" }, Ct));
        Assert.NotEqual(JsonValueKind.Null, returned.GetProperty("returnedOn").ValueKind);
        Assert.Equal(50_000L, returned.GetProperty("fineMinor").GetInt64());
        await ProblemAsync(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { }, Ct), HttpStatusCode.Conflict);

        var invoice = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.Contains(("Library fine: No Longer at Ease", 50_000L), Lines(invoice));
        Assert.Equal(Tuition + 50_000L, invoice.GetProperty("total").GetInt64());
        // The managed item is listed with its kind and can't be deleted or put in a structure.
        var item = (await Json(await s.School.Owner.GetAsync("/api/school/fee-items", Ct))).EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "LibraryFine");
        await ProblemAsync(await s.School.Owner.DeleteAsync($"/api/school/fee-items/{item.GetProperty("id").GetGuid()}", Ct), HttpStatusCode.Conflict);

        // Generating again keeps the fine; changing it changes the line; 0 removes it.
        await ops.GenerateAsync(s.School);
        Assert.Contains(("Library fine: No Longer at Ease", 50_000L), Lines((await ops.InvoiceAsync(s.School, s.StudentId))!.Value));
        await Json(await s.Librarian.PutAsJsonAsync($"/api/school/library/loans/{loanId}/fine", new { fineMinor = 20_000L, note = "Reduced" }, Ct));
        Assert.Equal(Tuition + 20_000L, (await ops.InvoiceAsync(s.School, s.StudentId))!.Value.GetProperty("total").GetInt64());

        // The parent sees the child's loan and fine.
        var mine = await Json(await s.Parent.GetAsync($"/api/parent/children/{s.StudentId}/library", Ct));
        var seen = Assert.Single(mine.EnumerateArray());
        Assert.Equal("No Longer at Ease", seen.GetProperty("title").GetString());
        Assert.Equal(20_000L, seen.GetProperty("fineMinor").GetInt64());

        await Json(await s.Librarian.PutAsJsonAsync($"/api/school/library/loans/{loanId}/fine", new { fineMinor = 0L }, Ct));
        var cleared = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.DoesNotContain(Lines(cleared), l => l.Description.StartsWith("Library fine"));
        Assert.Equal(Tuition, cleared.GetProperty("total").GetInt64());

        // Staff loans can't be fined.
        var staffLoan = await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book, 1), staffId = s.LibrarianStaffId }, Ct));
        await ProblemAsync(await s.Librarian.PutAsJsonAsync($"/api/school/library/loans/{staffLoan.GetProperty("id").GetGuid()}/fine", new { fineMinor = 100L }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_fine_before_invoices_exist_goes_on_when_they_are_generated()
    {
        var s = await SetupAsync("Library Late Invoice School");
        await ops.TuitionAsync(s.School, s.ClassId);
        var book = await BookAsync(s.Librarian, "Anthills of the Savannah");
        var loan = await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct));
        await Json(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loan.GetProperty("id").GetGuid()}/return", new { fineMinor = 30_000L }, Ct));
        Assert.Null(await ops.InvoiceAsync(s.School, s.StudentId));
        await ops.GenerateAsync(s.School);
        var invoice = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.Equal(Tuition + 30_000L, invoice.GetProperty("total").GetInt64());
        Assert.False(invoice.GetProperty("needsReview").GetBoolean());
    }

    [Fact]
    public async Task A_return_with_a_fine_that_cannot_be_charged_is_refused_whole_and_the_loan_stays_open()
    {
        var s = await SetupAsync("Library No Term School");
        var book = await BookAsync(s.Librarian, "A Man of the People");
        var loanId = (await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct))).GetProperty("id").GetGuid();
        // No current term: the fine has no invoice to go on.
        await api.WithDbAsync(db => db.Terms.IgnoreQueryFilters().Where(t => t.TenantId == s.School.TenantId).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsCurrent, false), Ct));

        await ProblemAsync(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { fineMinor = 25_000L, fineNote = "Lost page" }, Ct), HttpStatusCode.BadRequest);
        var stored = await api.WithDbAsync(db => db.LibraryLoans.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == loanId, Ct));
        Assert.Null(stored.ReturnedOn); // not returned without its fine: the librarian can try again once a term is current
        Assert.Null(stored.FineMinor);

        // A return without a fine still works with no current term.
        var returned = await Json(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { }, Ct));
        Assert.NotEqual(JsonValueKind.Null, returned.GetProperty("returnedOn").ValueKind);
    }

    [Fact]
    public async Task Two_librarians_lending_one_copy_at_once_only_one_wins()
    {
        var s = await SetupAsync("Library Race School");
        var book = await BookAsync(s.Librarian, "A Man of the People");
        var copyId = CopyId(book);
        var students = new List<Guid>();
        for (var i = 0; i < 6; i++) students.Add(await kit.StudentAsync(s.School, s.ClassId, $"Racer{i}"));
        var results = await Task.WhenAll(students.Select(id => s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId, studentId = id }, Ct)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1, await api.WithDbAsync(db => db.LibraryLoans.IgnoreQueryFilters().CountAsync(l => l.CopyId == copyId && l.ReturnedOn == null, Ct)));

        // Returning twice at once: one wins.
        var loanId = await api.WithDbAsync(db => db.LibraryLoans.IgnoreQueryFilters().Where(l => l.CopyId == copyId).Select(l => l.Id).SingleAsync(Ct));
        var returns = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { }, Ct)));
        Assert.Equal(1, returns.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task Overdue_books_remind_the_parents_once_per_period()
    {
        var s = await SetupAsync("Library Reminder School");
        var book = await BookAsync(s.Librarian, "Girls at War");
        var loan = await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct));
        var loanId = loan.GetProperty("id").GetGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        await api.WithDbAsync(db => db.LibraryLoans.IgnoreQueryFilters().Where(l => l.Id == loanId).ExecuteUpdateAsync(x => x.SetProperty(l => l.DueOn, today.AddDays(-3)), Ct));

        Assert.Equal(1, await api.AsTenantAsync<LibraryService, int>(s.School.TenantId, l => l.SendOverdueRemindersAsync(today, Ct)));
        Assert.Equal(0, await api.AsTenantAsync<LibraryService, int>(s.School.TenantId, l => l.SendOverdueRemindersAsync(today, Ct)));
        var emails = await api.WithDbAsync(db => db.Notifications.Where(n => n.TemplateKey == "school.library_overdue" && n.Recipient == s.GuardianEmail).ToListAsync(Ct));
        var email = Assert.Single(emails);
        Assert.Contains("Girls at War", email.Payload["books"]);
        Assert.Single(await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().Where(n => n.UserId == s.ParentUserId && n.Kind == "school.library_overdue").ToListAsync(Ct)));
        var overdue = await Json(await s.Librarian.GetAsync("/api/school/library/loans?status=overdue", Ct));
        Assert.Equal(3, Assert.Single(overdue.EnumerateArray()).GetProperty("daysOverdue").GetInt32());

        // A week later it is reminded again; once returned, never.
        Assert.Equal(1, await api.AsTenantAsync<LibraryService, int>(s.School.TenantId, l => l.SendOverdueRemindersAsync(today.AddDays(7), Ct)));
        await Json(await s.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loanId}/return", new { }, Ct));
        Assert.Equal(0, await api.AsTenantAsync<LibraryService, int>(s.School.TenantId, l => l.SendOverdueRemindersAsync(today.AddDays(14), Ct)));
    }

    [Fact]
    public async Task Library_records_stay_in_their_school_and_family()
    {
        var s = await SetupAsync("Library Iso School A");
        var other = await SetupAsync("Library Iso School B");
        var book = await BookAsync(s.Librarian, "Chike and the River");
        var bookId = book.GetProperty("id").GetGuid();
        var loan = await Json(await s.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book), studentId = s.StudentId }, Ct));

        await ProblemAsync(await other.Librarian.GetAsync($"/api/school/library/books/{bookId}", Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(book, 1), studentId = other.StudentId }, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.Librarian.PostAsJsonAsync($"/api/school/library/loans/{loan.GetProperty("id").GetGuid()}/return", new { }, Ct), HttpStatusCode.NotFound);
        Assert.DoesNotContain(await (await other.Librarian.GetAsync("/api/school/library/books", Ct)).Content.ReadAsStringAsync(Ct), "Chike");
        // Another school's librarian can't lend to this school's student.
        var otherBook = await BookAsync(other.Librarian, "Other");
        await ProblemAsync(await other.Librarian.PostAsJsonAsync("/api/school/library/loans", new { copyId = CopyId(otherBook), studentId = s.StudentId }, Ct), HttpStatusCode.BadRequest);
        // Another family's parent gets 404 for this child.
        await ProblemAsync(await other.Parent.GetAsync($"/api/parent/children/{s.StudentId}/library", Ct), HttpStatusCode.NotFound);
        Assert.Empty((await Json(await other.Parent.GetAsync($"/api/parent/children/{other.StudentId}/library", Ct))).EnumerateArray());
    }
}
