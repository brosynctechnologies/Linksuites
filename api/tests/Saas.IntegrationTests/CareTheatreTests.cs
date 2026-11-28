using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Care;
using Saas.Domain.Care;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4, CareLink module 4c item 5: theatre scheduling. Theatre rooms, booked procedures with their team (no room or surgeon booked twice
/// at once, even when two bookings race), the WHO-style checklist ticked by named staff in order, the operation note (encrypted, the
/// surgeon's, signed), procedure charges onto the bill at completion, the day's theatre list (JSON and PDF, logged per patient), the record
/// guard and tenant isolation.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class CareTheatreTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly CareKit kit = new(api);
    private static DateOnly Tomorrow => CareCalendar.Today(DateTimeOffset.UtcNow).AddDays(1);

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

    private static DateTimeOffset At(DateOnly day, int hour, int minute = 0) =>
        new(day.ToDateTime(new TimeOnly(hour, minute)), CareCalendar.LagosOffset);

    private sealed record World(
        CareKit.Clinic Clinic, HttpClient Surgeon, Guid SurgeonId, HttpClient Anaesthetist, Guid AnaesthetistId, HttpClient Nurse, Guid NurseId,
        Guid PatientId, Guid RoomId, Guid VisitId);

    /// <summary>A clinic with a theatre, a surgeon caring for a checked-in patient, an anaesthetist and a scrub nurse.</summary>
    private async Task<World> WorldAsync(string name)
    {
        var clinic = await kit.ClinicAsync(name);
        var (surgeon, surgeonId) = await kit.StaffAsync(clinic, "Doctor");
        var (anaesthetist, anaesthetistId) = await kit.StaffAsync(clinic, "Doctor");
        var (nurse, nurseId) = await kit.StaffAsync(clinic, "Nurse");
        var patientId = Id(await kit.PatientAsync(clinic, "Tunde", "Bello", "1980-01-05", sex: "Male"));
        await kit.AssignAsync(clinic, patientId, surgeonId);
        var visitId = Id(await kit.CheckInAsync(clinic.Owner, patientId));
        var roomId = Id(await Json(await clinic.Owner.PostAsJsonAsync("/api/care/theatre/rooms", new { name = "Theatre 1" }, Ct)));
        return new World(clinic, surgeon, surgeonId, anaesthetist, anaesthetistId, nurse, nurseId, patientId, roomId, visitId);
    }

    private static object Booking(World w, DateTimeOffset start, int minutes = 90, Guid? room = null, Guid? surgeon = null, Guid? patient = null,
        IEnumerable<Guid>? priceItems = null, string procedure = "Theatremarker open appendicectomy") => new
    {
        patientId = patient ?? w.PatientId, roomId = room ?? w.RoomId, procedureName = procedure, start, end = start.AddMinutes(minutes),
        surgeonUserId = surgeon ?? w.SurgeonId, anaesthetistUserId = w.AnaesthetistId, scrubNurseUserId = w.NurseId, assistantUserIds = Array.Empty<Guid>(),
        visitId = w.VisitId, priceItemIds = priceItems?.ToArray() ?? [],
    };

    private async Task<JsonElement> BookAsync(World w, DateTimeOffset start, int minutes = 90, IEnumerable<Guid>? priceItems = null) =>
        await Json(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, start, minutes, priceItems: priceItems), Ct));

    [Fact]
    public async Task Rooms_are_set_up_by_leadership_and_read_by_everyone()
    {
        var w = await WorldAsync("Theatre Rooms Clinic");
        var (desk, _) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/rooms", new { name = "Theatre 2" }, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync("/api/care/theatre/rooms", new { name = " " }, Ct), HttpStatusCode.BadRequest, field: "name");
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync("/api/care/theatre/rooms", new { name = "theatre 1" }, Ct), HttpStatusCode.Conflict, "room_exists");
        var rooms = await Json(await desk.GetAsync("/api/care/theatre/rooms", Ct));
        Assert.Equal("Theatre 1", Assert.Single(rooms.EnumerateArray()).GetProperty("name").GetString());
        // The team is chosen from the clinic's doctors and nurses (clinical staff read the list; the desk doesn't).
        var staff = (await Json(await w.Nurse.GetAsync("/api/care/theatre/staff", Ct))).EnumerateArray().ToList();
        Assert.Contains(staff, s => s.GetProperty("userId").GetGuid() == w.SurgeonId && s.GetProperty("clinicalRole").GetString() == "Doctor");
        Assert.Contains(staff, s => s.GetProperty("userId").GetGuid() == w.NurseId && s.GetProperty("clinicalRole").GetString() == "Nurse");
        await AssertProblemAsync(await desk.GetAsync("/api/care/theatre/staff", Ct), HttpStatusCode.Forbidden);

        // An inactive room takes no new bookings.
        await Json(await w.Clinic.Owner.PutAsJsonAsync($"/api/care/theatre/rooms/{w.RoomId}", new { name = "Theatre One", active = false }, Ct));
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 9)), Ct), HttpStatusCode.BadRequest, field: "roomId");

        // Another clinic's room is 404.
        var other = await kit.ClinicAsync("Theatre Rooms Other Clinic");
        await AssertProblemAsync(await other.Owner.PutAsJsonAsync($"/api/care/theatre/rooms/{w.RoomId}", new { name = "Stolen", active = true }, Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Booking_refuses_a_double_booked_room_or_surgeon_and_validates_the_team()
    {
        var w = await WorldAsync("Theatre Booking Clinic");
        var booked = await BookAsync(w, At(Tomorrow, 9));
        Assert.Equal(("Booked", "Theatre 1", "Theatremarker open appendicectomy"),
            (booked.GetProperty("status").GetString(), booked.GetProperty("roomName").GetString(), booked.GetProperty("procedureName").GetString()));
        Assert.Equal(w.SurgeonId, booked.GetProperty("surgeon").GetProperty("userId").GetGuid());
        Assert.Equal(w.NurseId, booked.GetProperty("scrubNurse").GetProperty("userId").GetGuid());

        // The planned procedure is stored encrypted.
        var raw = await api.WithDbAsync(db => db.TheatreProcedures.IgnoreQueryFilters().Where(p => p.Id == Id(booked)).Select(p => p.ProcedureName).FirstAsync(Ct));
        Assert.DoesNotContain("Theatremarker", raw);

        // The same room overlapping, the same surgeon in another room: 409. Back to back is fine.
        var room2 = Id(await Json(await w.Clinic.Owner.PostAsJsonAsync("/api/care/theatre/rooms", new { name = "Theatre 2" }, Ct)));
        var (otherSurgeon, otherSurgeonId) = await kit.StaffAsync(w.Clinic, "Doctor");
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 10), surgeon: otherSurgeonId), Ct),
            HttpStatusCode.Conflict, "room_taken");
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 10), room: room2), Ct),
            HttpStatusCode.Conflict, "surgeon_busy");
        await Json(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 10, 30), room: w.RoomId, surgeon: otherSurgeonId), Ct));

        // A cancelled procedure frees its room and surgeon.
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync($"/api/care/theatre/procedures/{Id(booked)}/cancel", new { reason = " " }, Ct), HttpStatusCode.BadRequest, field: "reason");
        var cancelled = await Json(await w.Surgeon.PostAsJsonAsync($"/api/care/theatre/procedures/{Id(booked)}/cancel", new { reason = "Patient unfit today" }, Ct));
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        await Json(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 9), room: room2), Ct));

        // Validation: end after start, a surgeon who is a doctor, a team of clinical staff, the patient's own visit, a future time.
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 14), minutes: 0), Ct), HttpStatusCode.BadRequest, field: "end");
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 14), surgeon: w.NurseId), Ct), HttpStatusCode.BadRequest, field: "surgeonUserId");
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow.AddDays(-3), 9)), Ct), HttpStatusCode.BadRequest, field: "start");
        var (desk, deskId) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        var withDesk = new
        {
            patientId = w.PatientId, roomId = room2, procedureName = "Hernia repair", start = At(Tomorrow, 15), end = At(Tomorrow, 16),
            surgeonUserId = w.SurgeonId, assistantUserIds = new[] { deskId },
        };
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", withDesk, Ct), HttpStatusCode.BadRequest, field: "assistantUserIds");
        var strangerPatient = Id(await kit.PatientAsync(w.Clinic, "Other", "Person"));
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 17), patient: strangerPatient), Ct),
            HttpStatusCode.BadRequest, field: "visitId");

        // Non-clinical staff can't book; a doctor with no care relationship needs the emergency reason (otherSurgeon joined the
        // patient's care as the 10:30 surgeon, so a newcomer stands in).
        await AssertProblemAsync(await desk.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 18)), Ct), HttpStatusCode.Forbidden);
        var (newcomer, newcomerId) = await kit.StaffAsync(w.Clinic, "Doctor");
        await AssertProblemAsync(await newcomer.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(Tomorrow, 18), surgeon: newcomerId), Ct),
            HttpStatusCode.Conflict, "emergency_reason_required");
        Assert.True(await api.WithDbAsync(db => db.CareAssignments.IgnoreQueryFilters().AnyAsync(a => a.PatientId == w.PatientId
            && a.StaffUserId == otherSurgeonId && a.Kind == CareAssignmentKind.TheatreTeam, Ct)));
        _ = otherSurgeon;

        // The team joins the patient's care: the scrub nurse opens the procedure without a reason.
        await Json(await w.Nurse.GetAsync($"/api/care/theatre/procedures/{Id(booked)}", Ct));
    }

    [Fact]
    public async Task Two_bookings_racing_for_one_room_give_one_success()
    {
        var w = await WorldAsync("Theatre Race Clinic");
        var (surgeon2, surgeon2Id) = await kit.StaffAsync(w.Clinic, "Doctor");
        await kit.AssignAsync(w.Clinic, w.PatientId, surgeon2Id);
        var start = At(Tomorrow, 11);
        var answers = await Task.WhenAll(
            w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, start), Ct),
            surgeon2.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, start.AddMinutes(30), surgeon: surgeon2Id), Ct));
        Assert.Single(answers, a => a.IsSuccessStatusCode);
        await AssertProblemAsync(Assert.Single(answers, a => !a.IsSuccessStatusCode), HttpStatusCode.Conflict, "room_taken");
    }

    [Fact]
    public async Task Checklist_operation_note_and_completion_charge_the_bill()
    {
        var w = await WorldAsync("Theatre Flow Clinic");
        var fee = await kit.PriceItemAsync(w.Clinic, "Appendicectomy surgeon fee", "Procedure", 15_000_000);
        var theatreFee = await kit.PriceItemAsync(w.Clinic, "Theatre use", "Procedure", 5_000_000);
        var procedure = await BookAsync(w, At(Tomorrow, 9), priceItems: [fee, theatreFee]);
        var id = Id(procedure);
        var path = $"/api/care/theatre/procedures/{id}";
        var checklist = procedure.GetProperty("checklist").EnumerateArray().ToList();
        Assert.Equal(["SignIn", "TimeOut", "SignOut"], checklist.Select(p => p.GetProperty("phase").GetString()));
        var signIn = checklist[0].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();
        var timeOut = checklist[1].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();
        var signOut = checklist[2].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();

        // Time out before the sign in is finished: 409. An unknown item: 400.
        await AssertProblemAsync(await w.Nurse.PostAsJsonAsync($"{path}/checklist", new { item = timeOut[0] }, Ct), HttpStatusCode.Conflict, "checklist_order");
        await AssertProblemAsync(await w.Nurse.PostAsJsonAsync($"{path}/checklist", new { item = "made-up" }, Ct), HttpStatusCode.BadRequest, field: "item");
        // The operation note waits for the operation to start; completion for the checklist.
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", new { findings = "x" }, Ct), HttpStatusCode.Conflict, "procedure_not_started");
        await AssertProblemAsync(await w.Surgeon.PostAsync($"{path}/complete", null, Ct), HttpStatusCode.Conflict, "checklist_incomplete");

        foreach (var item in signIn) await Json(await w.Nurse.PostAsJsonAsync($"{path}/checklist", new { item }, Ct));
        var afterTimeOut = await Json(await w.Anaesthetist.PostAsJsonAsync($"{path}/checklist", new { item = timeOut[0] }, Ct));
        Assert.Equal("InProgress", afterTimeOut.GetProperty("status").GetString());
        var ticked = afterTimeOut.GetProperty("checklist")[1].GetProperty("items")[0];
        Assert.Equal("Doctor Staff", ticked.GetProperty("tickedByName").GetString());
        Assert.True(ticked.TryGetProperty("tickedAt", out var at) && at.ValueKind == JsonValueKind.String);
        // Ticking again keeps the first tick.
        await Json(await w.Nurse.PostAsJsonAsync($"{path}/checklist", new { item = timeOut[0] }, Ct));
        Assert.Equal(1, await api.WithDbAsync(db => db.TheatreChecklistTicks.IgnoreQueryFilters().CountAsync(t => t.ProcedureId == id && t.Item == timeOut[0], Ct)));
        // Once running, the booking can't be moved or cancelled.
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync($"{path}/cancel", new { reason = "Changed mind" }, Ct), HttpStatusCode.Conflict, "procedure_not_booked");

        // The operation note: the surgeon's (the anaesthetist gets 403), encrypted at rest, final once signed.
        var note = new
        {
            findings = "Notemarker inflamed appendix", procedureDone = "Open appendicectomy", complications = "None", bloodLossMl = 150,
            postOpInstructions = "Nil by mouth for six hours",
        };
        await AssertProblemAsync(await w.Anaesthetist.PutAsJsonAsync($"{path}/operation-note", note, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", note with { bloodLossMl = -1 }, Ct), HttpStatusCode.BadRequest, field: "bloodLossMl");
        var withNote = await Json(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", note, Ct));
        Assert.Equal(("Notemarker inflamed appendix", 150, "Draft"), (withNote.GetProperty("operationNote").GetProperty("findings").GetString(),
            withNote.GetProperty("operationNote").GetProperty("bloodLossMl").GetInt32(), withNote.GetProperty("operationNote").GetProperty("status").GetString()));
        var rawNote = await api.WithDbAsync(db => db.OperationNotes.IgnoreQueryFilters().Where(n => n.ProcedureId == id).Select(n => n.Findings).FirstAsync(Ct));
        Assert.DoesNotContain("Notemarker", rawNote);

        foreach (var item in timeOut.Skip(1).Concat(signOut)) await Json(await w.Nurse.PostAsJsonAsync($"{path}/checklist", new { item }, Ct));
        await AssertProblemAsync(await w.Surgeon.PostAsync($"{path}/complete", null, Ct), HttpStatusCode.Conflict, "operation_note_unsigned");
        await Json(await w.Surgeon.PostAsync($"{path}/operation-note/sign", null, Ct));
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", note, Ct), HttpStatusCode.Conflict, "note_signed");

        var done = await Json(await w.Nurse.PostAsync($"{path}/complete", null, Ct));
        Assert.Equal("Done", done.GetProperty("status").GetString());
        var billId = done.GetProperty("billId").GetGuid();
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{billId}", Ct));
        Assert.Equal(w.VisitId, bill.GetProperty("visitId").GetGuid());
        var lines = bill.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("description").GetString()).ToList();
        Assert.Contains("Appendicectomy surgeon fee", lines);
        Assert.Contains("Theatre use", lines);
        // Completing twice charges once.
        await AssertProblemAsync(await w.Nurse.PostAsync($"{path}/complete", null, Ct), HttpStatusCode.Conflict, "procedure_closed");
        Assert.Equal(2, await api.WithDbAsync(db => db.BillLines.IgnoreQueryFilters().CountAsync(l => l.BillId == billId && l.ClinicalRef == $"theatre:{id}", Ct)));
    }

    [Fact]
    public async Task Completion_without_an_admission_or_visit_is_refused()
    {
        var w = await WorldAsync("Theatre Unlinked Clinic");
        var body = new
        {
            patientId = w.PatientId, roomId = w.RoomId, procedureName = "Excision of lipoma", start = At(Tomorrow, 9), end = At(Tomorrow, 10),
            surgeonUserId = w.SurgeonId,
        };
        // The visit of the world is closed, so nothing links the procedure to a bill.
        await Json(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/visits/{w.VisitId}/stage", new { stage = "Done" }, Ct));
        var id = Id(await Json(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", body, Ct)));
        foreach (var item in TheatreChecklist.Items.Select(i => i.Key)) await Json(await w.Surgeon.PostAsJsonAsync($"/api/care/theatre/procedures/{id}/checklist", new { item }, Ct));
        await Json(await w.Surgeon.PutAsJsonAsync($"/api/care/theatre/procedures/{id}/operation-note", new { findings = "Lipoma", procedureDone = "Excision" }, Ct));
        await Json(await w.Surgeon.PostAsync($"/api/care/theatre/procedures/{id}/operation-note/sign", null, Ct));
        await AssertProblemAsync(await w.Surgeon.PostAsync($"/api/care/theatre/procedures/{id}/complete", null, Ct), HttpStatusCode.Conflict, "no_bill");
    }

    [Fact]
    public async Task Theatre_list_is_clinical_logs_each_patient_and_prints()
    {
        var w = await WorldAsync("Theatre List Clinic");
        await BookAsync(w, At(Tomorrow, 9));
        var day = Tomorrow.ToString("yyyy-MM-dd");
        var (desk, _) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        var (cashier, _) = await kit.StaffAsync(w.Clinic, "Cashier");
        foreach (var client in new[] { desk, cashier })
        {
            await AssertProblemAsync(await client.GetAsync($"/api/care/theatre/list?date={day}", Ct), HttpStatusCode.Forbidden);
            await AssertProblemAsync(await client.GetAsync($"/api/care/theatre/list.pdf?date={day}", Ct), HttpStatusCode.Forbidden);
        }
        var before = await api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().CountAsync(a => a.PatientId == w.PatientId && a.Area == "theatre", Ct));
        var list = await Json(await w.Nurse.GetAsync($"/api/care/theatre/list?date={day}", Ct));
        var row = Assert.Single(list.GetProperty("procedures").EnumerateArray());
        Assert.Equal(("Theatremarker open appendicectomy", "Theatre 1", "Doctor Staff"),
            (row.GetProperty("procedureName").GetString(), row.GetProperty("roomName").GetString(), row.GetProperty("surgeonName").GetString()));
        var pdf = await w.Nurse.GetAsync($"/api/care/theatre/list.pdf?date={day}", Ct);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync(Ct))[..4]);
        var after = await api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().CountAsync(a => a.PatientId == w.PatientId && a.Area == "theatre", Ct));
        Assert.Equal(before + 2, after);

        // Another day is empty; another clinic's list never shows this clinic's procedure.
        Assert.Empty((await Json(await w.Nurse.GetAsync($"/api/care/theatre/list?date={Tomorrow.AddDays(1):yyyy-MM-dd}", Ct))).GetProperty("procedures").EnumerateArray());
        var other = await kit.ClinicAsync("Theatre List Other Clinic");
        Assert.Empty((await Json(await other.Owner.GetAsync($"/api/care/theatre/list?date={day}", Ct))).GetProperty("procedures").EnumerateArray());
    }

    [Fact]
    public async Task Procedures_are_tenant_isolated_and_guarded()
    {
        var w = await WorldAsync("Theatre Isolation Clinic");
        var id = Id(await BookAsync(w, At(Tomorrow, 9)));
        var other = await kit.ClinicAsync("Theatre Isolation Other Clinic");
        foreach (var r in new[]
                 {
                     await other.Owner.GetAsync($"/api/care/theatre/procedures/{id}", Ct),
                     await other.Owner.PostAsJsonAsync($"/api/care/theatre/procedures/{id}/checklist", new { item = TheatreChecklist.Items[0].Key }, Ct),
                     await other.Owner.PostAsJsonAsync($"/api/care/theatre/procedures/{id}/cancel", new { reason = "x" }, Ct),
                     await other.Owner.GetAsync($"/api/care/patients/{w.PatientId}/procedures", Ct),
                 })
            await AssertProblemAsync(r, HttpStatusCode.NotFound);
        // A front desk member never reads a procedure; a doctor outside the patient's care needs a reason (logged as an emergency).
        var (desk, _) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        await AssertProblemAsync(await desk.GetAsync($"/api/care/theatre/procedures/{id}", Ct), HttpStatusCode.Forbidden);
        var (stranger, _) = await kit.StaffAsync(w.Clinic, "Doctor");
        await AssertProblemAsync(await stranger.GetAsync($"/api/care/theatre/procedures/{id}", Ct), HttpStatusCode.Conflict, "emergency_reason_required");
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/care/patients/{w.PatientId}/procedures");
        request.Headers.Add(RecordGuard.ReasonHeader, Uri.EscapeDataString("Covering theatre tonight"));
        var mine = await Json(await stranger.SendAsync(request, Ct));
        Assert.Equal(id, Id(Assert.Single(mine.EnumerateArray())));
    }

    // ---------- Wave 4 review fixes ----------

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body, string? reason = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (reason is not null) request.Headers.Add(RecordGuard.ReasonHeader, Uri.EscapeDataString(reason));
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Bookings_are_capped_at_90_days_ahead_on_booking_and_on_change()
    {
        var w = await WorldAsync("Theatre Horizon Clinic");
        var today = CareCalendar.Today(DateTimeOffset.UtcNow);
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, At(today.AddDays(91), 9)), Ct),
            HttpStatusCode.BadRequest, field: "start");
        // Starting inside the 90 days but ending after them: refused on the end.
        var edge = DateTimeOffset.UtcNow.AddDays(90).AddMinutes(-30);
        await AssertProblemAsync(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", Booking(w, edge, minutes: 90), Ct),
            HttpStatusCode.BadRequest, field: "end");
        var id = Id(await BookAsync(w, At(Tomorrow, 9)));
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"/api/care/theatre/procedures/{id}", Booking(w, At(today.AddDays(100), 9)), Ct),
            HttpStatusCode.BadRequest, field: "start");
        await Json(await w.Surgeon.PutAsJsonAsync($"/api/care/theatre/procedures/{id}", Booking(w, At(today.AddDays(80), 9)), Ct));
    }

    [Fact]
    public async Task The_team_joins_the_patients_care_two_days_before_the_procedure()
    {
        var w = await WorldAsync("Theatre Window Clinic");
        var start = At(CareCalendar.Today(DateTimeOffset.UtcNow).AddDays(10), 9);
        var id = Id(await BookAsync(w, start));
        // Ten days out, the scrub nurse (no other relationship) has no care relationship yet.
        await AssertProblemAsync(await w.Nurse.GetAsync($"/api/care/theatre/procedures/{id}", Ct), HttpStatusCode.Conflict, "emergency_reason_required");
        var rows = await api.WithDbAsync(db => db.CareAssignments.IgnoreQueryFilters()
            .Where(a => a.ProcedureId == id && a.StaffUserId == w.NurseId).ToListAsync(Ct));
        var row = Assert.Single(rows);
        Assert.Equal(start.AddDays(-2), row.StartsAt);
        Assert.Equal(start.AddMinutes(90).AddDays(30), row.EndedAt);

        // Moved to tomorrow (inside the two days): the window moves with it and the nurse opens the procedure.
        await Json(await w.Surgeon.PutAsJsonAsync($"/api/care/theatre/procedures/{id}", Booking(w, At(Tomorrow, 9)), Ct));
        await Json(await w.Nurse.GetAsync($"/api/care/theatre/procedures/{id}", Ct));
    }

    [Fact]
    public async Task An_emergency_open_never_puts_the_caller_on_the_team()
    {
        var w = await WorldAsync("Theatre Self Add Clinic");
        var (newcomer, newcomerId) = await kit.StaffAsync(w.Clinic, "Doctor");
        const string path = "/api/care/theatre/procedures";
        // With the emergency reason, the newcomer can't book themselves as the surgeon (or an assistant)...
        await AssertProblemAsync(await SendAsync(newcomer, HttpMethod.Post, path, Booking(w, At(Tomorrow, 9), surgeon: newcomerId), "Covering the list"),
            HttpStatusCode.Forbidden);
        Assert.False(await api.WithDbAsync(db => db.CareAssignments.IgnoreQueryFilters().AnyAsync(a => a.StaffUserId == newcomerId, Ct)));
        // ...but can book the patient's own surgeon.
        var id = Id(await Json(await SendAsync(newcomer, HttpMethod.Post, path, Booking(w, At(Tomorrow, 9)), "Covering the list")));
        var withSelf = new
        {
            patientId = w.PatientId, roomId = w.RoomId, procedureName = "Appendicectomy", start = At(Tomorrow, 9), end = At(Tomorrow, 10, 30),
            surgeonUserId = w.SurgeonId, assistantUserIds = new[] { newcomerId }, visitId = w.VisitId,
        };
        await AssertProblemAsync(await SendAsync(newcomer, HttpMethod.Put, $"{path}/{id}", withSelf, "Covering the list"), HttpStatusCode.Forbidden);
        // The surgeon (a care relationship) adds the newcomer as an assistant.
        await Json(await w.Surgeon.PutAsJsonAsync($"{path}/{id}", withSelf, Ct));
        Assert.True(await api.WithDbAsync(db => db.CareAssignments.IgnoreQueryFilters().AnyAsync(a => a.StaffUserId == newcomerId && a.ProcedureId == id, Ct)));
    }

    /// <summary>Ticks the whole checklist and writes and signs the operation note (the procedure is then ready to complete).</summary>
    private async Task ReadyAsync(World w, Guid id)
    {
        var path = $"/api/care/theatre/procedures/{id}";
        foreach (var item in TheatreChecklist.Items.Select(i => i.Key)) await Json(await w.Surgeon.PostAsJsonAsync($"{path}/checklist", new { item }, Ct));
        await Json(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", new { findings = "Inflamed appendix", procedureDone = "Appendicectomy" }, Ct));
        await Json(await w.Surgeon.PostAsync($"{path}/operation-note/sign", null, Ct));
    }

    [Fact]
    public async Task Links_and_charges_change_while_in_progress_and_completion_skips_inactive_items()
    {
        var w = await WorldAsync("Theatre Charges Clinic");
        var fee = await kit.PriceItemAsync(w.Clinic, "Surgeon fee", "Procedure", 15_000_000);
        var theatreFee = await kit.PriceItemAsync(w.Clinic, "Theatre use", "Procedure", 5_000_000);
        var id = Id(await BookAsync(w, At(Tomorrow, 9), priceItems: [fee]));
        var path = $"/api/care/theatre/procedures/{id}";
        // Booked: the charges change through their own route too.
        var changed = await Json(await w.Surgeon.PutAsJsonAsync($"{path}/charges", new { visitId = w.VisitId, priceItemIds = new[] { fee, theatreFee } }, Ct));
        Assert.Equal(2, changed.GetProperty("charges").GetArrayLength());
        await ReadyAsync(w, id);
        // In progress (the whole booking no longer changes), the links and charges still do; another patient's visit is refused.
        var extra = await kit.PriceItemAsync(w.Clinic, "Drain", "Procedure", 1_000_000);
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync(path, Booking(w, At(Tomorrow, 9)), Ct), HttpStatusCode.Conflict, "procedure_not_booked");
        var strangerVisit = Id(await kit.CheckInAsync(w.Clinic.Owner, Id(await kit.PatientAsync(w.Clinic, "Other", "Person"))));
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/charges", new { visitId = strangerVisit, priceItemIds = new[] { fee } }, Ct),
            HttpStatusCode.BadRequest, field: "visitId");
        await Json(await w.Surgeon.PutAsJsonAsync($"{path}/charges", new { visitId = w.VisitId, priceItemIds = new[] { fee, theatreFee, extra } }, Ct));
        // A price item switched off after booking is skipped at completion and reported, not a dead end.
        (await w.Clinic.Owner.PutAsJsonAsync($"/api/care/price-list/{theatreFee}",
            new { name = "Theatre use", category = "Procedure", priceMinor = 5_000_000, active = false }, Ct)).EnsureSuccessStatusCode();
        var done = await Json(await w.Nurse.PostAsync($"{path}/complete", null, Ct));
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.Equal("Theatre use", Assert.Single(done.GetProperty("skippedCharges").EnumerateArray()).GetProperty("name").GetString());
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{done.GetProperty("billId").GetGuid()}", Ct));
        var lines = bill.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("description").GetString()).ToList();
        Assert.Contains("Surgeon fee", lines);
        Assert.Contains("Drain", lines);
        Assert.DoesNotContain("Theatre use", lines);
        // Done: closed to changes.
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/charges", new { priceItemIds = new[] { fee } }, Ct), HttpStatusCode.Conflict, "procedure_closed");
    }

    [Fact]
    public async Task Completion_with_a_final_linked_bill_falls_through_or_says_to_change_the_link()
    {
        var w = await WorldAsync("Theatre Final Bill Clinic");
        var fee = await kit.PriceItemAsync(w.Clinic, "Surgeon fee", "Procedure", 15_000_000);
        var id = Id(await BookAsync(w, At(Tomorrow, 9), priceItems: [fee]));
        await ReadyAsync(w, id);
        // The linked visit's bill is final (and there is no other bill to use): a 409 that says what to do.
        var visitBill = (await Json(await w.Clinic.Owner.GetAsync($"/api/care/visits/{w.VisitId}", Ct))).GetProperty("billId").GetGuid();
        await api.WithDbAsync(db => db.PatientBills.IgnoreQueryFilters().Where(b => b.Id == visitBill)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.FinalisedAt, DateTimeOffset.UtcNow), Ct));
        var path = $"/api/care/theatre/procedures/{id}";
        await AssertProblemAsync(await w.Nurse.PostAsync($"{path}/complete", null, Ct), HttpStatusCode.Conflict, "linked_bill_final");
        // Once the patient is admitted, completion falls through to the current admission's bill.
        var admissionId = await kit.AdmitAsync(w.Surgeon, w.PatientId);
        var done = await Json(await w.Nurse.PostAsync($"{path}/complete", null, Ct));
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{done.GetProperty("billId").GetGuid()}", Ct));
        Assert.Equal(admissionId, bill.GetProperty("admissionId").GetGuid());
    }

    [Fact]
    public async Task Theatre_list_outside_a_week_back_and_30_days_ahead_shows_only_the_callers_own_procedures()
    {
        var w = await WorldAsync("Theatre List Window Clinic");
        var today = CareCalendar.Today(DateTimeOffset.UtcNow);
        await BookAsync(w, At(today.AddDays(20), 9));
        await BookAsync(w, At(today.AddDays(40), 9));
        var (outsider, _) = await kit.StaffAsync(w.Clinic, "Nurse");
        string List(int days) => $"/api/care/theatre/list?date={today.AddDays(days):yyyy-MM-dd}";
        Assert.Single((await Json(await outsider.GetAsync(List(20), Ct))).GetProperty("procedures").EnumerateArray());
        var before = await api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().CountAsync(a => a.PatientId == w.PatientId && a.Area == "theatre", Ct));
        Assert.Empty((await Json(await outsider.GetAsync(List(40), Ct))).GetProperty("procedures").EnumerateArray());
        Assert.Equal(before, await api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().CountAsync(a => a.PatientId == w.PatientId && a.Area == "theatre", Ct)));
        // A week back is still open to all; further back only to the team and the director.
        Assert.Empty((await Json(await outsider.GetAsync(List(-7), Ct))).GetProperty("procedures").EnumerateArray());
        Assert.Single((await Json(await w.Nurse.GetAsync(List(40), Ct))).GetProperty("procedures").EnumerateArray());
        Assert.Single((await Json(await w.Clinic.Owner.GetAsync(List(40), Ct))).GetProperty("procedures").EnumerateArray());
    }

    [Fact]
    public async Task Operation_note_saves_and_signs_never_race()
    {
        var w = await WorldAsync("Theatre Note Race Clinic");
        var id = Id(await BookAsync(w, At(Tomorrow, 9)));
        var path = $"/api/care/theatre/procedures/{id}";
        foreach (var item in TheatreChecklist.Items.Where(i => i.Phase == "SignIn").Select(i => i.Key).Append("team-introduced"))
            await Json(await w.Surgeon.PostAsJsonAsync($"{path}/checklist", new { item }, Ct));
        // Two first saves at once: both answered, one note.
        var saves = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            w.Surgeon.PutAsJsonAsync($"{path}/operation-note", new { findings = $"Findings {i}", procedureDone = "Appendicectomy" }, Ct)));
        foreach (var s in saves) await Json(s);
        Assert.Equal(1, await api.WithDbAsync(db => db.OperationNotes.IgnoreQueryFilters().CountAsync(n => n.ProcedureId == id, Ct)));
        // A save racing the signature: either lands before it or is refused; the signed note is what was signed.
        var race = await Task.WhenAll(
            w.Surgeon.PostAsync($"{path}/operation-note/sign", null, Ct),
            w.Surgeon.PutAsJsonAsync($"{path}/operation-note", new { findings = "Late change", procedureDone = "Appendicectomy" }, Ct));
        await Json(race[0]);
        if (!race[1].IsSuccessStatusCode) await AssertProblemAsync(race[1], HttpStatusCode.Conflict, "note_signed");
        var signed = await Json(await w.Surgeon.GetAsync(path, Ct));
        Assert.Equal("Signed", signed.GetProperty("operationNote").GetProperty("status").GetString());
        await AssertProblemAsync(await w.Surgeon.PutAsJsonAsync($"{path}/operation-note", new { findings = "After" }, Ct), HttpStatusCode.Conflict, "note_signed");
    }

    [Fact]
    public async Task Completion_without_a_link_uses_only_an_open_visit_from_the_procedures_day()
    {
        var w = await WorldAsync("Theatre Same Day Clinic");
        var body = new
        {
            patientId = w.PatientId, roomId = w.RoomId, procedureName = "Excision of lipoma", start = At(Tomorrow, 9), end = At(Tomorrow, 10),
            surgeonUserId = w.SurgeonId,
        };
        var id = Id(await Json(await w.Surgeon.PostAsJsonAsync("/api/care/theatre/procedures", body, Ct)));
        await ReadyAsync(w, id);
        // The patient's open visit is today's; the procedure is tomorrow's: no bill.
        await AssertProblemAsync(await w.Surgeon.PostAsync($"/api/care/theatre/procedures/{id}/complete", null, Ct), HttpStatusCode.Conflict, "no_bill");
        // On the procedure's day, the open visit is used.
        var now = DateTimeOffset.UtcNow;
        await api.WithDbAsync(db => db.TheatreProcedures.IgnoreQueryFilters().Where(p => p.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Start, now).SetProperty(p => p.End, now.AddHours(1)), Ct));
        var done = await Json(await w.Surgeon.PostAsync($"/api/care/theatre/procedures/{id}/complete", null, Ct));
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{done.GetProperty("billId").GetGuid()}", Ct));
        Assert.Equal(w.VisitId, bill.GetProperty("visitId").GetGuid());
    }
}
