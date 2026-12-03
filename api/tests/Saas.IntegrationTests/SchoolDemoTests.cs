using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.IntegrationTests;

/// <summary>The SchoolLink demo seeder: what it makes, its logins, running it again, and removing all demo data.</summary>
[Collection(nameof(DemoCollection))]
public sealed class SchoolDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] AllLevels =
    [
        "Creche", "Nursery 1", "Nursery 2", "Primary 1", "Primary 2", "Primary 3", "Primary 4", "Primary 5", "Primary 6",
        "JSS 1", "JSS 2", "JSS 3", "SSS 1", "SSS 2", "SSS 3",
    ];

    [Fact]
    public async Task School_seed_fills_every_level_and_arm_then_reseeds_and_remove_all_leaves_real_data()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        var real = await new SchoolKit(api).SchoolAsync("Real Demo-Free School");
        var realStudent = await new SchoolKit(api).StudentAsync(real, await new SchoolKit(api).ClassAsync(real), "Ada");

        var watch = Stopwatch.StartNew();
        var (code, text) = await DemoTestKit.CliAsync(api, "seed", "--owner", DemoTestKit.OwnerEmail, "--product", "school");
        output.WriteLine($"school seed: {watch.Elapsed.TotalSeconds:0.0}s\n{text}");
        Assert.Equal(0, code);
        Assert.DoesNotContain("password", text.Replace("no passwords", "").Replace("sets the password", ""), StringComparison.OrdinalIgnoreCase);

        var tenants = await api.WithDbAsync(db => db.Tenants.Where(t => t.IsDemo && t.Product == "school").ToListAsync(Ct));
        Assert.Equal(2, tenants.Count);
        Assert.All(tenants, t => Assert.NotNull(t.DemoSeededAt));
        var main = tenants.Single(t => t.DemoKey == "school:main");
        var branch = tenants.Single(t => t.DemoKey == "school:branch");
        var subs = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).Where(s => s.TenantId == main.Id || s.TenantId == branch.Id).ToListAsync(Ct));
        Assert.All(subs, s => Assert.True(s.Plan!.Code == "premium" && s.CurrentPeriodEnd == null && s.Provider == "comp"));
        var group = await api.WithDbAsync(db => db.BranchGroups.SingleAsync(g => g.HeadTenantId == main.Id, Ct));
        Assert.Equal(ownerId, group.OwnerUserId);

        // About 15 students in each of arms A and B of every level, Creche to SSS 3.
        var perClass = await PerClassAsync(main.Id);
        foreach (var level in AllLevels)
            foreach (var arm in new[] { "A", "B" })
                Assert.Equal(15, perClass.GetValueOrDefault($"{level}{arm}"));
        Assert.Equal(30, perClass.Count);
        Assert.All(await PerClassAsync(branch.Id), c => Assert.Equal(10, c.Value));

        var counts = await CountsAsync(main.Id);
        output.WriteLine(string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.Equal(450, counts["students"]);
        Assert.True(counts["attendance marks"] > 450 * 20);
        Assert.True(counts["subject attendance marks"] > 0);
        Assert.True(counts["published classes"] >= 10 && counts["published classes"] < 30);
        Assert.True(counts["invoices"] == 450 && counts["owing invoices"] >= 50 && counts["paid invoices"] >= 150);
        Assert.True(counts["cbt attempts"] >= 8 && counts["marked theory"] >= 1);
        Assert.True(counts["submissions"] > 0 && counts["lesson plans"] > 0 && counts["timetable"] == 30 * 30);
        Assert.True(counts["overdue loans"] >= 3 && counts["transport riders"] > 0 && counts["boarders"] > 0 && counts["exeats"] == 2);
        Assert.True(counts["finalised payroll runs"] == 1 && counts["payslips"] > 30);
        Assert.True(counts["play rounds"] > 0 && counts["word lists"] > 0 && counts["announcements"] == 4 && counts["messages"] > 0);
        Assert.Equal(1, counts["class devices on nursery"]);
        Assert.True(counts["siblings"] > 0);
        Assert.True(counts["staff"] <= 50, "within the Premium plan's 50 staff logins");

        // Logins: plus-addresses for key roles and a handful of parents; nobody has a password; the rest can never receive mail.
        var userIds = await api.WithDbAsync(async db =>
            (await db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == main.Id || m.TenantId == branch.Id).Select(m => m.UserId).ToListAsync(Ct))
            .Concat(await db.Guardians.IgnoreQueryFilters().Where(g => (g.TenantId == main.Id || g.TenantId == branch.Id) && g.UserId != null).Select(g => g.UserId!.Value).ToListAsync(Ct))
            .Concat(await db.Students.IgnoreQueryFilters().Where(s => s.TenantId == main.Id && s.UserId != null).Select(s => s.UserId!.Value).ToListAsync(Ct))
            .Distinct().ToList());
        var users = await api.WithDbAsync(db => db.Users.Where(u => userIds.Contains(u.Id) && u.Id != ownerId).Select(u => new { u.Email, u.PasswordHash, u.IsDemo }).ToListAsync(Ct));
        Assert.All(users, u => Assert.True(u.IsDemo && u.PasswordHash is null));
        var plus = users.Select(u => u.Email!).Where(e => e.StartsWith("guysky19+")).ToList();
        foreach (var tag in new[] { "principal", "bursar", "librarian", "housemaster", "teacher.maths", "teacher.nursery1a", "teacher.primary4a", "teacher.jss1a",
                     "teacher.sss2a", "headteacher.lekki", "parent01", "parent05" })
            Assert.Contains($"guysky19+{tag}@gmail.com", plus);
        Assert.InRange(plus.Count, 10, 20);
        Assert.All(users.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith(".invalid", u.Email));
        Assert.True(await api.WithDbAsync(db => db.Guardians.IgnoreQueryFilters().Where(g => g.TenantId == main.Id && g.UserId == null)
            .AllAsync(g => g.Email!.EndsWith("@demo.linksuite.invalid"), Ct)));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // Again: skipped, nothing doubled. With --reseed: the same school again.
        var again = await DemoTestKit.SeedAsync(api, "school");
        Assert.True(again.Skipped);
        Assert.Equal(2, await api.WithDbAsync(db => db.Tenants.CountAsync(t => t.IsDemo && t.Product == "school", Ct)));
        var demoAccounts = await api.WithDbAsync(db => db.Users.CountAsync(u => u.IsDemo, Ct));
        await DemoTestKit.SeedAsync(api, "school", reseed: true);
        var newMain = await api.WithDbAsync(db => db.Tenants.Where(t => t.DemoKey == "school:main").Select(t => t.Id).SingleAsync(Ct));
        var recount = await CountsAsync(newMain);
        Assert.Equal(counts, recount);
        Assert.Equal(demoAccounts, await api.WithDbAsync(db => db.Users.CountAsync(u => u.IsDemo, Ct)));

        // The admin console: status, then "Remove all demo data" with the confirmation word.
        var (admin, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        var status = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/platform/demo", ApiFixture.Json, Ct);
        Assert.True(status.GetProperty("businesses").GetArrayLength() >= 2);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/platform/demo/remove", new { confirm = "yes" }, Ct)).StatusCode);
        var removed = await admin.PostAsJsonAsync("/api/platform/demo/remove", new { confirm = "REMOVE" }, Ct);
        removed.EnsureSuccessStatusCode();
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Students.IgnoreQueryFilters().AnyAsync(s => s.TenantId == newMain, Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.IsDemo, Ct)));
        Assert.False(await api.WithDbAsync(db => db.BranchGroups.AnyAsync(g => g.HeadTenantId == newMain, Ct)));
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "demo.remove" && a.ActorId != null, Ct)));
        // Real data stays: the owner (password unchanged), the real school and its student.
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));
        Assert.True(await api.WithDbAsync(db => db.Students.IgnoreQueryFilters().AnyAsync(s => s.Id == realStudent, Ct)));
        Assert.True(await api.WithDbAsync(db => db.SchoolProfiles.IgnoreQueryFilters().AnyAsync(p => p.TenantId == real.TenantId, Ct)));
    }

    private Task<Dictionary<string, int>> PerClassAsync(Guid tenantId) => api.WithDbAsync(db =>
        (from e in db.Enrolments.IgnoreQueryFilters()
         join c in db.SchoolClasses.IgnoreQueryFilters() on e.ClassId equals c.Id
         where e.TenantId == tenantId
         group e by c.Name into g
         select new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, Ct));

    private Task<Dictionary<string, int>> CountsAsync(Guid t) => api.WithDbAsync(async db =>
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
        var nursery = await db.SchoolClasses.IgnoreQueryFilters().Where(c => c.TenantId == t && c.Name == "Nursery 1A").Select(c => c.Id).SingleAsync(Ct);
        return new Dictionary<string, int>
        {
            ["students"] = await db.Students.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["staff"] = await db.Memberships.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["attendance marks"] = await db.AttendanceMarks.IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["subject attendance marks"] = await db.Set<SubjectAttendanceMark>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["published classes"] = await db.Set<TermResult>().IgnoreQueryFilters().Where(x => x.TenantId == t && x.PublishedAt != null).Select(x => x.ClassId).Distinct().CountAsync(Ct),
            ["invoices"] = await db.Set<StudentInvoice>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["owing invoices"] = await db.Set<StudentInvoice>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Balance > 0, Ct),
            ["paid invoices"] = await db.Set<StudentInvoice>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == InvoiceStatus.Paid, Ct),
            ["cbt attempts"] = await db.Set<CbtAttempt>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["marked theory"] = await db.Set<CbtAttemptItem>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Kind == QuestionKind.Theory && x.MarksAwarded != null, Ct),
            ["submissions"] = await db.Set<AssignmentSubmission>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["lesson plans"] = await db.Set<LessonPlan>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["timetable"] = await db.Set<TimetableSlot>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["overdue loans"] = await db.Set<LibraryLoan>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.ReturnedOn == null && x.DueOn < today, Ct),
            ["transport riders"] = await db.Set<TransportAssignment>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["boarders"] = await db.Set<BedAllocation>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["exeats"] = await db.Set<ExeatRequest>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["finalised payroll runs"] = await db.Set<PayrollRun>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.Status == PayrollRunStatus.Finalised, Ct),
            ["payslips"] = await db.Set<Payslip>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["play rounds"] = await db.Set<PlayRound>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["word lists"] = await db.Set<WordList>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["announcements"] = await db.Set<Announcement>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["messages"] = await db.Set<Message>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t, Ct),
            ["class devices on nursery"] = await db.Set<ClassDevice>().IgnoreQueryFilters().CountAsync(x => x.TenantId == t && x.ClassId == nursery, Ct),
            ["siblings"] = await db.StudentGuardians.IgnoreQueryFilters().Where(x => x.TenantId == t).GroupBy(x => x.GuardianId).CountAsync(g => g.Count() > 1, Ct),
        };
    });
}
