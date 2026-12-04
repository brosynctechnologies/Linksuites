using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Feature switches reach the portals whose tokens carry no business: the parent app (a child's school), the patient portal (a patient's
/// clinic) and the class device (the device's school). "Off for everyone", a business override and a user override (the parent or portal
/// account) all apply there: the route answers 403 feature_off, and <c>GET /api/me/features?business=</c> tells the portal app what to
/// hide, for a business the account is linked to only. Tests that set a rule for everyone put it back to Default before they finish.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class PortalFeatureSwitchTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode} {text}");
        var body = JsonSerializer.Deserialize<JsonElement>(text, ApiFixture.Json);
        return body.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    private async Task<HttpClient> SuperAsync() => (await PlatformAuthTests.PanelAdminAsync(api, PlatformRole.SuperAdmin)).Client;

    private static Task<HttpResponseMessage> SetRuleAsync(HttpClient super, string key, string mode = "Default", Guid[]? businessesOff = null,
        Guid[]? usersOff = null) =>
        super.PutAsJsonAsync($"/api/platform/features/{key}", new { mode, businessesOff, usersOff }, Ct);

    private static async Task<List<string>> OffAsync(HttpClient client, Guid business) =>
        (await Json(await client.GetAsync($"/api/me/features?business={business}", Ct))).GetProperty("off").EnumerateArray().Select(x => x.GetString()!).ToList();

    [Fact]
    public async Task The_parent_app_follows_each_childs_school_and_the_parents_own_override()
    {
        var super = await SuperAsync();
        var kit = new SchoolKit(api);
        var a = await kit.SchoolAsync("Portal Switch School A");
        var b = await kit.SchoolAsync("Portal Switch School B");
        var adaId = await kit.StudentAsync(a, await kit.ClassAsync(a), "Ada");
        var bolaId = await kit.StudentAsync(b, await kit.ClassAsync(b), "Bola");
        var email = $"switch-parent-{Guid.NewGuid():N}@example.com";
        var (parent, parentId) = await kit.ParentAsync(a, await kit.GuardianAsync(a, adaId, "Ngozi Obi", null, email));
        await Json(await parent.PostAsync($"/api/school-invites/{await kit.InviteAsync(b, await kit.GuardianAsync(b, bolaId, "Ngozi Obi", null, email))}/accept", null, Ct));

        Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync($"/api/parent/children/{adaId}/timetable", Ct)).StatusCode);
        Assert.DoesNotContain("school.timetable", await OffAsync(parent, a.TenantId));

        // A business override: School A's timetable is off for its parents; School B's is not.
        await Json(await SetRuleAsync(super, "school.timetable", businessesOff: [a.TenantId]));
        // A user override: this parent's attendance is off, in every school.
        await Json(await SetRuleAsync(super, "school.attendance", usersOff: [parentId]));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await parent.GetAsync($"/api/parent/children/{adaId}/timetable", Ct), HttpStatusCode.Forbidden));
            Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync($"/api/parent/children/{bolaId}/timetable", Ct)).StatusCode);
            Assert.Equal("feature_off", await CodeOf(await parent.GetAsync($"/api/parent/children/{bolaId}/attendance", Ct), HttpStatusCode.Forbidden));
            Assert.Contains("school.timetable", await OffAsync(parent, a.TenantId));
            Assert.DoesNotContain("school.timetable", await OffAsync(parent, b.TenantId));
            Assert.Contains("school.attendance", await OffAsync(parent, b.TenantId));
            // Only a linked school can be asked about: another business answers nothing.
            var other = await kit.SchoolAsync("Portal Switch Unlinked");
            var unlinked = await Json(await parent.GetAsync($"/api/me/features?business={other.TenantId}", Ct));
            Assert.Equal(JsonValueKind.Null, unlinked.GetProperty("product").ValueKind);
            Assert.Empty(unlinked.GetProperty("off").EnumerateArray());
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.timetable"));
            await Json(await SetRuleAsync(super, "school.attendance"));
        }

        // Off for everyone: the parent app itself is closed for every child; the list of children still answers.
        await Json(await SetRuleAsync(super, "school.parent_portal", "Off"));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await parent.GetAsync($"/api/parent/children/{adaId}", Ct), HttpStatusCode.Forbidden));
            Assert.Equal("feature_off", await CodeOf(await parent.GetAsync($"/api/parent/children/{bolaId}/overview", Ct), HttpStatusCode.Forbidden));
            Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync("/api/parent/children", Ct)).StatusCode);
            Assert.Contains("school.parent_portal", await OffAsync(parent, a.TenantId));
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.parent_portal"));
        }
        Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync($"/api/parent/children/{adaId}/timetable", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_patient_portal_follows_the_patients_clinic_and_the_accounts_own_override()
    {
        var super = await SuperAsync();
        var kit = new CareKit(api);
        var clinic = await kit.ClinicAsync("Portal Switch Clinic");
        var patientId = (await kit.PatientAsync(clinic, "Chiamaka", "Eze")).GetProperty("id").GetGuid();
        var (portal, userId) = await kit.PortalAccountAsync(clinic, patientId);
        Assert.Equal(HttpStatusCode.OK, (await portal.GetAsync($"/api/care-portal/patients/{patientId}/appointments", Ct)).StatusCode);

        await Json(await SetRuleAsync(super, "care.appointments", businessesOff: [clinic.TenantId]));
        await Json(await SetRuleAsync(super, "care.billing", usersOff: [userId]));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await portal.GetAsync($"/api/care-portal/patients/{patientId}/appointments", Ct), HttpStatusCode.Forbidden));
            Assert.Equal("feature_off", await CodeOf(await portal.GetAsync($"/api/care-portal/patients/{patientId}/bills", Ct), HttpStatusCode.Forbidden));
            Assert.Equal(HttpStatusCode.OK, (await portal.GetAsync($"/api/care-portal/patients/{patientId}/record", Ct)).StatusCode);
            var off = await OffAsync(portal, clinic.TenantId);
            Assert.Contains("care.appointments", off);
            Assert.Contains("care.billing", off);
        }
        finally
        {
            await Json(await SetRuleAsync(super, "care.appointments"));
            await Json(await SetRuleAsync(super, "care.billing"));
        }

        await Json(await SetRuleAsync(super, "care.portal", "Off"));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await portal.GetAsync($"/api/care-portal/patients/{patientId}/record", Ct), HttpStatusCode.Forbidden));
            Assert.Equal(HttpStatusCode.OK, (await portal.GetAsync("/api/care-portal/patients", Ct)).StatusCode);
            Assert.Contains("care.portal", await OffAsync(portal, clinic.TenantId));
        }
        finally
        {
            await Json(await SetRuleAsync(super, "care.portal"));
        }
        Assert.Equal(HttpStatusCode.OK, (await portal.GetAsync($"/api/care-portal/patients/{patientId}/record", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_class_device_follows_its_school()
    {
        var super = await SuperAsync();
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Portal Switch Device School");
        var levelId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/levels", new { name = "Nursery 1", stage = "Nursery", order = 2, hasStudentLogins = false }, Ct))).GetProperty("id").GetGuid();
        var classId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/classes", new { levelId, arm = "A" }, Ct))).GetProperty("id").GetGuid();
        var adaId = await kit.StudentAsync(school, classId, "Ada");
        await Json(await school.Owner.PutAsJsonAsync($"/api/school/classes/{classId}/device-sign-in", new { enabled = true }, Ct));
        await Json(await school.Owner.PutAsJsonAsync($"/api/school/students/{adaId}/picture-code", new { code = new[] { 3, 1, 4, 1 } }, Ct));
        async Task<string> LinkAsync() => (await Json(await school.Owner.PostAsync($"/api/school/classes/{classId}/device-link", null, Ct))).GetProperty("code").GetString()!;
        var anon = api.CreateClient();
        var device = (await Json(await anon.PostAsJsonAsync("/api/class-device/register", new { code = await LinkAsync() }, Ct))).GetProperty("deviceToken").GetString()!;
        HttpRequestMessage Get(string path, string? pupil = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Class-Device", device);
            if (pupil is not null) request.Headers.Add("X-Pupil-Session", pupil);
            return request;
        }
        var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/class-device/sign-in") { Content = JsonContent.Create(new { studentId = adaId, code = new[] { 3, 1, 4, 1 } }) };
        signIn.Headers.Add("X-Class-Device", device);
        var pupil = (await Json(await anon.SendAsync(signIn, Ct))).GetProperty("pupilToken").GetString()!;
        Assert.True((await Json(await anon.SendAsync(Get("/api/class-device/me", pupil), Ct))).GetProperty("playEnabled").GetBoolean());

        // Play off for this school: the device's Play routes refuse and the device is told Play is off.
        await Json(await SetRuleAsync(super, "school.play", businessesOff: [school.TenantId]));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await anon.SendAsync(Get("/api/class-device/play/high-scores", pupil), Ct), HttpStatusCode.Forbidden));
            Assert.False((await Json(await anon.SendAsync(Get("/api/class-device/me", pupil), Ct))).GetProperty("playEnabled").GetBoolean());
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.play"));
        }

        // Class devices off for this school: the device and registering a new one (with a code made before) both refuse.
        var spare = await LinkAsync();
        await Json(await SetRuleAsync(super, "school.class_devices", businessesOff: [school.TenantId]));
        try
        {
            Assert.Equal("feature_off", await CodeOf(await anon.SendAsync(Get("/api/class-device"), Ct), HttpStatusCode.Forbidden));
            Assert.Equal("feature_off", await CodeOf(await anon.SendAsync(Get("/api/class-device/me", pupil), Ct), HttpStatusCode.Forbidden));
            Assert.Equal("feature_off", await CodeOf(await anon.PostAsJsonAsync("/api/class-device/register", new { code = spare }, Ct), HttpStatusCode.Forbidden));
        }
        finally
        {
            await Json(await SetRuleAsync(super, "school.class_devices"));
        }
        Assert.Equal(HttpStatusCode.OK, (await anon.SendAsync(Get("/api/class-device"), Ct)).StatusCode);
    }
}
