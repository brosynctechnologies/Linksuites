using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Saas.IntegrationTests;

/// <summary>Shared setup for the wave 4 school operations tests (library, transport, hostel, payroll): fees, invoices and staff duties.</summary>
public sealed class SchoolOpsKit(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public const long Tuition = 10_000_000L;

    public static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == r.StatusCode, $"expected {(int)expected}, got {(int)r.StatusCode} {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public Task<Guid> CurrentTermAsync(SchoolKit.School school) =>
        api.WithDbAsync(db => db.Terms.IgnoreQueryFilters().Where(t => t.TenantId == school.TenantId && t.IsCurrent).Select(t => t.Id).FirstAsync(Ct));

    /// <summary>A "Tuition" fee of ₦100,000 for the class's level in the current term.</summary>
    public async Task TuitionAsync(SchoolKit.School school, Guid classId)
    {
        var levelId = await api.WithDbAsync(db => db.SchoolClasses.IgnoreQueryFilters().Where(c => c.Id == classId).Select(c => c.LevelId).FirstAsync(Ct));
        var termId = await CurrentTermAsync(school);
        var items = (await Json(await school.Owner.GetAsync("/api/school/fee-items", Ct))).EnumerateArray().ToList();
        var tuition = items.FirstOrDefault(i => i.GetProperty("name").GetString() == "Tuition");
        var itemId = tuition.ValueKind != JsonValueKind.Undefined ? tuition.GetProperty("id").GetGuid()
            : (await Json(await school.Owner.PostAsJsonAsync("/api/school/fee-items", new { name = "Tuition", isOptional = false }, Ct))).GetProperty("id").GetGuid();
        await Json(await school.Owner.PutAsJsonAsync($"/api/school/fee-structure/{termId}/{levelId}",
            new { lines = new[] { new { feeItemId = itemId, amountMinor = Tuition } } }, Ct));
    }

    public async Task<JsonElement> GenerateAsync(SchoolKit.School school) =>
        await Json(await school.Owner.PostAsJsonAsync("/api/school/invoices/generate", new { termId = await CurrentTermAsync(school) }, Ct));

    /// <summary>The student's invoice for the current term as the bursar sees it, or null when there is none.</summary>
    public async Task<JsonElement?> InvoiceAsync(SchoolKit.School school, Guid studentId)
    {
        var termId = await CurrentTermAsync(school);
        var id = await api.WithDbAsync(db => (from i in db.StudentInvoices.IgnoreQueryFilters()
                                               join e in db.Enrolments.IgnoreQueryFilters() on i.EnrolmentId equals e.Id
                                               where e.StudentId == studentId && i.TermId == termId
                                               select (Guid?)i.Id).FirstOrDefaultAsync(Ct));
        return id is null ? null : await Json(await school.Owner.GetAsync($"/api/school/invoices/{id}", Ct));
    }

    public static IReadOnlyList<(string Description, long Amount)> Lines(JsonElement invoice) =>
        invoice.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("description").GetString()!, l.GetProperty("amountMinor").GetInt64())).ToList();

    /// <summary>A staff member (by role) with the given duties set by the Owner.</summary>
    public async Task<(HttpClient Client, Guid UserId, Guid StaffId)> StaffWithDutiesAsync(SchoolKit kit, SchoolKit.School school, Saas.Domain.Core.MemberRole role,
        string jobTitle, bool librarian = false, bool houseMaster = false)
    {
        var (client, userId) = await kit.StaffAsync(school, role, jobTitle);
        var profile = await api.WithDbAsync(db => db.StaffProfiles.IgnoreQueryFilters().Where(p => p.UserId == userId && p.TenantId == school.TenantId)
            .Select(p => new { p.Id, p.MembershipId }).FirstAsync(Ct));
        if (librarian || houseMaster)
            await Json(await school.Owner.PutAsJsonAsync($"/api/school/staff/{profile.MembershipId}/duties", new { isLibrarian = librarian, isHouseMaster = houseMaster }, Ct));
        return (client, userId, profile.Id);
    }
}
