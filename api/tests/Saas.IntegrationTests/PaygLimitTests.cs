using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go: paid places are the limits while a period runs; CareLink patients are never refused.</summary>
[Collection(nameof(ApiCollection))]
public sealed class PaygLimitTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    /// <summary>Puts the business on a running pay-as-you-go period with these places (as a confirmed payment would).</summary>
    private Task PlacesAsync(Guid tenantId, string product, Dictionary<string, long> places) => api.WithDbAsync(async db =>
    {
        var plan = await db.Plans.FirstAsync(p => p.Product == product && p.Code == PaygUnits.PlanCode, Ct);
        var sub = new Subscription
        {
            TenantId = tenantId, PlanId = plan.Id, Status = SubscriptionStatus.Active, CurrentPeriodStart = DateTimeOffset.UtcNow.AddDays(-1),
            CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(30), Provider = "paystack", ProviderRef = $"t_{Guid.NewGuid():N}",
        };
        sub.Snapshot(plan, 1_000_000, "NGN");
        foreach (var (unit, n) in places) sub.Limits![unit] = unit == PaygUnits.Staff ? PaygPayment.StaffSeatLimit(n) : n;
        sub.UnitPrices = new Dictionary<string, long>(plan.UnitPrices);
        db.Subscriptions.Add(sub);
        return await db.SaveChangesAsync(Ct);
    });

    private static void AssertPlacesFull(JsonElement problem, string unit, long paid, long used, long needed)
    {
        Assert.Equal("places_full", problem.GetProperty("reason").GetString());
        Assert.Equal(unit, problem.GetProperty("unit").GetString());
        Assert.Equal(paid, problem.GetProperty("paid").GetInt64());
        Assert.Equal(used, problem.GetProperty("used").GetInt64());
        Assert.Equal(needed, problem.GetProperty("needed").GetInt64());
    }

    private static Task<HttpResponseMessage> AddStudentAsync(SchoolKit.School school, Guid classId, string name) =>
        school.Owner.PostAsJsonAsync("/api/school/students",
            new { admissionNo = $"ADM-{Guid.NewGuid().ToString("N")[..8]}", firstName = name, lastName = "Obi", gender = "Female", classId }, Ct);

    [Fact]
    public async Task The_first_student_over_the_places_is_refused_with_places_full()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Places Full Academy");
        var classId = await kit.ClassAsync(school);
        await PlacesAsync(school.TenantId, Products.School, new() { [PaygUnits.Students] = 2, [PaygUnits.Staff] = 1 });
        await Json(await AddStudentAsync(school, classId, "Ada"));
        await Json(await AddStudentAsync(school, classId, "Bola"));

        var problem = await ProblemAsync(await AddStudentAsync(school, classId, "Chidi"), HttpStatusCode.PaymentRequired);
        Assert.Equal("plan_limit", problem.GetProperty("code").GetString());
        AssertPlacesFull(problem, "students", paid: 2, used: 2, needed: 1);
    }

    [Fact]
    public async Task An_import_crossing_the_line_is_refused_whole_and_says_how_many_places()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Places Import Academy");
        await kit.ClassAsync(school);
        await PlacesAsync(school.TenantId, Products.School, new() { [PaygUnits.Students] = 4, [PaygUnits.Staff] = 1 });
        const string header = "admission_no,first_name,middle_name,last_name,gender,date_of_birth,class,guardian1_name,guardian1_phone,guardian1_email,guardian1_relationship,guardian2_name,guardian2_phone,guardian2_email,guardian2_relationship";
        var csv = string.Join("\r\n", new[] { header }.Concat(Enumerable.Range(1, 10).Select(i => $"PI-{i},Kid{i},,Obi,F,,JSS 1A,,,,,,,,"))) + "\r\n";
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var preview = await Json(await school.Owner.PostAsync("/api/school/imports/students/preview", new MultipartFormDataContent { { file, "file", "students.csv" } }, Ct));

        var problem = await ProblemAsync(await school.Owner.PostAsync($"/api/school/imports/{preview.GetProperty("token").GetString()}/confirm", null, Ct),
            HttpStatusCode.Conflict);
        AssertPlacesFull(problem, "students", paid: 4, used: 0, needed: 6);
        Assert.Equal(0, await api.WithDbAsync(db => db.Students.IgnoreQueryFilters().CountAsync(s => s.TenantId == school.TenantId, Ct)));
    }

    [Fact]
    public async Task Restoring_a_withdrawn_student_counts_as_an_add()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Places Restore Academy");
        var classId = await kit.ClassAsync(school);
        var first = await kit.StudentAsync(school, classId, "Ada");
        (await school.Owner.PostAsJsonAsync($"/api/school/students/{first}/status", new { status = "Withdrawn" }, Ct)).EnsureSuccessStatusCode();
        await PlacesAsync(school.TenantId, Products.School, new() { [PaygUnits.Students] = 1, [PaygUnits.Staff] = 1 });
        await Json(await AddStudentAsync(school, classId, "Bola"));

        var problem = await ProblemAsync(await school.Owner.PostAsJsonAsync($"/api/school/students/{first}/status", new { status = "Active" }, Ct),
            HttpStatusCode.PaymentRequired);
        AssertPlacesFull(problem, "students", paid: 1, used: 1, needed: 1);
    }

    [Fact]
    public async Task Inviting_staff_over_the_places_is_refused()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Places Staff Academy");
        await PlacesAsync(school.TenantId, Products.School, new() { [PaygUnits.Students] = 10, [PaygUnits.Staff] = 1 });
        await Json(await school.Owner.PostAsJsonAsync("/api/team/invites", new { email = $"t1-{Guid.NewGuid():N}@example.com", role = "Staff" }, Ct));

        var problem = await ProblemAsync(await school.Owner.PostAsJsonAsync("/api/team/invites", new { email = $"t2-{Guid.NewGuid():N}@example.com", role = "Staff" }, Ct),
            HttpStatusCode.PaymentRequired);
        AssertPlacesFull(problem, "staff", paid: 1, used: 1, needed: 1);
    }

    [Fact]
    public async Task A_fixed_plan_limit_keeps_its_old_answer()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Places Fixed Academy");
        var classId = await kit.ClassAsync(school);
        var count = await api.WithDbAsync(async db => (await db.Plans.FirstAsync(p => p.Product == Products.School && p.IsDefault, Ct)).Limit(LimitKeys.Students));
        await api.WithDbAsync(async db =>
        {
            var tenantId = school.TenantId;
            for (var i = 0; i < count; i++)
                db.Students.Add(new Student { TenantId = tenantId, AdmissionNo = $"FX-{i}", FirstName = $"K{i}", LastName = "Obi", Status = StudentStatus.Active });
            return await db.SaveChangesAsync(Ct);
        });
        var problem = await ProblemAsync(await AddStudentAsync(school, classId, "Over"), HttpStatusCode.PaymentRequired);
        Assert.False(problem.TryGetProperty("reason", out _));
    }

    [Fact]
    public async Task Care_patients_are_never_refused()
    {
        var kit = new CareKit(api);
        var clinic = await kit.ClinicAsync("Places Patients Clinic");
        await PlacesAsync(clinic.TenantId, Products.Care, new() { [PaygUnits.Staff] = 1, [PaygUnits.Patients] = 1 });
        for (var i = 0; i < 5; i++)
        {
            var patient = (await kit.PatientAsync(clinic, $"Walkin{i}")).GetProperty("id").GetGuid();
            await kit.CheckInAsync(clinic.Owner, patient);
        }
        var running = (await Json(await clinic.Owner.GetAsync("/api/billing/payg", Ct))).GetProperty("running");
        Assert.Equal(4, running.GetProperty("patientsOver").GetInt32());
    }

    [Fact]
    public async Task A_branch_is_limited_by_its_own_places()
    {
        var kit = new SchoolKit(api);
        var head = await kit.SchoolAsync("Places Head Office");
        var branch = await kit.SchoolAsync("Places Branch");
        await PlacesAsync(head.TenantId, Products.School, new() { [PaygUnits.Students] = 500, [PaygUnits.Staff] = 10 });
        var classId = await kit.ClassAsync(branch);
        var free = await api.WithDbAsync(async db => (await db.Plans.FirstAsync(p => p.Product == Products.School && p.IsDefault, Ct)).Limit(LimitKeys.Students));
        var billing = await Json(await branch.Owner.GetAsync("/api/billing", Ct));
        Assert.Equal(free, billing.GetProperty("currentPlan").GetProperty("limits").GetProperty(LimitKeys.Students).GetInt64());
        Assert.Equal("free", billing.GetProperty("currentPlan").GetProperty("code").GetString());
        await Json(await AddStudentAsync(branch, classId, "Ada"));
    }
}
