using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Care;
using Saas.Domain.Care;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4, CareLink module 4c item 6: telemedicine on Daily. Video appointments booked like any other (desk and portal); when it is time,
/// the doctor's join checks the patient in (a visit, its bill and the doctor's care relationship, so notes, prescriptions and billing work
/// as in a normal visit) and the API makes one private Daily room with short-lived tokens (the doctor's an owner token). The patient joins
/// from the portal, own appointments only. The fake Daily client stands in for the REST API; the real client's requests are checked
/// against a fake HTTP handler.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class CareTelemedicineTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly CareKit kit = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage r, HttpStatusCode status, string? code = null)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        if (code is not null) Assert.Equal(code, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
    }

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    private sealed record World(CareKit.Clinic Clinic, HttpClient Doctor, Guid DoctorId, Guid PatientId);

    private async Task<World> WorldAsync(string name)
    {
        var clinic = await kit.ClinicAsync(name);
        var (doctor, doctorId) = await kit.StaffAsync(clinic, "Doctor");
        var patientId = Id(await kit.PatientAsync(clinic, "Chidi", "Eze", "1988-07-14", sex: "Male"));
        return new World(clinic, doctor, doctorId, patientId);
    }

    /// <summary>An appointment written straight to the database, starting <paramref name="startsIn"/> from now and 15 minutes long.</summary>
    private Task<Guid> AppointmentAsync(World w, TimeSpan startsIn, AppointmentKind kind = AppointmentKind.Video, Guid? patientId = null) => api.WithDbAsync(async db =>
    {
        var start = DateTimeOffset.UtcNow.Add(startsIn);
        var a = new Appointment
        {
            TenantId = w.Clinic.TenantId, PatientId = patientId ?? w.PatientId, DoctorUserId = w.DoctorId, Start = start, End = start.AddMinutes(15),
            Kind = kind, Status = AppointmentStatus.Booked, Source = AppointmentSource.Desk,
        };
        db.Appointments.Add(a);
        await db.SaveChangesAsync(Ct);
        return a.Id;
    });

    [Fact]
    public async Task Video_appointments_are_booked_from_the_desk_and_the_portal()
    {
        var w = await WorldAsync("Video Booking Clinic");
        var day = CareCalendar.Today(DateTimeOffset.UtcNow).AddDays(7);
        (await w.Clinic.Owner.PutAsJsonAsync($"/api/care/doctors/{w.DoctorId}/schedule",
            new { blocks = new[] { new { weekday = day.DayOfWeek.ToString(), start = "09:00", end = "11:00", slotMinutes = 15 } } }, Ct)).EnsureSuccessStatusCode();
        var slot = new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), CareCalendar.LagosOffset);
        var booked = await Json(await w.Clinic.Owner.PostAsJsonAsync("/api/care/appointments",
            new { patientId = w.PatientId, doctorUserId = w.DoctorId, start = slot, reason = "Follow-up call", kind = "Video" }, Ct));
        Assert.Equal("Video", booked.GetProperty("kind").GetString());
        var list = await Json(await w.Clinic.Owner.GetAsync($"/api/care/appointments?date={day:yyyy-MM-dd}", Ct));
        Assert.Equal("Video", Assert.Single(list.EnumerateArray()).GetProperty("kind").GetString());

        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        var mine = await Json(await portal.PostAsJsonAsync($"/api/care-portal/patients/{w.PatientId}/appointments",
            new { doctorUserId = w.DoctorId, start = slot.AddMinutes(15), reason = "Video review", kind = "Video" }, Ct));
        Assert.Equal("Video", mine.GetProperty("kind").GetString());
        Assert.False(mine.GetProperty("canJoin").GetBoolean()); // a week away
        var portalList = await Json(await portal.GetAsync($"/api/care-portal/patients/{w.PatientId}/appointments", Ct));
        Assert.True(portalList.GetProperty("videoEnabled").GetBoolean());
        Assert.Equal(2, portalList.GetProperty("appointments").EnumerateArray().Count(a => a.GetProperty("kind").GetString() == "Video"));
        Assert.True((await Json(await w.Doctor.GetAsync("/api/care/video/settings", Ct))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Doctor_joins_opens_a_visit_and_a_private_room_and_the_patient_joins_the_same_room()
    {
        var w = await WorldAsync("Video Join Clinic");
        var consultation = await kit.PriceItemAsync(w.Clinic, "Video consultation", "Consultation", 800_000);
        (await w.Clinic.Owner.PutAsJsonAsync("/api/care/settings/profile", new { name = "Video Join Clinic", consultationPriceItemId = consultation }, Ct)).EnsureSuccessStatusCode();
        var appointmentId = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        var before = api.Daily.Rooms.Count;

        var join = await Json(await w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct));
        var roomUrl = join.GetProperty("roomUrl").GetString()!;
        var token = join.GetProperty("token").GetString()!;
        Assert.Equal($"{roomUrl}?t={token}", join.GetProperty("joinUrl").GetString());
        Assert.Equal(before + 1, api.Daily.Rooms.Count);
        var room = api.Daily.Rooms.Last();
        Assert.Equal(roomUrl, room.Url);
        var appointment = await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().FirstAsync(a => a.Id == appointmentId, Ct));
        Assert.Equal(room.Name, appointment.VideoRoomName);
        Assert.True(room.ExpiresAt > appointment.End && room.ExpiresAt <= appointment.End.AddHours(3));
        var doctorToken = api.Daily.Tokens[token];
        Assert.Equal((room.Name, true, "Doctor Staff"), (doctorToken.RoomName, doctorToken.IsOwner, doctorToken.UserName));
        Assert.True(doctorToken.ExpiresAt <= room.ExpiresAt);

        // The join checked the patient in: a visit with the doctor, waiting for the doctor (no triage for video), billed as usual.
        Assert.Equal(AppointmentStatus.CheckedIn, appointment.Status);
        var visitId = join.GetProperty("visitId").GetGuid();
        var visit = await Json(await w.Doctor.GetAsync($"/api/care/visits/{visitId}", Ct));
        Assert.Equal(("WaitingDoctor", w.DoctorId, appointmentId), (visit.GetProperty("stage").GetString(), visit.GetProperty("doctorUserId").GetGuid(),
            visit.GetProperty("appointmentId").GetGuid()));
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{visit.GetProperty("billId").GetGuid()}", Ct));
        Assert.Contains(bill.GetProperty("lines").EnumerateArray(), l => l.GetProperty("description").GetString() == "Video consultation");
        // ...so the doctor writes the consultation as in a normal visit (the care relationship opens the record).
        await Json(await w.Doctor.PostAsync($"/api/care/visits/{visitId}/consultation", null, Ct));

        // Joining again reuses the room (a new token) and the visit.
        var again = await Json(await w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct));
        Assert.Equal(roomUrl, again.GetProperty("roomUrl").GetString());
        Assert.Equal(visitId, again.GetProperty("visitId").GetGuid());
        Assert.Equal(before + 1, api.Daily.Rooms.Count);

        // The patient joins the same room with a non-owner token, from the portal.
        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        var listed = await Json(await portal.GetAsync($"/api/care-portal/patients/{w.PatientId}/appointments", Ct));
        Assert.True(listed.GetProperty("appointments").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == appointmentId).GetProperty("canJoin").GetBoolean());
        var patientJoin = await Json(await portal.PostAsync($"/api/care-portal/patients/{w.PatientId}/appointments/{appointmentId}/video/join", null, Ct));
        Assert.Equal(roomUrl, patientJoin.GetProperty("roomUrl").GetString());
        var patientToken = api.Daily.Tokens[patientJoin.GetProperty("token").GetString()!];
        Assert.Equal((room.Name, false, "Chidi"), (patientToken.RoomName, patientToken.IsOwner, patientToken.UserName));
        Assert.False(patientJoin.TryGetProperty("visitId", out var pv) && pv.ValueKind != JsonValueKind.Null);
        Assert.Equal(before + 1, api.Daily.Rooms.Count);
    }

    [Fact]
    public async Task Only_the_appointment_doctor_joins_in_the_window_of_a_live_video_appointment()
    {
        var w = await WorldAsync("Video Rules Clinic");
        var appointmentId = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        var path = $"/api/care/appointments/{appointmentId}/video/join";
        var (otherDoctor, _) = await kit.StaffAsync(w.Clinic, "Doctor");
        var (nurse, _) = await kit.StaffAsync(w.Clinic, "Nurse");
        var (desk, _) = await kit.StaffAsync(w.Clinic, "FrontDesk");
        await AssertProblemAsync(await otherDoctor.PostAsync(path, null, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await nurse.PostAsync(path, null, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await desk.PostAsync(path, null, Ct), HttpStatusCode.Forbidden);

        // Too early, an in-person appointment, a cancelled one, one that ended long ago: 409, and no room is made.
        var rooms = api.Daily.Rooms.Count;
        await AssertProblemAsync(await w.Doctor.PostAsync($"/api/care/appointments/{await AppointmentAsync(w, TimeSpan.FromHours(2))}/video/join", null, Ct),
            HttpStatusCode.Conflict, "video_not_open");
        await AssertProblemAsync(await w.Doctor.PostAsync($"/api/care/appointments/{await AppointmentAsync(w, TimeSpan.FromHours(-3))}/video/join", null, Ct),
            HttpStatusCode.Conflict, "video_ended");
        await AssertProblemAsync(await w.Doctor.PostAsync($"/api/care/appointments/{await AppointmentAsync(w, TimeSpan.FromMinutes(1), AppointmentKind.InPerson)}/video/join", null, Ct),
            HttpStatusCode.Conflict, "not_video");
        var cancelled = await AppointmentAsync(w, TimeSpan.FromMinutes(3));
        await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == cancelled)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AppointmentStatus.Cancelled), Ct));
        await AssertProblemAsync(await w.Doctor.PostAsync($"/api/care/appointments/{cancelled}/video/join", null, Ct), HttpStatusCode.Conflict, "video_closed");
        Assert.Equal(rooms, api.Daily.Rooms.Count);

        // Another clinic's doctor: 404. The director may join any of the clinic's.
        var other = await kit.ClinicAsync("Video Rules Other Clinic");
        var (foreignDoctor, _) = await kit.StaffAsync(other, "Doctor");
        await AssertProblemAsync(await foreignDoctor.PostAsync(path, null, Ct), HttpStatusCode.NotFound);
        await Json(await w.Clinic.Owner.PostAsync(path, null, Ct));
    }

    [Fact]
    public async Task Portal_joins_only_the_patients_own_video_appointments()
    {
        var w = await WorldAsync("Video Portal Clinic");
        var mine = await AppointmentAsync(w, TimeSpan.FromMinutes(2));
        var sibling = Id(await kit.PatientAsync(w.Clinic, "Ngozi", "Eze"));
        var theirs = await AppointmentAsync(w, TimeSpan.FromMinutes(2), patientId: sibling);
        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        // Another patient's appointment through this patient's link, or a patient the account isn't linked to: 404.
        await AssertProblemAsync(await portal.PostAsync($"/api/care-portal/patients/{w.PatientId}/appointments/{theirs}/video/join", null, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await portal.PostAsync($"/api/care-portal/patients/{sibling}/appointments/{theirs}/video/join", null, Ct), HttpStatusCode.NotFound);
        // A staff token can't use the portal route.
        Assert.False((await w.Doctor.PostAsync($"/api/care-portal/patients/{w.PatientId}/appointments/{mine}/video/join", null, Ct)).IsSuccessStatusCode);
        var join = await Json(await portal.PostAsync($"/api/care-portal/patients/{w.PatientId}/appointments/{mine}/video/join", null, Ct));
        Assert.False(api.Daily.Tokens[join.GetProperty("token").GetString()!].IsOwner);
        // The patient joining first doesn't check them in: the doctor's join does.
        Assert.Equal(AppointmentStatus.Booked, await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == mine).Select(a => a.Status).FirstAsync(Ct)));
    }

    [Fact]
    public async Task A_patient_already_in_todays_queue_joins_the_video_call_on_that_visit()
    {
        var w = await WorldAsync("Video Walk In Clinic");
        var consultation = await kit.PriceItemAsync(w.Clinic, "Consultation", "Consultation", 500_000);
        (await w.Clinic.Owner.PutAsJsonAsync("/api/care/settings/profile", new { name = "Video Walk In Clinic", consultationPriceItemId = consultation }, Ct)).EnsureSuccessStatusCode();
        var walkIn = Id(await kit.CheckInAsync(w.Clinic.Owner, w.PatientId));
        var appointmentId = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        var join = await Json(await w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct));
        Assert.Equal(walkIn, join.GetProperty("visitId").GetGuid());
        Assert.Equal(1, await api.WithDbAsync(db => db.Visits.IgnoreQueryFilters().CountAsync(v => v.PatientId == w.PatientId, Ct)));
        Assert.Equal(AppointmentStatus.CheckedIn, await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == appointmentId).Select(a => a.Status).FirstAsync(Ct)));
        var visit = await Json(await w.Doctor.GetAsync($"/api/care/visits/{walkIn}", Ct));
        Assert.Equal(("WaitingDoctor", w.DoctorId), (visit.GetProperty("stage").GetString(), visit.GetProperty("doctorUserId").GetGuid()));
        // One consultation charge: the walk-in's.
        var bill = await Json(await w.Clinic.Owner.GetAsync($"/api/care/bills/{visit.GetProperty("billId").GetGuid()}", Ct));
        Assert.Single(bill.GetProperty("lines").EnumerateArray(), l => l.GetProperty("description").GetString() == "Consultation");
        // Joining again finds the same visit.
        Assert.Equal(walkIn, (await Json(await w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct))).GetProperty("visitId").GetGuid());
    }

    [Fact]
    public async Task A_double_click_join_opens_one_visit_and_answers_both()
    {
        var w = await WorldAsync("Video Double Click Clinic");
        var appointmentId = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct)));
        var visits = new List<Guid>();
        foreach (var a in answers) visits.Add((await Json(a)).GetProperty("visitId").GetGuid());
        Assert.Single(visits.Distinct());
        Assert.Equal(1, await api.WithDbAsync(db => db.Visits.IgnoreQueryFilters().CountAsync(v => v.PatientId == w.PatientId, Ct)));
    }

    [Fact]
    public async Task Cancelling_or_moving_a_video_appointment_deletes_its_room()
    {
        var w = await WorldAsync("Video Room Delete Clinic");
        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        async Task<string> RoomAsync(Guid appointmentId)
        {
            await Json(await portal.PostAsync($"/api/care-portal/patients/{w.PatientId}/appointments/{appointmentId}/video/join", null, Ct));
            return (await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == appointmentId).Select(a => a.VideoRoomName).FirstAsync(Ct)))!;
        }
        Task<string?> StoredRoomAsync(Guid appointmentId) =>
            api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == appointmentId).Select(a => a.VideoRoomName).FirstAsync(Ct));

        // Cancelled: the room is deleted at Daily, so the tokens already handed out stop working.
        var cancelled = await AppointmentAsync(w, TimeSpan.FromMinutes(3));
        var room = await RoomAsync(cancelled);
        await Json(await w.Clinic.Owner.PostAsync($"/api/care/appointments/{cancelled}/cancel", null, Ct));
        Assert.Contains(room, api.Daily.DeletedRooms);
        Assert.Null(await StoredRoomAsync(cancelled));

        // Moved: the same.
        var day = CareCalendar.Today(DateTimeOffset.UtcNow).AddDays(7);
        (await w.Clinic.Owner.PutAsJsonAsync($"/api/care/doctors/{w.DoctorId}/schedule",
            new { blocks = new[] { new { weekday = day.DayOfWeek.ToString(), start = "09:00", end = "11:00", slotMinutes = 15 } } }, Ct)).EnsureSuccessStatusCode();
        var moved = await AppointmentAsync(w, TimeSpan.FromMinutes(4));
        var movedRoom = await RoomAsync(moved);
        await Json(await w.Clinic.Owner.PutAsJsonAsync($"/api/care/appointments/{moved}",
            new { start = new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), CareCalendar.LagosOffset) }, Ct));
        Assert.Contains(movedRoom, api.Daily.DeletedRooms);
        Assert.Null(await StoredRoomAsync(moved));

        // Daily failing to delete doesn't stop the cancel (best effort, logged).
        var third = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        var thirdRoom = await RoomAsync(third);
        api.Daily.FailNextDelete = true;
        await Json(await w.Clinic.Owner.PostAsync($"/api/care/appointments/{third}/cancel", null, Ct));
        Assert.DoesNotContain(thirdRoom, api.Daily.DeletedRooms);
    }

    [Fact]
    public async Task Daily_errors_and_the_switch_are_answered_plainly()
    {
        var w = await WorldAsync("Video Off Clinic");
        var appointmentId = await AppointmentAsync(w, TimeSpan.FromMinutes(5));
        api.Daily.FailNext = true;
        await AssertProblemAsync(await w.Doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct), HttpStatusCode.ServiceUnavailable);
        Assert.Null(await api.WithDbAsync(db => db.Appointments.IgnoreQueryFilters().Where(a => a.Id == appointmentId).Select(a => a.VideoRoomName).FirstAsync(Ct)));

        // With Daily:Enabled off, video can't be booked or joined, and the settings say so.
        using var off = api.WithWebHostBuilder(b => b.UseSetting("Daily:Enabled", "false"));
        var doctor = ApiFixture.On(off, w.Doctor);
        var owner = ApiFixture.On(off, w.Clinic.Owner);
        Assert.False((await Json(await doctor.GetAsync("/api/care/video/settings", Ct))).GetProperty("enabled").GetBoolean());
        await AssertProblemAsync(await doctor.PostAsync($"/api/care/appointments/{appointmentId}/video/join", null, Ct), HttpStatusCode.Conflict, "video_disabled");
        var day = CareCalendar.Today(DateTimeOffset.UtcNow).AddDays(7);
        (await owner.PutAsJsonAsync($"/api/care/doctors/{w.DoctorId}/schedule",
            new { blocks = new[] { new { weekday = day.DayOfWeek.ToString(), start = "09:00", end = "10:00", slotMinutes = 15 } } }, Ct)).EnsureSuccessStatusCode();
        await AssertProblemAsync(await owner.PostAsJsonAsync("/api/care/appointments", new
        {
            patientId = w.PatientId, doctorUserId = w.DoctorId, start = new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), CareCalendar.LagosOffset), kind = "Video",
        }, Ct), HttpStatusCode.Conflict, "video_disabled");
    }

    [Fact]
    public async Task Daily_client_sends_private_rooms_and_scoped_tokens()
    {
        var handler = new RecordingDailyHandler();
        var options = new DailyOptions { Enabled = true, ApiKey = "daily-secret", Domain = "clinic-test" };
        var log = new ListLogger();
        var client = new Saas.Infrastructure.Care.DailyClient(new HttpClient(handler), options, log);
        var expires = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        var room = await client.CreateRoomAsync("ls-room", expires, Ct);
        Assert.Equal(("ls-room", "https://clinic-test.daily.co/ls-room"), (room.Name, room.Url));
        var token = await client.CreateTokenAsync("ls-room", expires, true, "Dr Ada", Ct);
        Assert.Equal("tok-1", token);

        var (roomPath, roomAuth, roomBody) = handler.Requests[0];
        Assert.Equal(("https://api.daily.co/v1/rooms", "Bearer daily-secret"), (roomPath, roomAuth));
        Assert.Equal("ls-room", roomBody.GetProperty("name").GetString());
        Assert.Equal("private", roomBody.GetProperty("privacy").GetString());
        Assert.Equal(1_900_000_000, roomBody.GetProperty("properties").GetProperty("exp").GetInt64());
        Assert.False(roomBody.GetProperty("properties").TryGetProperty("enable_recording", out _)); // no recording
        var (tokenPath, tokenAuth, tokenBody) = handler.Requests[1];
        Assert.Equal(("https://api.daily.co/v1/meeting-tokens", "Bearer daily-secret"), (tokenPath, tokenAuth));
        var p = tokenBody.GetProperty("properties");
        Assert.Equal(("ls-room", 1_900_000_000L, true, "Dr Ada"),
            (p.GetProperty("room_name").GetString(), p.GetProperty("exp").GetInt64(), p.GetProperty("is_owner").GetBoolean(), p.GetProperty("user_name").GetString()));

        // Deleting a room: DELETE /rooms/{name}; a room already gone (404) is fine.
        await client.DeleteRoomAsync("ls-room", Ct);
        Assert.Equal(("DELETE", "https://api.daily.co/v1/rooms/ls-room", "Bearer daily-secret"), (handler.Methods[2], handler.Requests[2].Url, handler.Requests[2].Auth));
        handler.NotFound = true;
        await client.DeleteRoomAsync("ls-gone", Ct);
        handler.NotFound = false;

        // A refusal from Daily is a 503 for the caller, never the key.
        handler.Fail = true;
        var failure = await Assert.ThrowsAsync<Saas.Application.Common.ServiceUnavailableException>(() => client.CreateRoomAsync("ls-x", expires, Ct));
        Assert.DoesNotContain("daily-secret", failure.Message);
        // Daily's own error text is logged on the server, never handed to the caller.
        Assert.DoesNotContain("bad-info-text", failure.Message);
        Assert.DoesNotContain("400", failure.Message);
        Assert.Contains(log.Lines, l => l.Contains("bad-info-text") && l.Contains("400"));
    }

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger<Saas.Infrastructure.Care.DailyClient>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception));
        }
    }

    private sealed class RecordingDailyHandler : HttpMessageHandler
    {
        public List<(string Url, string Auth, JsonElement Body)> Requests { get; } = [];
        public List<string> Methods { get; } = [];
        public bool Fail { get; set; }
        public bool NotFound { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct)).RootElement.Clone();
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization!.ToString(), body));
            Methods.Add(request.Method.Method);
            if (NotFound) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not-found" }) };
            if (request.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { deleted = true }) };
            if (Fail) return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid-request-error", info = "bad-info-text" }) };
            return request.RequestUri.AbsolutePath.EndsWith("/rooms", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = "r1", name = body.GetProperty("name").GetString(), privacy = "private" }) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { token = "tok-1" }) };
        }
    }
}
