using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4b item 9): nursery logins. The class teacher turns on class device sign-in, sets each pupil's four-picture code and makes a
/// short-lived code that registers the school's device; pupils sign in on that device only, for Play only. Tokens and codes are hashed.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolClassDeviceTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);

    private const string Device = "X-Class-Device";
    private const string Pupil = "X-Pupil-Session";
    private const string Wrong = "That is not the right code. Try again.";
    private const string Locked = "Too many tries. Ask your teacher to help you sign in.";
    private const string BadLink = "This code is not right or has run out. Ask the class teacher for a new one.";
    private static readonly int[] AdaCode = [3, 1, 4, 1];

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode expected)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == r.StatusCode, $"expected {(int)expected}, got {(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private sealed record Setup(SchoolKit.School School, Guid ClassId, Guid OtherClassId, Guid AdaId, Guid BolaId, HttpClient Teacher, HttpClient OtherTeacher, HttpClient Bursar);

    /// <summary>Nursery 1A (class teacher: Teacher) with Ada and Bola, and Nursery 1B (class teacher: OtherTeacher).</summary>
    private async Task<Setup> SetupAsync(string name)
    {
        var school = await kit.SchoolAsync(name);
        var levelId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/levels", new { name = "Nursery 1", stage = "Nursery", order = 2, hasStudentLogins = false }, Ct))).GetProperty("id").GetGuid();
        var classId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/classes", new { levelId, arm = "A" }, Ct))).GetProperty("id").GetGuid();
        var otherClassId = (await Json(await school.Owner.PostAsJsonAsync("/api/school/classes", new { levelId, arm = "B" }, Ct))).GetProperty("id").GetGuid();
        var (teacher, teacherUserId) = await kit.StaffAsync(school, MemberRole.Staff, "Class teacher");
        var (other, otherUserId) = await kit.StaffAsync(school, MemberRole.Staff, "Other teacher");
        var (bursar, _) = await kit.StaffAsync(school, MemberRole.Accountant, "Bursar");
        foreach (var (cls, userId) in new[] { (classId, teacherUserId), (otherClassId, otherUserId) })
        {
            var staffId = await api.WithDbAsync(db => db.StaffProfiles.IgnoreQueryFilters().Where(p => p.UserId == userId && p.TenantId == school.TenantId).Select(p => p.Id).FirstAsync(Ct));
            (await school.Owner.PutAsJsonAsync($"/api/school/classes/{cls}/class-teacher", new { staffId }, Ct)).EnsureSuccessStatusCode();
        }
        var ada = await kit.StudentAsync(school, classId, "Ada");
        var bola = await kit.StudentAsync(school, classId, "Bola");
        return new Setup(school, classId, otherClassId, ada, bola, teacher, other, bursar);
    }

    private static HttpRequestMessage DeviceRequest(HttpMethod method, string path, string? device, string? pupil = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (device is not null) request.Headers.Add(Device, device);
        if (pupil is not null) request.Headers.Add(Pupil, pupil);
        return request;
    }

    /// <summary>Turns sign-in on, sets Ada's code, makes a link and registers a device: the device token.</summary>
    private async Task<string> DeviceAsync(Setup s, HttpClient? anon = null)
    {
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/classes/{s.ClassId}/device-sign-in", new { enabled = true }, Ct));
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = AdaCode }, Ct));
        var link = await Json(await s.Teacher.PostAsync($"/api/school/classes/{s.ClassId}/device-link", null, Ct));
        var registered = await Json(await (anon ?? api.CreateClient()).PostAsJsonAsync("/api/class-device/register", new { code = link.GetProperty("code").GetString(), label = "Blue tablet" }, Ct));
        return registered.GetProperty("deviceToken").GetString()!;
    }

    private async Task<string> SignInAsync(string device, Guid studentId, int[] code)
    {
        var client = api.CreateClient();
        return (await Json(await client.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId, code }), Ct)))
            .GetProperty("pupilToken").GetString()!;
    }

    [Fact]
    public async Task Only_the_class_teacher_or_leadership_runs_device_sign_in_for_a_class_without_logins()
    {
        var s = await SetupAsync("Device Access School");
        var path = $"/api/school/classes/{s.ClassId}/device-sign-in";
        await ProblemAsync(await s.OtherTeacher.GetAsync(path, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await s.OtherTeacher.PutAsJsonAsync(path, new { enabled = true }, Ct), HttpStatusCode.NotFound);
        Assert.Equal("The bursar does not manage class devices.", (await ProblemAsync(await s.Bursar.GetAsync(path, Ct), HttpStatusCode.Forbidden)).GetProperty("detail").GetString());
        await ProblemAsync(await s.OtherTeacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = AdaCode }, Ct), HttpStatusCode.NotFound);

        var off = await Json(await s.Teacher.GetAsync(path, Ct));
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.True(off.GetProperty("allowed").GetBoolean());
        Assert.Equal(2, off.GetProperty("pupils").GetArrayLength());
        Assert.Equal("device_sign_in_off", (await ProblemAsync(await s.Teacher.PostAsync($"/api/school/classes/{s.ClassId}/device-link", null, Ct), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        var on = await Json(await s.Teacher.PutAsJsonAsync(path, new { enabled = true }, Ct));
        Assert.True(on.GetProperty("enabled").GetBoolean());
        await Json(await s.School.Owner.GetAsync(path, Ct));

        // Codes: exactly four symbols, each 0 to 9.
        foreach (var bad in new object[] { new[] { 1, 2, 3 }, new[] { 1, 2, 3, 10 }, new[] { -1, 2, 3, 4 }, Array.Empty<int>() })
            await ProblemAsync(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = bad }, Ct), HttpStatusCode.BadRequest);
        Assert.True((await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = AdaCode }, Ct))).GetProperty("hasCode").GetBoolean());
        var hash = await api.WithDbAsync(db => db.PupilSignInCodes.IgnoreQueryFilters().Where(p => p.StudentId == s.AdaId).Select(p => p.CodeHash).SingleAsync(Ct));
        Assert.DoesNotContain("3141", hash);

        // A class whose level has student logins (JSS) is not for device sign-in.
        var jss = await kit.ClassAsync(s.School);
        Assert.False((await Json(await s.School.Owner.GetAsync($"/api/school/classes/{jss}/device-sign-in", Ct))).GetProperty("allowed").GetBoolean());
        await ProblemAsync(await s.School.Owner.PutAsJsonAsync($"/api/school/classes/{jss}/device-sign-in", new { enabled = true }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_device_registers_once_with_a_short_lived_code_and_its_token_is_kept_hashed()
    {
        var s = await SetupAsync("Device Register School");
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/classes/{s.ClassId}/device-sign-in", new { enabled = true }, Ct));
        var link = await Json(await s.Teacher.PostAsync($"/api/school/classes/{s.ClassId}/device-link", null, Ct));
        var code = link.GetProperty("code").GetString()!;
        Assert.Equal(8, code.Length);
        Assert.True(link.GetProperty("expiresAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow.AddMinutes(11));
        var anon = api.CreateClient();

        Assert.Equal(BadLink, (await ProblemAsync(await anon.PostAsJsonAsync("/api/class-device/register", new { code = "ZZZZZZZZ" }, Ct), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());
        var registered = await Json(await anon.PostAsJsonAsync("/api/class-device/register", new { code = code.ToLowerInvariant().Insert(4, "-") }, Ct));
        var token = registered.GetProperty("deviceToken").GetString()!;
        Assert.Equal("Nursery 1A", registered.GetProperty("className").GetString());
        Assert.True(registered.GetProperty("expiresAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow.AddDays(7).AddMinutes(1));
        // Single use.
        Assert.Equal(BadLink, (await ProblemAsync(await anon.PostAsJsonAsync("/api/class-device/register", new { code }, Ct), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());

        var stored = await api.WithDbAsync(db => db.ClassDevices.IgnoreQueryFilters().Where(d => d.ClassId == s.ClassId).SingleAsync(Ct));
        Assert.NotEqual(token, stored.TokenHash);
        Assert.DoesNotContain(code, await api.WithDbAsync(db => db.ClassDeviceLinks.IgnoreQueryFilters().Where(l => l.ClassId == s.ClassId).Select(l => l.CodeHash).SingleAsync(Ct)));

        // An expired code is refused like a wrong one.
        var late = await Json(await s.Teacher.PostAsync($"/api/school/classes/{s.ClassId}/device-link", null, Ct));
        await api.WithDbAsync(db => db.ClassDeviceLinks.IgnoreQueryFilters().Where(l => l.ClassId == s.ClassId && l.UsedAt == null)
            .ExecuteUpdateAsync(x => x.SetProperty(l => l.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        await ProblemAsync(await anon.PostAsJsonAsync("/api/class-device/register", new { code = late.GetProperty("code").GetString() }, Ct), HttpStatusCode.BadRequest);

        // The settings list the live device; the class grid works with the token only.
        var settings = await Json(await s.Teacher.GetAsync($"/api/school/classes/{s.ClassId}/device-sign-in", Ct));
        Assert.Equal(stored.Id, Assert.Single(settings.GetProperty("devices").EnumerateArray()).GetProperty("id").GetGuid());
        await ProblemAsync(await anon.GetAsync("/api/class-device", Ct), HttpStatusCode.Unauthorized);
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", "not-a-token"), Ct), HttpStatusCode.Unauthorized);
        await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", token), Ct));
    }

    [Fact]
    public async Task Pupils_sign_in_with_their_picture_code_and_are_locked_out_after_five_wrong_tries()
    {
        var s = await SetupAsync("Device Pupil School");
        var device = await DeviceAsync(s);
        var anon = api.CreateClient();

        // The grid lists pupils who have a code, first names only.
        var gridRaw = await (await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct)).Content.ReadAsStringAsync(Ct);
        var grid = JsonDocument.Parse(gridRaw).RootElement;
        var only = Assert.Single(grid.GetProperty("pupils").EnumerateArray());
        Assert.Equal("Ada", only.GetProperty("firstName").GetString());
        Assert.DoesNotContain("Obi", gridRaw);
        Assert.DoesNotContain("Bola", gridRaw);

        // Bola has no code: refused the same way as a wrong code.
        Assert.Equal(Wrong, (await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = s.BolaId, code = AdaCode }), Ct), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());

        for (var i = 0; i < 4; i++)
            Assert.Equal(Wrong, (await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = s.AdaId, code = new[] { 0, 0, 0, 0 } }), Ct), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());
        var fifth = await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = s.AdaId, code = new[] { 0, 0, 0, 0 } }), Ct), HttpStatusCode.Conflict);
        Assert.Equal(Locked, fifth.GetProperty("detail").GetString());
        Assert.Equal("pupil_locked", fifth.GetProperty("code").GetString());
        // Locked: even the right code waits.
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = s.AdaId, code = AdaCode }), Ct), HttpStatusCode.Conflict);
        var settings = await Json(await s.Teacher.GetAsync($"/api/school/classes/{s.ClassId}/device-sign-in", Ct));
        Assert.NotEqual(JsonValueKind.Null, settings.GetProperty("pupils").EnumerateArray().Single(p => p.GetProperty("firstName").GetString() == "Ada").GetProperty("lockedUntil").ValueKind);

        // The teacher sets the code again, which clears the lock.
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = AdaCode }, Ct));
        var signedIn = await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = s.AdaId, code = AdaCode }), Ct));
        Assert.Equal("Ada", signedIn.GetProperty("firstName").GetString());
        var pupil = signedIn.GetProperty("pupilToken").GetString()!;
        Assert.True(signedIn.GetProperty("expiresAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow.AddMinutes(61));

        var me = await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, pupil), Ct));
        Assert.Equal("Ada", me.GetProperty("firstName").GetString());
        Assert.Equal("Nursery 1A", me.GetProperty("className").GetString());
        var search = await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/play/word-search", device, pupil), Ct));
        Assert.Contains("BALL", search.GetProperty("words").EnumerateArray().Select(w => w.GetString()));
        Assert.NotEqual(pupil, await api.WithDbAsync(db => db.PupilSessions.IgnoreQueryFilters().Where(p => p.StudentId == s.AdaId).Select(p => p.TokenHash).SingleAsync(Ct)));

        // Signing out ends the pupil session; the device stays.
        Assert.Equal(HttpStatusCode.NoContent, (await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-out", device, pupil), Ct)).StatusCode);
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, pupil), Ct), HttpStatusCode.Unauthorized);
        await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct));
    }

    private Task<HttpResponseMessage> TryCodeAsync(string device, Guid studentId, int[] code) =>
        api.CreateClient().SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId, code }), Ct);

    [Fact]
    public async Task Too_many_wrong_codes_on_one_device_sign_it_out_and_tell_the_class_teacher()
    {
        var s = await SetupAsync("Device Budget School");
        var device = await DeviceAsync(s);
        var pupils = new List<Guid> { s.AdaId, s.BolaId, await kit.StudentAsync(s.School, s.ClassId, "Chidi"), await kit.StudentAsync(s.School, s.ClassId, "Dayo") };
        foreach (var p in pupils) await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{p}/picture-code", new { code = AdaCode }, Ct));

        // Five wrong codes lock each pupil; across pupils the device keeps count.
        var failures = 0;
        foreach (var p in pupils)
            for (var i = 0; i < Saas.Application.School.ClassDeviceService.MaxFailures && failures < Saas.Application.School.ClassDeviceService.DeviceFailureBudget - 1; i++, failures++)
                Assert.True((await TryCodeAsync(device, p, [0, 0, 0, 0])).StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
        Assert.Equal(Saas.Application.School.ClassDeviceService.DeviceFailureBudget - 1, failures);
        await Json(await api.CreateClient().SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct)); // still signed in

        // The budget's last wrong code signs the device out, and the class teacher is told in the app.
        var last = await ProblemAsync(await TryCodeAsync(device, pupils[^1], [0, 0, 0, 0]), HttpStatusCode.Unauthorized);
        Assert.Equal("device_signed_out", last.GetProperty("code").GetString());
        await ProblemAsync(await api.CreateClient().SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct), HttpStatusCode.Unauthorized);
        Assert.NotNull(await api.WithDbAsync(db => db.ClassDevices.IgnoreQueryFilters().Where(d => d.ClassId == s.ClassId).Select(d => d.EndedAt).SingleAsync(Ct)));
        var told = await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters()
            .Where(n => n.TenantId == s.School.TenantId && n.Kind == "school.class_device_signed_out").ToListAsync(Ct));
        Assert.NotEmpty(told);
        Assert.All(told, n => Assert.StartsWith("/app/class-devices", n.Link));
    }

    [Fact]
    public async Task After_a_second_lockout_the_teacher_must_set_a_new_code()
    {
        var s = await SetupAsync("Device Escalation School");
        var device = await DeviceAsync(s);
        Task ExpireLockAsync() => api.WithDbAsync(db => db.PupilSignInCodes.IgnoreQueryFilters().Where(p => p.StudentId == s.AdaId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.LockedUntil, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        async Task LockOutAsync()
        {
            for (var i = 0; i < 4; i++) await ProblemAsync(await TryCodeAsync(device, s.AdaId, [0, 0, 0, 0]), HttpStatusCode.BadRequest);
            await ProblemAsync(await TryCodeAsync(device, s.AdaId, [0, 0, 0, 0]), HttpStatusCode.Conflict);
        }

        // First lockout: it runs out by itself.
        await LockOutAsync();
        await ExpireLockAsync();
        // Second lockout: running out is not enough, the right code is refused until the teacher sets a new one.
        await LockOutAsync();
        await ExpireLockAsync();
        Assert.Equal("pupil_locked", (await ProblemAsync(await TryCodeAsync(device, s.AdaId, AdaCode), HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var ada = (await Json(await s.Teacher.GetAsync($"/api/school/classes/{s.ClassId}/device-sign-in", Ct))).GetProperty("pupils").EnumerateArray()
            .Single(p => p.GetProperty("firstName").GetString() == "Ada");
        Assert.True(ada.GetProperty("needsNewCode").GetBoolean());

        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.AdaId}/picture-code", new { code = AdaCode }, Ct));
        await SignInAsync(device, s.AdaId, AdaCode);
        Assert.Equal(0, await api.WithDbAsync(db => db.PupilSignInCodes.IgnoreQueryFilters().Where(p => p.StudentId == s.AdaId).Select(p => p.Lockouts).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Nothing_works_outside_the_registered_device_and_the_teacher_can_end_it()
    {
        var s = await SetupAsync("Device Bound School");
        var device = await DeviceAsync(s);
        var pupil = await SignInAsync(device, s.AdaId, AdaCode);
        var anon = api.CreateClient();

        // The pupil token alone, with another device's token, or as a bearer token: refused.
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", null, pupil), Ct), HttpStatusCode.Unauthorized);
        var link = await Json(await s.Teacher.PostAsync($"/api/school/classes/{s.ClassId}/device-link", null, Ct));
        var second = (await Json(await anon.PostAsJsonAsync("/api/class-device/register", new { code = link.GetProperty("code").GetString() }, Ct))).GetProperty("deviceToken").GetString()!;
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", second, pupil), Ct), HttpStatusCode.Unauthorized);
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/play/word-search", device, device), Ct), HttpStatusCode.Unauthorized);
        var bearer = api.CreateClient();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pupil);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync("/api/student/play/word-search", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync("/api/school/students", Ct)).StatusCode);

        // A student's or a parent's own token does not open the class device routes.
        var studentClient = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, await kit.ClassAsync(s.School), "Chidi"));
        await ProblemAsync(await studentClient.GetAsync("/api/class-device/me", Ct), HttpStatusCode.Unauthorized);
        await ProblemAsync(await studentClient.GetAsync("/api/class-device/play/word-search", Ct), HttpStatusCode.Unauthorized);

        // A pupil who moves class can no longer use the session.
        var bolaCode = new[] { 9, 9, 9, 9 };
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/students/{s.BolaId}/picture-code", new { code = bolaCode }, Ct));
        var bola = await SignInAsync(device, s.BolaId, bolaCode); // ends Ada's session on this device (one child at a time)
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, pupil), Ct), HttpStatusCode.Unauthorized);
        await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, bola), Ct));
        await api.WithDbAsync(db => db.Enrolments.IgnoreQueryFilters().Where(e => e.StudentId == s.BolaId)
            .ExecuteUpdateAsync(x => x.SetProperty(e => e.ClassId, s.OtherClassId), Ct));
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, bola), Ct), HttpStatusCode.Unauthorized);

        // The teacher ends the device: its token and every pupil session on it stop at once. Another teacher can't.
        var deviceId = await api.WithDbAsync(db => db.ClassDevices.IgnoreQueryFilters().Where(d => d.ClassId == s.ClassId).OrderBy(d => d.CreatedAt).Select(d => d.Id).FirstAsync(Ct));
        var ada = await SignInAsync(device, s.AdaId, AdaCode);
        await ProblemAsync(await s.OtherTeacher.PostAsync($"/api/school/class-devices/{deviceId}/end", null, Ct), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Bursar.PostAsync($"/api/school/class-devices/{deviceId}/end", null, Ct)).StatusCode);
        await Json(await s.Teacher.PostAsync($"/api/school/class-devices/{deviceId}/end", null, Ct));
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct), HttpStatusCode.Unauthorized);
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, ada), Ct), HttpStatusCode.Unauthorized);
        await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", second), Ct));

        // Turning the class off ends every device; an expired device is refused too.
        await Json(await s.Teacher.PutAsJsonAsync($"/api/school/classes/{s.ClassId}/device-sign-in", new { enabled = false }, Ct));
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", second), Ct), HttpStatusCode.Unauthorized);
        var third = await DeviceAsync(s);
        await api.WithDbAsync(db => db.ClassDevices.IgnoreQueryFilters().Where(d => d.ClassId == s.ClassId && d.EndedAt == null)
            .ExecuteUpdateAsync(x => x.SetProperty(d => d.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", third), Ct), HttpStatusCode.Unauthorized);
    }

    /// <summary>Every class device route, found from the app's own routes: no device token is 401 (register takes none and refuses the code).</summary>
    [Fact]
    public async Task Every_class_device_route_needs_the_device_token_whatever_else_is_sent()
    {
        _ = api.CreateClient();
        var routes = api.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } p && p.StartsWith("/api/class-device"))
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Pattern: e.RoutePattern.RawText!)))
            .Distinct().ToList();
        Assert.True(routes.Count >= 6, string.Join(", ", routes));

        var s = await SetupAsync("Device Routes School");
        var student = await kit.StudentLoginAsync(s.School, await kit.StudentAsync(s.School, await kit.ClassAsync(s.School), "Chidi"));
        var guardian = await kit.GuardianAsync(s.School, s.AdaId, "Ngozi Obi", "08031234567", $"guardian-{Guid.NewGuid():N}@example.com");
        var (parent, _) = await kit.ParentAsync(s.School, guardian);
        var failures = new List<string>();
        foreach (var (method, pattern) in routes)
        {
            var path = pattern.Replace("{id:guid}", Guid.NewGuid().ToString());
            foreach (var (who, client) in new[] { ("anonymous", api.CreateClient()), ("staff", s.School.Owner), ("student", student), ("parent", parent) })
            {
                var response = await client.SendAsync(DeviceRequest(new HttpMethod(method), path, null, null, method is "POST" or "PUT" ? new { } : null), Ct);
                var want = pattern.EndsWith("/register") ? HttpStatusCode.BadRequest : HttpStatusCode.Unauthorized;
                if (response.StatusCode != want) failures.Add($"{who} {method} {pattern} → {(int)response.StatusCode}, expected {(int)want}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public async Task A_device_reaches_only_its_own_class_and_school_and_play_off_closes_play()
    {
        var a = await SetupAsync("Device School A");
        var b = await SetupAsync("Device School B");
        var device = await DeviceAsync(a);
        var anon = api.CreateClient();
        await Json(await b.Teacher.PutAsJsonAsync($"/api/school/classes/{b.ClassId}/device-sign-in", new { enabled = true }, Ct));
        await Json(await b.Teacher.PutAsJsonAsync($"/api/school/students/{b.AdaId}/picture-code", new { code = AdaCode }, Ct));

        // School B's pupil, with her right code, on school A's device: refused like a wrong code.
        Assert.Equal(Wrong, (await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = b.AdaId, code = AdaCode }), Ct), HttpStatusCode.BadRequest)).GetProperty("detail").GetString());
        // A pupil of another class of the same school: the same.
        var other = await kit.StudentAsync(a.School, a.OtherClassId, "Dayo");
        await Json(await a.School.Owner.PutAsJsonAsync($"/api/school/students/{other}/picture-code", new { code = AdaCode }, Ct));
        await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Post, "/api/class-device/sign-in", device, body: new { studentId = other, code = AdaCode }), Ct), HttpStatusCode.BadRequest);
        // School B's staff can't end school A's device.
        var deviceId = await api.WithDbAsync(db => db.ClassDevices.IgnoreQueryFilters().Where(d => d.ClassId == a.ClassId).Select(d => d.Id).SingleAsync(Ct));
        await ProblemAsync(await b.School.Owner.PostAsync($"/api/school/class-devices/{deviceId}/end", null, Ct), HttpStatusCode.NotFound);

        var pupil = await SignInAsync(device, a.AdaId, AdaCode);
        await Json(await a.School.Owner.PutAsJsonAsync("/api/school/settings/play", new { enabled = false }, Ct));
        Assert.Equal("play_off", (await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/play/word-search", device, pupil), Ct), HttpStatusCode.NotFound)).GetProperty("code").GetString());
        Assert.False((await Json(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device/me", device, pupil), Ct))).GetProperty("playEnabled").GetBoolean());

        // A suspended school's device stops.
        await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == a.School.TenantId).ExecuteUpdateAsync(x => x.SetProperty(t => t.Status, TenantStatus.Suspended), Ct));
        try
        {
            await ProblemAsync(await anon.SendAsync(DeviceRequest(HttpMethod.Get, "/api/class-device", device), Ct), HttpStatusCode.Unauthorized);
        }
        finally
        {
            await api.WithDbAsync(db => db.Tenants.Where(t => t.Id == a.School.TenantId).ExecuteUpdateAsync(x => x.SetProperty(t => t.Status, TenantStatus.Active), Ct));
        }
    }
}
