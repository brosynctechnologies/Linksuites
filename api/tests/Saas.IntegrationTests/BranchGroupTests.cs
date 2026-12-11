using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Branches;
using Saas.Application.Care;
using Saas.Application.School;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 multi-branch (SchoolLink 4b item 7, CareLink 4c item 7): one proprietor groups several businesses of one product as branches.
/// Each branch stays its own tenant; the group dashboard adds up per-branch figures for the group owner (or an Owner of every branch) only.
/// Branch staff never see other branches or the group. Groups need the product's top plan (the <c>branches</c> limit).
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class BranchGroupTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit schools = new(api);
    private readonly SchoolOpsKit ops = new(api);
    private readonly CareKit clinics = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
    }

    private static async Task<string> Status(HttpResponseMessage r, HttpStatusCode expected)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == r.StatusCode, $"expected {(int)expected}, got {(int)r.StatusCode}: {text}");
        return text;
    }

    private HttpClient As(JsonElement auth)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    /// <summary>The same user signed in to another of their businesses.</summary>
    private async Task<HttpClient> SwitchAsync(HttpClient client, Guid tenantId) =>
        As(await Json(await client.PostAsJsonAsync("/api/auth/switch", new { tenantId }, Ct)));

    private static Guid BranchId(JsonElement group, string name) =>
        group.GetProperty("branches").EnumerateArray().Single(b => b.GetProperty("name").GetString() == name).GetProperty("tenantId").GetGuid();

    private static JsonElement Figures(JsonElement dashboard, Guid tenantId) =>
        dashboard.GetProperty("branches").EnumerateArray().Single(b => b.GetProperty("tenantId").GetGuid() == tenantId).GetProperty("figures");

    private async Task<(SchoolKit.School School, JsonElement Group)> SchoolGroupAsync(string name)
    {
        var school = await schools.SchoolAsync(name);
        await api.MakeProAsync(school.TenantId, "school", "premium");
        var group = await Json(await school.Owner.PostAsJsonAsync("/api/group", new { name = $"{name} Group" }, Ct));
        return (school, group);
    }

    private async Task<(CareKit.Clinic Clinic, JsonElement Group)> CareGroupAsync(string name)
    {
        var clinic = await clinics.ClinicAsync(name);
        await api.MakeProAsync(clinic.TenantId, "care", "hospital");
        var group = await Json(await clinic.Owner.PostAsJsonAsync("/api/group", new { name = $"{name} Group" }, Ct));
        return (clinic, group);
    }

    // ---------- Plans ----------

    [Fact]
    public async Task Only_the_top_plan_has_branches()
    {
        var plans = await api.WithDbAsync(db => db.Plans.Where(p => p.Product == "school" || p.Product == "care").ToListAsync(Ct));
        foreach (var plan in plans)
            // Pay as you go has the top plan's features and limits, branches included.
            Assert.Equal(plan.Code is "premium" or "hospital" or "payg" ? 10 : 0, plan.Limit(Saas.Application.Billing.LimitKeys.Branches));

        var school = await schools.SchoolAsync("Free Branch School");
        var free = await school.Owner.PostAsJsonAsync("/api/group", new { name = "Free Group" }, Ct);
        Assert.Contains("plan_limit", await Status(free, HttpStatusCode.PaymentRequired));
        await api.MakeProAsync(school.TenantId, "school", "standard");
        await Status(await school.Owner.PostAsJsonAsync("/api/group", new { name = "Standard Group" }, Ct), HttpStatusCode.PaymentRequired);

        var clinic = await clinics.ClinicAsync("Clinic Plan Branches");
        await api.MakeProAsync(clinic.TenantId, "care", "clinic");
        await Status(await clinic.Owner.PostAsJsonAsync("/api/group", new { name = "Clinic Group" }, Ct), HttpStatusCode.PaymentRequired);

        // Other products have no branches at all.
        var (store, _) = await api.SignupAsync("BranchlessStore");
        await Status(await store.PostAsJsonAsync("/api/group", new { name = "Store Group" }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Plan_data_step_adds_branches_to_existing_school_and_care_plans()
    {
        var school = await schools.SchoolAsync("Snapshot Branch School");
        await api.MakeProAsync(school.TenantId, "school", "premium");
        await api.WithDbAsync(async db =>
        {
            foreach (var plan in await db.Plans.Where(p => p.Product == "school" || p.Product == "care").ToListAsync(Ct))
            {
                plan.Limits.Remove(LimitKeys.Branches);
                plan.Features.Remove(BranchPlanFeatures.TenBranches);
                db.Entry(plan).Property(p => p.Limits).IsModified = true;
                db.Entry(plan).Property(p => p.Features).IsModified = true;
            }
            var sub = await db.Subscriptions.IgnoreQueryFilters().FirstAsync(s => s.TenantId == school.TenantId, Ct);
            sub.Limits = new Dictionary<string, long> { ["students"] = 1000, ["team_seats"] = 50, ["remove_branding"] = 1, ["online_fees"] = 1 };
            return await db.SaveChangesAsync(Ct);
        });
        await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Saas.Infrastructure.Persistence.Migrations.Wave4Branches.PlansSql, Ct));
        await api.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(Saas.Infrastructure.Persistence.Migrations.Wave4Branches.PlansSql, Ct)); // twice

        var plans = await api.WithDbAsync(db => db.Plans.AsNoTracking().Where(p => p.Product == "school" || p.Product == "care").ToListAsync(Ct));
        foreach (var plan in plans)
        {
            var top = plan.Code is "premium" or "hospital" or "payg"; // pay as you go copies the top plan
            Assert.Equal(top ? 10 : 0, plan.Limit(LimitKeys.Branches));
            Assert.Equal(top ? 1 : 0, plan.Features.Count(f => f == BranchPlanFeatures.TenBranches));
        }
        var snapshot = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.TenantId == school.TenantId, Ct));
        Assert.Equal(10, snapshot.Limits![LimitKeys.Branches]);
        await Json(await school.Owner.PostAsJsonAsync("/api/group", new { name = "Snapshot Group" }, Ct));
    }

    [Fact]
    public async Task The_branch_limit_holds_even_when_branches_are_added_at_once()
    {
        var (school, _) = await SchoolGroupAsync("Limit Academy");
        // The head office's plan allows two branches in all.
        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == school.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Limits, new Dictionary<string, long> { ["branches"] = 2, ["students"] = 1000, ["team_seats"] = 50 }), Ct));

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            school.Owner.PostAsJsonAsync("/api/group/branches", new { name = $"Limit Academy Annex {i}" }, Ct)));
        Assert.Single(answers, a => a.IsSuccessStatusCode);
        Assert.All(answers.Where(a => !a.IsSuccessStatusCode), a => Assert.Equal(HttpStatusCode.PaymentRequired, a.StatusCode));
        var group = await Json(await school.Owner.GetAsync("/api/group", Ct));
        Assert.Equal(2, group.GetProperty("branches").GetArrayLength());
    }

    // ---------- SchoolLink ----------

    [Fact]
    public async Task Proprietor_adds_a_branch_with_copied_setup_and_sees_the_figures_add_up()
    {
        var (main, group) = await SchoolGroupAsync("Hilltop Schools");
        Assert.Equal("Hilltop Schools Group", group.GetProperty("name").GetString());
        Assert.Equal("school", group.GetProperty("product").GetString());
        Assert.Equal(main.TenantId, group.GetProperty("headTenantId").GetGuid());
        Assert.True(group.GetProperty("canManage").GetBoolean());
        Assert.Equal(10, group.GetProperty("branchLimit").GetInt64());

        // Head office setup: a level, two classes and a subject.
        var classA = await schools.ClassAsync(main, "A");
        await schools.ClassAsync(main, "B");
        await Json(await main.Owner.PostAsJsonAsync("/api/school/subjects", new { name = "Mathematics", code = "MTH" }, Ct));

        group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Hilltop Lekki", copySetup = true }, Ct));
        var lekkiId = BranchId(group, "Hilltop Lekki");
        Assert.Equal(2, group.GetProperty("branches").GetArrayLength());
        // The proprietor owns the new branch, and it is a school of its own on the free plan.
        Assert.Equal(MemberRole.Owner, await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == lekkiId).Select(m => m.Role).SingleAsync(Ct)));
        var lekki = new SchoolKit.School(await SwitchAsync(main.Owner, lekkiId), lekkiId, "");
        var levels = (await Json(await lekki.Owner.GetAsync("/api/school/levels", Ct))).EnumerateArray().Select(l => l.GetProperty("name").GetString()).ToList();
        Assert.Equal(["JSS 1"], levels);
        var classes = (await Json(await lekki.Owner.GetAsync("/api/school/classes", Ct))).EnumerateArray().Select(c => c.GetProperty("name").GetString()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["JSS 1A", "JSS 1B"], classes);
        var subjects = (await Json(await lekki.Owner.GetAsync("/api/school/subjects", Ct))).EnumerateArray().Select(s => s.GetProperty("code").GetString()).ToList();
        Assert.Equal(["MTH"], subjects);
        // Nothing but the setup: no students came across.
        Assert.Empty((await Json(await lekki.Owner.GetAsync("/api/school/students", Ct))).EnumerateArray());

        // Head office: three students, two of them billed with one part payment; Lekki: one student, billed and unpaid.
        var s1 = await schools.StudentAsync(main, classA, "Ada");
        var s2 = await schools.StudentAsync(main, classA, "Bola");
        await schools.StudentAsync(main, classA, "Chidi");
        await ops.TuitionAsync(main, classA);
        await ops.GenerateAsync(main);
        var invoice = (await ops.InvoiceAsync(main, s1))!.Value;
        await Json(await main.Owner.PostAsJsonAsync($"/api/school/invoices/{invoice.GetProperty("id").GetGuid()}/payments",
            new { amountMinor = 4_000_000L, method = "Transfer", reference = "TRF-HILL-1", paidOn = DateOnly.FromDateTime(DateTime.UtcNow) }, Ct));
        var lekkiClass = (await Json(await lekki.Owner.GetAsync("/api/school/classes", Ct))).EnumerateArray()
            .First(c => c.GetProperty("name").GetString() == "JSS 1A").GetProperty("id").GetGuid();
        await schools.StudentAsync(lekki, lekkiClass, "Dayo");
        await ops.TuitionAsync(lekki, lekkiClass);
        await ops.GenerateAsync(lekki);

        // Today's register at the head office: Ada present, Bola absent, Chidi late.
        var today = SchoolCalendar.Today(DateTimeOffset.UtcNow);
        var enrolments = await api.WithDbAsync(db => db.Enrolments.IgnoreQueryFilters().Where(e => e.ClassId == classA)
            .Join(db.Students.IgnoreQueryFilters(), e => e.StudentId, s => s.Id, (e, s) => new { e.Id, s.FirstName }).ToListAsync(Ct));
        var register = await api.WithDbAsync(async db =>
        {
            var r = new Saas.Domain.School.AttendanceRegister { TenantId = main.TenantId, ClassId = classA, Date = today };
            db.AttendanceRegisters.Add(r);
            foreach (var e in enrolments)
                db.AttendanceMarks.Add(new Saas.Domain.School.AttendanceMark
                {
                    TenantId = main.TenantId, RegisterId = r.Id, EnrolmentId = e.Id,
                    Status = e.FirstName switch { "Ada" => Saas.Domain.School.AttendanceStatus.Present, "Bola" => Saas.Domain.School.AttendanceStatus.Absent, _ => Saas.Domain.School.AttendanceStatus.Late },
                });
            await db.SaveChangesAsync(Ct);
            return r.Id;
        });
        Assert.NotEqual(Guid.Empty, register);

        var dashboard = await Json(await main.Owner.GetAsync("/api/group/dashboard", Ct));
        Assert.Equal("school", dashboard.GetProperty("product").GetString());
        Assert.Equal(0, dashboard.GetProperty("hiddenBranches").GetInt32());
        var head = Figures(dashboard, main.TenantId);
        var branch = Figures(dashboard, lekkiId);
        var totals = dashboard.GetProperty("totals");

        Assert.Equal(3, head.GetProperty("students").GetInt32());
        Assert.Equal(1, branch.GetProperty("students").GetInt32());
        Assert.Equal(4, totals.GetProperty("students").GetInt32());
        Assert.Equal(1, head.GetProperty("staff").GetInt32());
        Assert.Equal(2, totals.GetProperty("staff").GetInt32());

        Assert.Equal(1, head.GetProperty("registersTaken").GetInt32());
        Assert.Equal(1, head.GetProperty("present").GetInt32());
        Assert.Equal(1, head.GetProperty("absent").GetInt32());
        Assert.Equal(1, head.GetProperty("late").GetInt32());
        Assert.Equal(66.7, head.GetProperty("attendancePercent").GetDouble());
        Assert.Equal(0, branch.GetProperty("registersTaken").GetInt32());
        Assert.Equal(JsonValueKind.Null, branch.GetProperty("attendancePercent").ValueKind);
        Assert.Equal(66.7, totals.GetProperty("attendancePercent").GetDouble());

        // Fees match each school's own finance summary for its current term, and the totals add them up.
        foreach (var (client, figures) in new[] { (main.Owner, head), (lekki.Owner, branch) })
        {
            var own = await Json(await client.GetAsync("/api/school/finance/summary", Ct));
            Assert.Equal(own.GetProperty("expected").GetInt64(), figures.GetProperty("feesBilled").GetInt64());
            Assert.Equal(own.GetProperty("collected").GetInt64(), figures.GetProperty("feesCollected").GetInt64());
            Assert.Equal(own.GetProperty("outstanding").GetInt64(), figures.GetProperty("feesOutstanding").GetInt64());
        }
        Assert.Equal(3 * SchoolOpsKit.Tuition, head.GetProperty("feesBilled").GetInt64());
        Assert.Equal(4_000_000L, head.GetProperty("feesCollected").GetInt64());
        Assert.Equal(4 * SchoolOpsKit.Tuition, totals.GetProperty("feesBilled").GetInt64());
        Assert.Equal(4_000_000L, totals.GetProperty("feesCollected").GetInt64());
        Assert.Equal(4 * SchoolOpsKit.Tuition - 4_000_000L, totals.GetProperty("feesOutstanding").GetInt64());
        Assert.NotEqual(s1, s2);

        // The same dashboard from the branch: the proprietor sees the group from any branch, but manages it from the head office.
        var fromBranch = await Json(await lekki.Owner.GetAsync("/api/group/dashboard", Ct));
        Assert.Equal(4, fromBranch.GetProperty("totals").GetProperty("students").GetInt32());
        Assert.False((await Json(await lekki.Owner.GetAsync("/api/group", Ct))).GetProperty("canManage").GetBoolean());
        await Status(await lekki.Owner.PostAsJsonAsync("/api/group/branches", new { name = "From Branch" }, Ct), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Branch_staff_never_see_the_group_or_another_branch()
    {
        var (main, _) = await SchoolGroupAsync("Isolation Schools");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Isolation Annex" }, Ct));
        var annexId = BranchId(group, "Isolation Annex");
        var annex = new SchoolKit.School(await SwitchAsync(main.Owner, annexId), annexId, "");
        var annexClass = await schools.ClassAsync(annex);
        var annexStudent = await schools.StudentAsync(annex, annexClass, "Secret");

        // A principal (Admin) and a bursar of the head office.
        var (principal, _) = await schools.StaffAsync(main, MemberRole.Admin, "Principal");
        var (bursar, _) = await schools.StaffAsync(main, MemberRole.Accountant, "Bursar");
        foreach (var staff in new[] { principal, bursar })
        {
            await Status(await staff.GetAsync("/api/group", Ct), HttpStatusCode.Forbidden);
            await Status(await staff.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.Forbidden);
            await Status(await staff.PostAsJsonAsync("/api/group/branches", new { name = "Staff Branch" }, Ct), HttpStatusCode.Forbidden);
            // Their own school's records only: the annex's student is not found, and they can't switch to the annex.
            await Status(await staff.GetAsync($"/api/school/students/{annexStudent}", Ct), HttpStatusCode.NotFound);
            await Status(await staff.PostAsJsonAsync("/api/auth/switch", new { tenantId = annexId }, Ct), HttpStatusCode.Forbidden);
            var mine = (await Json(await staff.GetAsync("/api/me/businesses", Ct))).EnumerateArray().ToList();
            Assert.Single(mine);
        }

        // An Admin of every branch (but Owner of none) still sees no group figures.
        var principalId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == main.TenantId && m.Role == MemberRole.Admin).Select(m => m.UserId).FirstAsync(Ct));
        await api.WithDbAsync(db =>
        {
            db.Memberships.Add(new Membership { TenantId = annexId, UserId = principalId, Role = MemberRole.Admin });
            return db.SaveChangesAsync(Ct);
        });
        await Status(await principal.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Only_the_owner_of_a_business_can_add_it_to_a_group()
    {
        var (main, _) = await SchoolGroupAsync("Owner Rule Schools");
        // Someone else's school, and one where the proprietor is only an Admin.
        var stranger = await schools.SchoolAsync("Stranger School");
        await Status(await main.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = stranger.TenantId }, Ct), HttpStatusCode.Forbidden);
        var ownerId = await schools.OwnerIdAsync(main);
        await api.WithDbAsync(db =>
        {
            db.Memberships.Add(new Membership { TenantId = stranger.TenantId, UserId = ownerId, Role = MemberRole.Admin });
            return db.SaveChangesAsync(Ct);
        });
        await Status(await main.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = stranger.TenantId }, Ct), HttpStatusCode.Forbidden);
        Assert.False(await api.WithDbAsync(db => db.BranchGroupMembers.AnyAsync(m => m.TenantId == stranger.TenantId, Ct)));

        // The stranger can't put the proprietor's head office into a group of their own either.
        await api.MakeProAsync(stranger.TenantId, "school", "premium");
        await Json(await stranger.Owner.PostAsJsonAsync("/api/group", new { name = "Stranger Group" }, Ct));
        await Status(await stranger.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = main.TenantId }, Ct), HttpStatusCode.Forbidden);

        // A school the proprietor owns joins; one already in a group, or of another product, does not.
        var own = await Json(await main.Owner.PostAsJsonAsync("/api/me/businesses", new { name = "Owner Rule Annex" }, Ct));
        var ownId = own.GetProperty("tenant").GetProperty("id").GetGuid();
        await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = ownId }, Ct));
        await Status(await main.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = ownId }, Ct), HttpStatusCode.Conflict);
        var clinic = await Json(await main.Owner.PostAsJsonAsync("/api/me/businesses", new { product = "care", name = "Owner Rule Clinic" }, Ct));
        await Status(await main.Owner.PostAsJsonAsync("/api/group/branches", new { tenantId = clinic.GetProperty("tenant").GetProperty("id").GetGuid() }, Ct), HttpStatusCode.BadRequest);

        // Removing a branch leaves it a business of its own; the head office can't be removed.
        await Status(await main.Owner.DeleteAsync($"/api/group/branches/{main.TenantId}", Ct), HttpStatusCode.BadRequest);
        await Status(await main.Owner.DeleteAsync($"/api/group/branches/{ownId}", Ct), HttpStatusCode.NoContent);
        Assert.True(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == ownId && t.Status == TenantStatus.Active, Ct)));
        var annex = await SwitchAsync(main.Owner, ownId);
        await Status(await annex.GetAsync("/api/group", Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_owner_of_every_branch_sees_the_group_and_loses_it_with_one_branch()
    {
        var (main, _) = await SchoolGroupAsync("Partners Schools");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Partners Annex" }, Ct));
        var annexId = BranchId(group, "Partners Annex");

        // A co-proprietor: Owner of both branches, not the group's owner. Sees the figures, can't manage.
        var (partner, _) = await schools.StaffAsync(main, MemberRole.Admin, "Partner");
        var partnerId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == main.TenantId && m.Role == MemberRole.Admin).Select(m => m.UserId).FirstAsync(Ct));
        await api.WithDbAsync(async db =>
        {
            await db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == main.TenantId && m.UserId == partnerId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Owner), Ct);
            db.Memberships.Add(new Membership { TenantId = annexId, UserId = partnerId, Role = MemberRole.Owner });
            return await db.SaveChangesAsync(Ct);
        });
        var partnerOwner = await SwitchAsync(partner, main.TenantId);
        var seen = await Json(await partnerOwner.GetAsync("/api/group", Ct));
        Assert.False(seen.GetProperty("canManage").GetBoolean());
        await Json(await partnerOwner.GetAsync("/api/group/dashboard", Ct));
        await Status(await partnerOwner.PatchAsJsonAsync("/api/group", new { name = "Taken Over" }, Ct), HttpStatusCode.Forbidden);

        // Made an Admin at the annex: no longer an Owner of every branch, so no group.
        await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == annexId && m.UserId == partnerId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Admin), Ct));
        await Status(await partnerOwner.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.Forbidden);

        // The group owner renames and dissolves the group; the branches stay.
        Assert.Equal("Partners Renamed", (await Json(await main.Owner.PatchAsJsonAsync("/api/group", new { name = "Partners Renamed" }, Ct))).GetProperty("name").GetString());
        await Status(await main.Owner.DeleteAsync("/api/group", Ct), HttpStatusCode.NoContent);
        await Status(await main.Owner.GetAsync("/api/group", Ct), HttpStatusCode.NotFound);
        Assert.True(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == annexId, Ct)));
    }

    [Fact]
    public async Task A_head_office_whose_plan_lost_branches_gets_no_dashboard_but_can_still_tidy_the_group()
    {
        var (main, _) = await SchoolGroupAsync("Lapsed Schools");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Lapsed Annex" }, Ct));
        var annexId = BranchId(group, "Lapsed Annex");
        await Json(await main.Owner.GetAsync("/api/group/dashboard", Ct));

        // The head office drops to a plan without branches.
        await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == main.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Limits, new Dictionary<string, long> { ["branches"] = 0, ["students"] = 1000, ["team_seats"] = 50 }), Ct));
        Assert.Contains("plan_limit", await Status(await main.Owner.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.PaymentRequired));
        var annex = await SwitchAsync(main.Owner, annexId);
        await Status(await annex.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.PaymentRequired);
        // The group itself still reads (branchLimit 0: the plan-required state), and can be tidied up.
        Assert.Equal(0, (await Json(await main.Owner.GetAsync("/api/group", Ct))).GetProperty("branchLimit").GetInt64());
        await Status(await main.Owner.DeleteAsync($"/api/group/branches/{annexId}", Ct), HttpStatusCode.NoContent);
        await Status(await main.Owner.DeleteAsync("/api/group", Ct), HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_branch_that_changed_hands_can_leave_and_drops_out_of_the_dashboard()
    {
        var (main, _) = await SchoolGroupAsync("Sold Schools");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Sold Annex" }, Ct));
        var annexId = BranchId(group, "Sold Annex");
        group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Sold Second" }, Ct));
        var secondId = BranchId(group, "Sold Second");
        var proprietorId = await schools.OwnerIdAsync(main);

        // A co-proprietor: Owner of every branch, not the group's owner.
        var (partner, _) = await schools.StaffAsync(main, MemberRole.Admin, "SoldPartner");
        var partnerId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == main.TenantId && m.Role == MemberRole.Admin).Select(m => m.UserId).FirstAsync(Ct));
        await api.WithDbAsync(async db =>
        {
            await db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == main.TenantId && m.UserId == partnerId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Owner), Ct);
            db.Memberships.Add(new Membership { TenantId = annexId, UserId = partnerId, Role = MemberRole.Owner });
            db.Memberships.Add(new Membership { TenantId = secondId, UserId = partnerId, Role = MemberRole.Owner });
            return await db.SaveChangesAsync(Ct);
        });
        var partnerOwner = await SwitchAsync(partner, main.TenantId);
        Assert.Equal(0, (await Json(await partnerOwner.GetAsync("/api/group/dashboard", Ct))).GetProperty("hiddenBranches").GetInt32());

        // The annex changes hands: the proprietor is no longer its Owner. The co-proprietor's dashboard leaves it out.
        await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == annexId && m.UserId == proprietorId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, MemberRole.Admin), Ct));
        var seen = await Json(await partnerOwner.GetAsync("/api/group/dashboard", Ct));
        Assert.Equal(1, seen.GetProperty("hiddenBranches").GetInt32());
        Assert.DoesNotContain(seen.GetProperty("branches").EnumerateArray(), b => b.GetProperty("tenantId").GetGuid() == annexId);
        Assert.Equal(1, (await Json(await main.Owner.GetAsync("/api/group/dashboard", Ct))).GetProperty("hiddenBranches").GetInt32());

        // Its Owner takes it out of the group, from the annex itself; not someone else's branch, nor the head office.
        var annexOwner = await SwitchAsync(partner, annexId);
        await Status(await annexOwner.DeleteAsync($"/api/group/branches/{secondId}", Ct), HttpStatusCode.Forbidden);
        await Status(await annexOwner.DeleteAsync($"/api/group/branches/{main.TenantId}", Ct), HttpStatusCode.Forbidden);
        await Status(await annexOwner.DeleteAsync($"/api/group/branches/{annexId}", Ct), HttpStatusCode.NoContent);
        Assert.False(await api.WithDbAsync(db => db.BranchGroupMembers.AnyAsync(m => m.TenantId == annexId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.BranchGroupMembers.AnyAsync(m => m.TenantId == secondId, Ct)));

        // A branch staff member (not an Owner) can't take their branch out.
        var second = new SchoolKit.School(await SwitchAsync(main.Owner, secondId), secondId, "");
        var (bursar, _) = await schools.StaffAsync(second, MemberRole.Admin, "SoldBursar");
        await Status(await bursar.DeleteAsync($"/api/group/branches/{secondId}", Ct), HttpStatusCode.Forbidden);
    }

    // ---------- CareLink ----------

    [Fact]
    public async Task Clinic_group_adds_up_patients_admissions_takings_and_debtors()
    {
        var (main, _) = await CareGroupAsync("Lifeline Clinics");
        var item = await clinics.PriceItemAsync(main, "Lifeline consultation", "Consultation", 1_000_000);
        await clinics.WardAsync(main, "Lifeline Male Ward");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Lifeline Ikeja", copySetup = true }, Ct));
        var ikejaId = BranchId(group, "Lifeline Ikeja");
        var ikeja = new CareKit.Clinic(await SwitchAsync(main.Owner, ikejaId), ikejaId, "");

        // The price list and the ward came across (no beds: beds count against the branch's own plan).
        var prices = (await Json(await ikeja.Owner.GetAsync("/api/care/price-list", Ct))).EnumerateArray().Select(p => p.GetProperty("name").GetString()).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Lifeline Male Ward bed day", "Lifeline consultation"], prices);
        var wards = (await Json(await ikeja.Owner.GetAsync("/api/care/wards", Ct))).EnumerateArray().ToList();
        Assert.Equal("Lifeline Male Ward", Assert.Single(wards).GetProperty("name").GetString());
        Assert.Equal(0, await api.WithDbAsync(db => db.Beds.IgnoreQueryFilters().CountAsync(b => b.TenantId == ikejaId, Ct)));

        // Head office: two patients seen today, one admitted, one paid in part (a debtor). Ikeja: one patient seen, unpaid.
        var p1 = (await clinics.PatientAsync(main, "Ada")).GetProperty("id").GetGuid();
        var p2 = (await clinics.PatientAsync(main, "Bayo", dateOfBirth: "1985-01-02")).GetProperty("id").GetGuid();
        await clinics.CheckInAsync(main.Owner, p1);
        await clinics.CheckInAsync(main.Owner, p2);
        await clinics.AdmitAsync(main.Owner, p2);
        var bill = await api.AsTenantAsync<Saas.Application.Care.BillingService, Guid>(main.TenantId, async b => (await b.OpenBillForVisitAsync(p1, Guid.NewGuid(), Ct)).Id);
        await api.AsTenantAsync<Saas.Application.Care.BillingService, Guid>(main.TenantId, async b => (await b.AddLineAsync(bill, item, 1, null, Ct)).Id);
        await Json(await main.Owner.PostAsJsonAsync($"/api/care/bills/{bill}/payments", new { amountMinor = 600_000L, method = "Cash" }, Ct));

        var ikejaItem = (await Json(await ikeja.Owner.GetAsync("/api/care/price-list", Ct))).EnumerateArray()
            .First(p => p.GetProperty("name").GetString() == "Lifeline consultation").GetProperty("id").GetGuid();
        var p3 = (await clinics.PatientAsync(ikeja, "Chika")).GetProperty("id").GetGuid();
        await clinics.CheckInAsync(ikeja.Owner, p3);
        var ikejaBill = await api.AsTenantAsync<Saas.Application.Care.BillingService, Guid>(ikejaId, async b => (await b.OpenBillForVisitAsync(p3, Guid.NewGuid(), Ct)).Id);
        await api.AsTenantAsync<Saas.Application.Care.BillingService, Guid>(ikejaId, async b => (await b.AddLineAsync(ikejaBill, ikejaItem, 1, null, Ct)).Id);

        var dashboard = await Json(await main.Owner.GetAsync("/api/group/dashboard", Ct));
        Assert.Equal("care", dashboard.GetProperty("product").GetString());
        var head = Figures(dashboard, main.TenantId);
        var branch = Figures(dashboard, ikejaId);
        var totals = dashboard.GetProperty("totals");

        Assert.Equal(2, head.GetProperty("patientsSeenToday").GetInt32());
        Assert.Equal(2, head.GetProperty("patientsSeenThisMonth").GetInt32());
        Assert.Equal(1, branch.GetProperty("patientsSeenToday").GetInt32());
        Assert.Equal(3, totals.GetProperty("patientsSeenToday").GetInt32());
        Assert.Equal(1, head.GetProperty("admitted").GetInt32());
        Assert.Equal(0, branch.GetProperty("admitted").GetInt32());
        Assert.Equal(1, totals.GetProperty("admitted").GetInt32());
        Assert.Equal(1, totals.GetProperty("admissionsThisMonth").GetInt32());

        // Money matches each clinic's own reports, and the totals add them up.
        var today = CareCalendar.Today(DateTimeOffset.UtcNow);
        foreach (var (client, figures) in new[] { (main.Owner, head), (ikeja.Owner, branch) })
        {
            var takings = await Json(await client.GetAsync($"/api/care/reports/takings?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}", Ct));
            Assert.Equal(takings.GetProperty("totalMinor").GetInt64(), figures.GetProperty("takingsToday").GetInt64());
            var month = await Json(await client.GetAsync($"/api/care/reports/takings?from={new DateOnly(today.Year, today.Month, 1):yyyy-MM-dd}&to={today:yyyy-MM-dd}", Ct));
            Assert.Equal(month.GetProperty("totalMinor").GetInt64(), figures.GetProperty("takingsThisMonth").GetInt64());
            var debtors = await Json(await client.GetAsync("/api/care/reports/debtors", Ct));
            Assert.Equal(debtors.GetProperty("count").GetInt32(), figures.GetProperty("debtors").GetInt32());
            Assert.Equal(debtors.GetProperty("totalMinor").GetInt64(), figures.GetProperty("debtorsOwedMinor").GetInt64());
        }
        Assert.Equal(600_000L, totals.GetProperty("takingsToday").GetInt64());
        Assert.Equal(2, totals.GetProperty("debtors").GetInt32());
        Assert.Equal(400_000L + 1_000_000L, totals.GetProperty("debtorsOwedMinor").GetInt64());
    }

    [Fact]
    public async Task Clinic_staff_of_one_branch_never_see_the_group()
    {
        var (main, _) = await CareGroupAsync("Shield Clinics");
        var group = await Json(await main.Owner.PostAsJsonAsync("/api/group/branches", new { name = "Shield Annex" }, Ct));
        var annexId = BranchId(group, "Shield Annex");
        var annex = new CareKit.Clinic(await SwitchAsync(main.Owner, annexId), annexId, "");
        var hidden = (await clinics.PatientAsync(annex, "Hidden")).GetProperty("id").GetGuid();

        foreach (var role in new[] { "Admin", "Cashier", "Doctor" })
        {
            var (staff, _) = await clinics.StaffAsync(main, role);
            await Status(await staff.GetAsync("/api/group", Ct), HttpStatusCode.Forbidden);
            await Status(await staff.GetAsync("/api/group/dashboard", Ct), HttpStatusCode.Forbidden);
            await Status(await staff.GetAsync($"/api/care/patients/{hidden}", Ct), HttpStatusCode.NotFound);
        }
    }
}
