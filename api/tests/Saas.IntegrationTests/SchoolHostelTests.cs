using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using static Saas.IntegrationTests.SchoolOpsKit;

namespace Saas.IntegrationTests;

/// <summary>
/// Hostel (wave 4, 4b item 5): hostels, rooms and beds; a bed per student per term with no double allocation even at once; the hostel
/// fee on the invoice; exeat requests by parents or staff, decided by a house master, with the parents told.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolHostelTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);
    private readonly SchoolOpsKit ops = new(api);
    private const long HostelFee = 15_000_000L;

    private sealed record Setup(SchoolKit.School School, Guid ClassId, Guid StudentId, HttpClient Parent, Guid ParentUserId, string GuardianEmail, Guid HostelId, List<Guid> Beds);

    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync($"{name} {Guid.NewGuid().ToString("N")[..6]}");
        var classId = await kit.ClassAsync(school);
        var studentId = await kit.StudentAsync(school, classId, "Ada");
        var email = $"h-{Guid.NewGuid():N}@example.com";
        var guardianId = await kit.GuardianAsync(school, studentId, "Ngozi Obi", "08031234567", email);
        var (parent, parentUserId) = await kit.ParentAsync(school, guardianId);
        var hostel = await Json(await school.Owner.PostAsJsonAsync("/api/school/hostels", new { name = "Queen Amina House", gender = "Girls", feeMinor = HostelFee }, Ct));
        var hostelId = hostel.GetProperty("id").GetGuid();
        var withRoom = await Json(await school.Owner.PostAsJsonAsync($"/api/school/hostels/{hostelId}/rooms", new { name = "A1", beds = 3 }, Ct));
        var beds = withRoom.GetProperty("rooms")[0].GetProperty("beds").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).ToList();
        return new Setup(school, classId, studentId, parent, parentUserId, email, hostelId, beds);
    }

    private static Task<HttpResponseMessage> AllocateAsync(SchoolKit.School school, Guid bedId, Guid studentId) =>
        school.Owner.PutAsJsonAsync($"/api/school/hostel-beds/{bedId}/allocation", new { studentId }, Ct);

    [Fact]
    public async Task A_bed_holds_one_student_a_term_and_the_fee_follows()
    {
        var s = await SetupAsync("Hostel Fee School");
        await ops.TuitionAsync(s.School, s.ClassId);
        await ops.GenerateAsync(s.School);
        await Json(await AllocateAsync(s.School, s.Beds[0], s.StudentId));
        var invoice = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.Contains(("Hostel: Queen Amina House", HostelFee), Lines(invoice));

        // Another student can't take the bed; moving the student keeps one bed and one charge.
        var tolu = await kit.StudentAsync(s.School, s.ClassId, "Tolu");
        await ProblemAsync(await AllocateAsync(s.School, s.Beds[0], tolu), HttpStatusCode.Conflict);
        await Json(await AllocateAsync(s.School, s.Beds[1], s.StudentId));
        Assert.Equal(1, await api.WithDbAsync(db => db.BedAllocations.IgnoreQueryFilters().CountAsync(a => a.StudentId == s.StudentId, Ct)));
        await ops.GenerateAsync(s.School);
        Assert.Single(Lines((await ops.InvoiceAsync(s.School, s.StudentId))!.Value), l => l.Description.StartsWith("Hostel"));

        // A fee change reaches this term's invoice; freeing the bed takes the charge off.
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/hostels/{s.HostelId}", new { name = "Queen Amina House", gender = "Girls", feeMinor = 20_000_000L }, Ct));
        Assert.Equal(Tuition + 20_000_000L, (await ops.InvoiceAsync(s.School, s.StudentId))!.Value.GetProperty("total").GetInt64());
        Assert.Equal(HttpStatusCode.NoContent, (await s.School.Owner.DeleteAsync($"/api/school/hostel-beds/{s.Beds[1]}/allocation", Ct)).StatusCode);
        Assert.Equal(Tuition, (await ops.InvoiceAsync(s.School, s.StudentId))!.Value.GetProperty("total").GetInt64());
        // A hostel or bed with an allocation (in any term) can't be deleted; an empty bed can.
        await Json(await AllocateAsync(s.School, s.Beds[0], tolu));
        await ProblemAsync(await s.School.Owner.DeleteAsync($"/api/school/hostels/{s.HostelId}", Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.School.Owner.DeleteAsync($"/api/school/hostel-beds/{s.Beds[0]}", Ct), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.NoContent, (await s.School.Owner.DeleteAsync($"/api/school/hostel-beds/{s.Beds[2]}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Allocations_at_once_never_double_book()
    {
        var s = await SetupAsync("Hostel Race School");
        var students = new List<Guid>();
        for (var i = 0; i < 6; i++) students.Add(await kit.StudentAsync(s.School, s.ClassId, $"Boarder{i}"));
        // Six students race for one bed: one wins.
        var results = await Task.WhenAll(students.Select(id => AllocateAsync(s.School, s.Beds[0], id)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        // One student raced into three beds: they end with exactly one.
        var racer = await kit.StudentAsync(s.School, s.ClassId, "Racer");
        await Task.WhenAll(s.Beds.Select(b => AllocateAsync(s.School, b, racer)));
        Assert.Equal(1, await api.WithDbAsync(db => db.BedAllocations.IgnoreQueryFilters().CountAsync(a => a.StudentId == racer, Ct)));
        Assert.Equal(1, await api.WithDbAsync(db => db.BedAllocations.IgnoreQueryFilters().CountAsync(a => a.BedId == s.Beds[0], Ct)));
    }

    [Fact]
    public async Task Exeats_are_decided_by_a_house_master_and_parents_are_told()
    {
        var s = await SetupAsync("Hostel Exeat School");
        var leave = DateTimeOffset.UtcNow.AddDays(2);
        // A day student can't ask.
        await ProblemAsync(await s.Parent.PostAsJsonAsync($"/api/parent/children/{s.StudentId}/exeats", new { leaveAt = leave, returnAt = leave.AddDays(2), reason = "Family wedding" }, Ct), HttpStatusCode.BadRequest);
        await Json(await AllocateAsync(s.School, s.Beds[0], s.StudentId));
        await ProblemAsync(await s.Parent.PostAsJsonAsync($"/api/parent/children/{s.StudentId}/exeats", new { leaveAt = leave, returnAt = leave.AddHours(-1), reason = "Backwards" }, Ct), HttpStatusCode.BadRequest);
        var asked = await Json(await s.Parent.PostAsJsonAsync($"/api/parent/children/{s.StudentId}/exeats", new { leaveAt = leave, returnAt = leave.AddDays(2), reason = "Family wedding" }, Ct));
        Assert.Equal("Pending", asked.GetProperty("status").GetString());
        var exeatId = asked.GetProperty("id").GetGuid();

        // A teacher without the duty and the bursar are refused; a house master decides; deciding twice is 409.
        var (teacher, _) = await kit.StaffAsync(s.School, MemberRole.Staff, "Teacher");
        var (bursar, _) = await kit.StaffAsync(s.School, MemberRole.Accountant, "Bursar");
        foreach (var other in new[] { teacher, bursar })
        {
            await ProblemAsync(await other.GetAsync("/api/school/exeats", Ct), HttpStatusCode.Forbidden);
            await ProblemAsync(await other.PostAsJsonAsync($"/api/school/exeats/{exeatId}/decision", new { approve = true }, Ct), HttpStatusCode.Forbidden);
        }
        var (master, _, _) = await ops.StaffWithDutiesAsync(kit, s.School, MemberRole.Staff, "House master", houseMaster: true);
        var pending = await Json(await master.GetAsync("/api/school/exeats?status=Pending", Ct));
        Assert.Contains(pending.EnumerateArray(), x => x.GetProperty("id").GetGuid() == exeatId);
        await ProblemAsync(await master.PostAsJsonAsync($"/api/school/exeats/{exeatId}/decision", new { approve = false }, Ct), HttpStatusCode.BadRequest); // a decline needs a note
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => master.PostAsJsonAsync($"/api/school/exeats/{exeatId}/decision", new { approve = true, note = "Back by 6pm" }, Ct)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));

        var email = Assert.Single(await api.WithDbAsync(db => db.Notifications.Where(n => n.TemplateKey == "school.exeat_decision" && n.Recipient == s.GuardianEmail).ToListAsync(Ct)));
        Assert.Equal("approved", email.Payload["decision"]);
        Assert.Single(await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().Where(n => n.UserId == s.ParentUserId && n.Kind == "school.exeat_decision").ToListAsync(Ct)));
        var mine = await Json(await s.Parent.GetAsync($"/api/parent/children/{s.StudentId}/hostel", Ct));
        Assert.Equal("Queen Amina House", mine.GetProperty("hostel").GetString());
        Assert.Equal("Approved", mine.GetProperty("exeats")[0].GetProperty("status").GetString());

        // Staff raise one too; the parent withdraws a pending one; a decided one can't be withdrawn.
        var boarders = await Json(await master.GetAsync("/api/school/hostels/boarders?q=ada", Ct));
        Assert.Contains(boarders.EnumerateArray(), b => b.GetProperty("studentId").GetGuid() == s.StudentId);
        var byStaff = await Json(await master.PostAsJsonAsync("/api/school/exeats", new { studentId = s.StudentId, leaveAt = leave.AddDays(7), returnAt = leave.AddDays(8), reason = "Hospital visit" }, Ct));
        Assert.False(byStaff.GetProperty("byParent").GetBoolean());
        await Json(await s.Parent.PostAsync($"/api/parent/children/{s.StudentId}/exeats/{byStaff.GetProperty("id").GetGuid()}/cancel", null, Ct));
        await ProblemAsync(await s.Parent.PostAsync($"/api/parent/children/{s.StudentId}/exeats/{exeatId}/cancel", null, Ct), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Hostel_records_stay_in_their_school_and_family()
    {
        var s = await SetupAsync("Hostel Iso School A");
        var other = await SetupAsync("Hostel Iso School B");
        await Json(await AllocateAsync(s.School, s.Beds[0], s.StudentId));
        var exeat = await Json(await s.Parent.PostAsJsonAsync($"/api/parent/children/{s.StudentId}/exeats",
            new { leaveAt = DateTimeOffset.UtcNow.AddDays(1), returnAt = DateTimeOffset.UtcNow.AddDays(2), reason = "Visit" }, Ct));

        await ProblemAsync(await other.School.Owner.GetAsync($"/api/school/hostels/{s.HostelId}", Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await AllocateAsync(other.School, s.Beds[1], other.StudentId), HttpStatusCode.NotFound);
        await ProblemAsync(await AllocateAsync(other.School, other.Beds[0], s.StudentId), HttpStatusCode.BadRequest);
        await ProblemAsync(await other.School.Owner.PostAsJsonAsync($"/api/school/exeats/{exeat.GetProperty("id").GetGuid()}/decision", new { approve = true }, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.Parent.GetAsync($"/api/parent/children/{s.StudentId}/hostel", Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.Parent.PostAsJsonAsync($"/api/parent/children/{s.StudentId}/exeats",
            new { leaveAt = DateTimeOffset.UtcNow.AddDays(1), returnAt = DateTimeOffset.UtcNow.AddDays(2), reason = "Not mine" }, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.Parent.PostAsync($"/api/parent/children/{other.StudentId}/exeats/{exeat.GetProperty("id").GetGuid()}/cancel", null, Ct), HttpStatusCode.NotFound);
        Assert.DoesNotContain("Visit", await (await other.School.Owner.GetAsync("/api/school/exeats?status=all", Ct)).Content.ReadAsStringAsync(Ct));
    }
}
