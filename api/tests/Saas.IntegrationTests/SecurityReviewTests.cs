using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>Security pass (files branch): smaller findings outside file storage.</summary>
[Collection(nameof(ApiCollection))]
public sealed class SecurityReviewTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    [Fact]
    public async Task Platform_overview_shows_money_to_finance_and_super_admins_only()
    {
        var (finance, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.Finance);
        var (super, _, _) = await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin);
        foreach (var client in new[] { finance, super })
        {
            var overview = await Json(await client.GetAsync("/api/platform/overview", Ct));
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("mrrMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("fees").GetProperty("totalMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("queues").GetProperty("payoutsMinor").ValueKind);
            var courses = await Json(await client.GetAsync("/api/admin/overview", Ct));
            Assert.Equal(JsonValueKind.Number, courses.GetProperty("salesThisMonthMinor").ValueKind);
        }

        foreach (var role in new[] { PlatformRole.Support, PlatformRole.Moderator })
        {
            var (client, _, _) = await PlatformAuthTests.PanelAdminAsync(api, role);
            var overview = await Json(await client.GetAsync("/api/platform/overview", Ct));
            Assert.True(overview.GetProperty("products").GetArrayLength() > 0);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("mrrMinor").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("mrrByCurrency").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("fees").ValueKind);
            Assert.Equal(JsonValueKind.Null, overview.GetProperty("queues").GetProperty("payoutsMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, overview.GetProperty("queues").GetProperty("payouts").ValueKind);
            var courses = await Json(await client.GetAsync("/api/admin/overview", Ct));
            Assert.Equal(JsonValueKind.Null, courses.GetProperty("salesThisMonthMinor").ValueKind);
            Assert.Equal(JsonValueKind.Null, courses.GetProperty("platformFeesThisMonthMinor").ValueKind);
            Assert.Equal(JsonValueKind.Number, courses.GetProperty("courses").ValueKind);
        }
    }

    [Fact]
    public async Task Search_text_is_matched_literally_not_as_a_like_pattern()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync($"Like School {Guid.NewGuid().ToString("N")[..6]}");
        await Json(await school.Owner.PostAsJsonAsync("/api/school/library/books", new { title = "Things Fall Apart", copies = 1 }, Ct));
        await Json(await school.Owner.PostAsJsonAsync("/api/school/library/books", new { title = "100% Jollof", copies = 1 }, Ct));
        int Count(JsonElement e) => e.GetArrayLength();
        Assert.Equal(0, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=%25", Ct))));
        Assert.Equal(0, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=_", Ct))));
        Assert.Equal(0, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=Things_Fall", Ct))));
        Assert.Equal(1, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=100%25", Ct))));
        Assert.Equal(1, Count(await Json(await school.Owner.GetAsync("/api/school/library/books?q=fall", Ct))));
        Assert.Empty((await Json(await school.Owner.GetAsync("/api/school/library/borrowers?q=%25%25", Ct))).EnumerateArray());
    }

    [Fact]
    public async Task Invoice_csv_export_neutralises_formula_cells()
    {
        var (owner, _) = await api.SignupInvoicesAsync("CsvSec");
        var client = await Json(await owner.PostAsJsonAsync("/api/clients", new { name = "\t=HYPERLINK(\"http://x\")" }, Ct));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await Json(await owner.PostAsJsonAsync("/api/invoices", new Saas.Application.Invoices.SaveInvoiceRequest
        {
            ClientId = client.GetProperty("id").GetGuid(), IssueDate = today, DueDate = today.AddDays(7), Currency = "NGN",
            Items = [new Saas.Application.Invoices.LineRequest(null, "Work", 1, 10_000, 0, null)],
        }, Ct));
        var csv = await (await owner.GetAsync("/api/invoices/export.csv", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"'\t=HYPERLINK", csv);
    }

    [Fact]
    public async Task A_request_that_reaches_another_tenants_data_is_refused_not_a_server_error()
    {
        var courses = new CourseFlowTests(api);
        var (tutorA, _) = await courses.TutorAsync("TenantA");
        var (tutorB, _) = await courses.TutorAsync("TenantB");
        var course = await courses.CreateCourseAsync(tutorA, "Tenant A's course", 0, isFree: true);
        // Tutor B's session is scoped to business B; the learner route looks the course up across businesses and would switch to A.
        var response = await tutorB.GetAsync($"/api/learn/courses/{course}", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
