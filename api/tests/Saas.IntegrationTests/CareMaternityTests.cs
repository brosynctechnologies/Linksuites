using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Care;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4, CareLink module 4c item 4: maternity. Pregnancies and the antenatal card (gestation from the LMP or EDD, fundal height, foetal
/// heart rate, blood pressure, weight, urinalysis, notes), risk flags that notify the patient's doctors as critical vitals do, the delivery
/// record and postnatal checks, all through the record guard and the clinical role rules (nurses stand for midwives), the portal's card
/// after a doctor's review, and tenant isolation.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class CareMaternityTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly CareKit kit = new(api);
    private static DateOnly Today => CareCalendar.Today(DateTimeOffset.UtcNow);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage r, HttpStatusCode status, string? code = null, string? field = null)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        if (code is null && field is null) return;
        var body = JsonDocument.Parse(text).RootElement;
        if (code is not null) Assert.Equal(code, body.GetProperty("code").GetString());
        if (field is not null) Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), $"no error on {field}: {text}");
    }

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? reason = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (reason is not null) request.Headers.Add(RecordGuard.ReasonHeader, Uri.EscapeDataString(reason));
        return client.SendAsync(request, Ct);
    }

    private sealed record World(CareKit.Clinic Clinic, Guid OwnerId, HttpClient Doctor, Guid DoctorId, HttpClient Midwife, Guid MidwifeId, Guid PatientId);

    /// <summary>A clinic with a doctor and a midwife (a nurse) both caring for a female patient (visit doctor and triage nurse).</summary>
    private async Task<World> WorldAsync(string name)
    {
        var clinic = await kit.ClinicAsync(name);
        var ownerId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == clinic.TenantId && m.Role == MemberRole.Owner).Select(m => m.UserId).FirstAsync(Ct));
        var (doctor, doctorId) = await kit.StaffAsync(clinic, "Doctor");
        var (midwife, midwifeId) = await kit.StaffAsync(clinic, "Nurse");
        var patientId = Id(await kit.PatientAsync(clinic, "Amaka", "Okafor", "1994-03-02"));
        await kit.AssignAsync(clinic, patientId, doctorId);
        await kit.AssignAsync(clinic, patientId, midwifeId, CareAssignmentKind.TriageNurse);
        return new World(clinic, ownerId, doctor, doctorId, midwife, midwifeId, patientId);
    }

    private async Task<Guid> BookAsync(World w, DateOnly? lmp = null) =>
        Id(await Json(await w.Midwife.PostAsJsonAsync($"/api/care/patients/{w.PatientId}/pregnancies",
            new { lmp = lmp ?? Today.AddDays(-196), gravida = 2, parity = 1, notes = "Matbooking previous caesarean" }, Ct)));

    private Task<int> NoticesAsync(Guid userId) =>
        api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().CountAsync(n => n.UserId == userId && n.Kind == CareNotices.MaternityRisk, Ct));

    private Task<List<RecordAccess>> LogAsync(Guid patientId) =>
        api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().Where(a => a.PatientId == patientId && a.Area == "maternity").OrderBy(a => a.At).ToListAsync(Ct));

    [Fact]
    public async Task Antenatal_card_computes_gestation_flags_risks_and_notifies_the_doctor()
    {
        var w = await WorldAsync("Maternity Card Clinic");
        var lmp = Today.AddDays(-196); // 28 weeks today
        var pregnancyId = await BookAsync(w, lmp);
        var card = await Json(await w.Midwife.GetAsync($"/api/care/pregnancies/{pregnancyId}", Ct));
        Assert.Equal((lmp.AddDays(280).ToString("yyyy-MM-dd"), 196, "28w 0d", "Active", "Matbooking previous caesarean"),
            (card.GetProperty("edd").GetString(), card.GetProperty("gestationDays").GetInt32(), card.GetProperty("gestation").GetString(),
                card.GetProperty("status").GetString(), card.GetProperty("notes").GetString()));

        // A normal visit: no flags, nobody told.
        card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new
        {
            visitDate = Today.AddDays(-14), fundalHeightCm = 26m, foetalHeartRate = 140, systolic = 118, diastolic = 74, weightKg = 68.5m,
            urinalysis = "Matprotein nil", notes = "Matnote well",
        }, Ct));
        var first = card.GetProperty("visits")[0];
        Assert.Equal((182, "26w 0d", 0), (first.GetProperty("gestationDays").GetInt32(), first.GetProperty("gestation").GetString(), first.GetProperty("flags").GetArrayLength()));
        Assert.Equal(0, await NoticesAsync(w.DoctorId));

        // BP 145/92 and a slow foetal heart: flagged, and the doctor caring for her is told (not the midwife who took it), with no value.
        card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits",
            new { fundalHeightCm = 22m, foetalHeartRate = 100, systolic = 145, diastolic = 92 }, Ct));
        var flags = card.GetProperty("visits")[1].GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.Equal([MaternityRules.HighBp, MaternityRules.FoetalHeart, MaternityRules.FundalHeight], flags);
        Assert.Contains(MaternityRules.HighBp, card.GetProperty("riskFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(1, await NoticesAsync(w.DoctorId));
        Assert.Equal(0, await NoticesAsync(w.MidwifeId));
        var notice = await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().FirstAsync(n => n.UserId == w.DoctorId && n.Kind == CareNotices.MaternityRisk, Ct));
        Assert.Equal(CareNotices.MaternityRiskText, notice.Body);
        Assert.DoesNotContain("145", notice.Body + notice.Title + notice.Link);
        // 160/110 is severe.
        card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 150, diastolic = 112 }, Ct));
        Assert.Equal([MaternityRules.SevereBp], card.GetProperty("visits")[2].GetProperty("flags").EnumerateArray().Select(f => f.GetString()));

        // Free text is encrypted at rest; every read and write is on the access log as maternity.
        var raw = await api.WithDbAsync(db => db.Database.SqlQuery<string>(
            $"SELECT coalesce(notes, '') || ' ' || coalesce(urinalysis, '') AS \"Value\" FROM antenatal_visits WHERE pregnancy_id = {pregnancyId}").ToListAsync(Ct));
        Assert.DoesNotContain(raw, r => r.Contains("Matnote") || r.Contains("Matprotein"));
        Assert.True((await LogAsync(w.PatientId)).Count >= 5);
        Assert.All(await LogAsync(w.PatientId), a => Assert.False(a.Emergency));

        // Out-of-range readings and dates are field errors; a visit in the future too.
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { foetalHeartRate = 20 }, Ct), HttpStatusCode.BadRequest, field: "foetalHeartRate");
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { visitDate = Today.AddDays(1) }, Ct), HttpStatusCode.BadRequest, field: "visitDate");
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { visitDate = lmp.AddDays(-10) }, Ct), HttpStatusCode.BadRequest, field: "visitDate");

        // One active pregnancy at a time; a male patient has none; the list shows the flags.
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/patients/{w.PatientId}/pregnancies", new { edd = Today.AddDays(100) }, Ct), HttpStatusCode.Conflict, "pregnancy_active");
        var list = await Json(await w.Doctor.GetAsync($"/api/care/patients/{w.PatientId}/pregnancies", Ct));
        Assert.Equal(3, Assert.Single(list.EnumerateArray()).GetProperty("visits").GetInt32());
        var man = Id(await kit.PatientAsync(w.Clinic, "Tunde", "Okafor", sex: "Male"));
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/patients/{man}/pregnancies", new { edd = Today.AddDays(100) }, Ct), HttpStatusCode.Conflict, "not_female");
        var second = Id(await kit.PatientAsync(w.Clinic, "Chioma", "Okafor"));
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/patients/{second}/pregnancies", new { }, Ct), HttpStatusCode.BadRequest, field: "edd");
    }

    [Fact]
    public async Task Maternity_is_clinical_and_goes_through_the_record_guard()
    {
        var w = await WorldAsync("Maternity Guard Clinic");
        var pregnancyId = await BookAsync(w);
        var (desk, _) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        var (cashier, _) = await kit.StaffAsync(w.Clinic, "Cashier");
        var (admin, _) = await kit.StaffAsync(w.Clinic, "Admin");
        var (lab, _) = await kit.StaffAsync(w.Clinic, "LabScientist");
        foreach (var client in new[] { desk, cashier, admin, lab })
        {
            await AssertProblemAsync(await client.GetAsync($"/api/care/pregnancies/{pregnancyId}", Ct), HttpStatusCode.Forbidden);
            await AssertProblemAsync(await client.GetAsync($"/api/care/patients/{w.PatientId}/pregnancies", Ct), HttpStatusCode.Forbidden);
            await AssertProblemAsync(await client.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 120 }, Ct), HttpStatusCode.Forbidden);
            // 403 before the lookup: a made-up id is refused the same way.
            await AssertProblemAsync(await client.GetAsync($"/api/care/pregnancies/{Guid.NewGuid()}", Ct), HttpStatusCode.Forbidden);
        }

        // A doctor not caring for her needs a reason (an emergency open: logged, the director told once).
        var (stranger, strangerId) = await kit.StaffAsync(w.Clinic, "Doctor");
        await AssertProblemAsync(await stranger.GetAsync($"/api/care/pregnancies/{pregnancyId}", Ct), HttpStatusCode.Conflict, "emergency_reason_required");
        await AssertProblemAsync(await stranger.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 120 }, Ct), HttpStatusCode.Conflict, "emergency_reason_required");
        await Json(await SendAsync(stranger, HttpMethod.Get, $"/api/care/pregnancies/{pregnancyId}", reason: "Called to labour ward"));
        var emergency = Assert.Single(await LogAsync(w.PatientId), a => a.Emergency);
        Assert.Equal(strangerId, emergency.StaffUserId);
        Assert.Equal(1, await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().CountAsync(n => n.UserId == w.OwnerId && n.Kind == "care.emergency_access", Ct)));

        // Only doctors review a visit (not the midwife).
        var visitId = Id((await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 118, diastolic = 70 }, Ct)))
            .GetProperty("visits")[0]);
        await AssertProblemAsync(await w.Midwife.PostAsync($"/api/care/antenatal-visits/{visitId}/review", null, Ct), HttpStatusCode.Forbidden);

        // Another clinic's ids are not found, even for its medical director.
        var other = await kit.ClinicAsync("Maternity Other Clinic");
        await AssertProblemAsync(await other.Owner.GetAsync($"/api/care/pregnancies/{pregnancyId}", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await other.Owner.GetAsync($"/api/care/patients/{w.PatientId}/pregnancies", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await other.Owner.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 120 }, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await other.Owner.PostAsync($"/api/care/antenatal-visits/{visitId}/review", null, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await other.Owner.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/delivery",
            new { deliveredAt = DateTimeOffset.UtcNow, mode = "Vaginal", babies = new[] { new { sex = "Female", outcome = "LiveBirth" } } }, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await other.Owner.PostAsJsonAsync($"/api/care/patients/{w.PatientId}/pregnancies", new { edd = Today.AddDays(100) }, Ct), HttpStatusCode.NotFound);
        Assert.Single(await api.WithDbAsync(db => db.AntenatalVisits.IgnoreQueryFilters().Where(v => v.PregnancyId == pregnancyId).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Portal_shows_the_mother_reviewed_visits_only()
    {
        var w = await WorldAsync("Maternity Portal Clinic");
        var pregnancyId = await BookAsync(w);
        var card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits",
            new { visitDate = Today.AddDays(-7), fundalHeightCm = 27m, foetalHeartRate = 144, systolic = 112, diastolic = 70, urinalysis = "Matprotein trace", notes = "Matreviewed note" }, Ct));
        await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 116, diastolic = 72, notes = "Matunreviewed note" }, Ct));
        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        var path = $"/api/care-portal/patients/{w.PatientId}/antenatal";

        Assert.Empty((await Json(await portal.GetAsync(path, Ct))).EnumerateArray()); // nothing reviewed yet
        card = await Json(await w.Doctor.PostAsync($"/api/care/antenatal-visits/{Id(card.GetProperty("visits")[0])}/review", null, Ct));
        Assert.Equal("Doctor Staff", card.GetProperty("visits")[0].GetProperty("reviewedByName").GetString());
        var body = await (await portal.GetAsync(path, Ct)).Content.ReadAsStringAsync(Ct);
        var mine = Assert.Single(JsonDocument.Parse(body).RootElement.EnumerateArray());
        var visit = Assert.Single(mine.GetProperty("visits").EnumerateArray());
        Assert.Equal(144, visit.GetProperty("foetalHeartRate").GetInt32());
        Assert.False(string.IsNullOrEmpty(visit.GetProperty("gestation").GetString()));
        // Measurements, dates and flags only: the clinicians' free-text notes and the urinalysis stay in the clinic.
        Assert.False(visit.TryGetProperty("notes", out _));
        Assert.False(visit.TryGetProperty("urinalysis", out _));
        Assert.DoesNotContain("Matreviewed", body);
        Assert.DoesNotContain("Matprotein", body);
        Assert.DoesNotContain("Matunreviewed", body);
        Assert.DoesNotContain("Matbooking", body); // booking notes stay in the clinic
        Assert.DoesNotContain(w.DoctorId.ToString(), body);
        // A portal read on her access log; another account not linked to her gets 404.
        Assert.Contains(await LogAsync(w.PatientId), a => a.Portal);
        var stranger = (await kit.PortalAccountAsync(w.Clinic, Id(await kit.PatientAsync(w.Clinic, "Other", "Mother")))).Client;
        await AssertProblemAsync(await stranger.GetAsync(path, Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Delivery_then_postnatal_checks_close_the_pregnancy()
    {
        var w = await WorldAsync("Maternity Delivery Clinic");
        var pregnancyId = await BookAsync(w, Today.AddDays(-273));
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/postnatal-checks", new { systolic = 120 }, Ct), HttpStatusCode.Conflict, "not_delivered");

        var delivery = new
        {
            deliveredAt = DateTimeOffset.UtcNow.AddMinutes(-5), mode = "Caesarean", motherCondition = "Matstable mother", notes = "Matdelivery note",
            babies = new[]
            {
                new { sex = "Female", weightGrams = 2900, apgar1 = 8, apgar5 = 9, outcome = "LiveBirth" },
                new { sex = "Male", weightGrams = 2600, apgar1 = 7, apgar5 = 9, outcome = "LiveBirth" },
            },
        };
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/delivery",
            new { delivery.deliveredAt, mode = "Vaginal", babies = new[] { new { sex = "Female", apgar1 = 11, outcome = "LiveBirth" } } }, Ct), HttpStatusCode.BadRequest, field: "babies");
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/delivery",
            new { deliveredAt = DateTimeOffset.UtcNow.AddDays(1), mode = "Vaginal", babies = new[] { new { sex = "Female", outcome = "LiveBirth" } } }, Ct), HttpStatusCode.BadRequest, field: "deliveredAt");
        var card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/delivery", delivery, Ct));
        Assert.Equal(("Delivered", "Caesarean", 2, "Matstable mother"), (card.GetProperty("status").GetString(), card.GetProperty("delivery").GetProperty("mode").GetString(),
            card.GetProperty("delivery").GetProperty("babies").GetArrayLength(), card.GetProperty("delivery").GetProperty("motherCondition").GetString()));
        Assert.Equal(JsonValueKind.Null, card.GetProperty("gestationDays").ValueKind);
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/delivery", delivery, Ct), HttpStatusCode.Conflict, "pregnancy_closed");
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 120 }, Ct), HttpStatusCode.Conflict, "pregnancy_closed");

        // A postnatal fever is a risk: the doctor is told.
        card = await Json(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/postnatal-checks",
            new { systolic = 124, diastolic = 80, temperatureC = 38.4m, motherNotes = "Matlochia normal", babyNotes = "Matfeeding well" }, Ct));
        var check = Assert.Single(card.GetProperty("postnatalChecks").EnumerateArray());
        Assert.Equal((Today.DayNumber - CareCalendar.Today(delivery.deliveredAt).DayNumber, MaternityRules.Fever), (check.GetProperty("daysAfterDelivery").GetInt32(), check.GetProperty("flags")[0].GetString()));
        Assert.Equal(1, await NoticesAsync(w.DoctorId));
        await AssertProblemAsync(await w.Midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/postnatal-checks", new { checkDate = Today.AddDays(-30) }, Ct),
            HttpStatusCode.BadRequest, field: "checkDate");

        // A new pregnancy can be booked once the last one is delivered; one ended early (with a reason) closes too.
        var next = await BookAsync(w, Today.AddDays(-20));
        card = await Json(await w.Doctor.PostAsJsonAsync($"/api/care/pregnancies/{next}/end", new { reason = "Matmiscarriage at 6 weeks" }, Ct));
        Assert.Equal(("Ended", "Matmiscarriage at 6 weeks"), (card.GetProperty("status").GetString(), card.GetProperty("endReason").GetString()));
        await AssertProblemAsync(await w.Doctor.PostAsJsonAsync($"/api/care/pregnancies/{next}/end", new { reason = "again" }, Ct), HttpStatusCode.Conflict, "pregnancy_closed");
    }

    [Fact]
    public async Task A_risk_with_no_doctor_caring_tells_the_director()
    {
        var clinic = await kit.ClinicAsync("Maternity Director Clinic");
        var ownerId = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters()
            .Where(m => m.TenantId == clinic.TenantId && m.Role == MemberRole.Owner).Select(m => m.UserId).FirstAsync(Ct));
        var (midwife, midwifeId) = await kit.StaffAsync(clinic, "Nurse");
        var patientId = Id(await kit.PatientAsync(clinic, "Funke", "Adio"));
        await kit.AssignAsync(clinic, patientId, midwifeId, CareAssignmentKind.TriageNurse);
        var pregnancyId = Id(await Json(await midwife.PostAsJsonAsync($"/api/care/patients/{patientId}/pregnancies", new { edd = Today.AddDays(70) }, Ct)));
        await Json(await midwife.PostAsJsonAsync($"/api/care/pregnancies/{pregnancyId}/antenatal-visits", new { systolic = 142, diastolic = 88 }, Ct));
        Assert.Equal(1, await NoticesAsync(ownerId));
        var notice = await api.WithDbAsync(db => db.UserNotifications.IgnoreQueryFilters().FirstAsync(n => n.UserId == ownerId && n.Kind == CareNotices.MaternityRisk, Ct));
        Assert.Equal($"/app/maternity/{pregnancyId}", notice.Link);
    }
}
