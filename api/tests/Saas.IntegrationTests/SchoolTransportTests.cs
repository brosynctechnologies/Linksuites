using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Core;
using static Saas.IntegrationTests.SchoolOpsKit;

namespace Saas.IntegrationTests;

/// <summary>
/// Transport (wave 4, 4b item 4): buses with seats, routes with stops and a fee per term, students assigned to a route and stop per
/// term, the route fee on the invoice, a printable day manifest, and parents seeing their own child's route and stop.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class SchoolTransportTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly SchoolKit kit = new(api);
    private readonly SchoolOpsKit ops = new(api);
    private const long RouteFee = 2_500_000L;

    private sealed record Setup(SchoolKit.School School, Guid ClassId, Guid StudentId, HttpClient Parent, Guid RouteId, Guid FirstStop, Guid SecondStop, Guid BusId);

    private async Task<Setup> SetupAsync(string name, int seats = 30)
    {
        var school = await kit.SchoolAsync($"{name} {Guid.NewGuid().ToString("N")[..6]}");
        var classId = await kit.ClassAsync(school);
        var studentId = await kit.StudentAsync(school, classId, "Ada");
        var guardianId = await kit.GuardianAsync(school, studentId, "Ngozi Obi", "08031234567", $"t-{Guid.NewGuid():N}@example.com");
        var (parent, _) = await kit.ParentAsync(school, guardianId);
        var bus = await Json(await school.Owner.PostAsJsonAsync("/api/school/transport/buses",
            new { name = "Bus 1", plateNo = "LAG-123-AB", capacity = seats, driverName = "Musa Bello", driverPhone = "08030000001" }, Ct));
        var route = await Json(await school.Owner.PostAsJsonAsync("/api/school/transport/routes", new
        {
            name = "Ikeja", description = "Ikeja and Maryland", feeMinor = RouteFee, busId = bus.GetProperty("id").GetGuid(),
            stops = new[] { new { name = "Allen Junction", pickupTime = "06:45", dropOffTime = "15:10" }, new { name = "Maryland Mall", pickupTime = "07:05", dropOffTime = "14:50" } },
        }, Ct));
        var stops = route.GetProperty("stops");
        return new Setup(school, classId, studentId, parent, route.GetProperty("id").GetGuid(), stops[0].GetProperty("id").GetGuid(), stops[1].GetProperty("id").GetGuid(), bus.GetProperty("id").GetGuid());
    }

    private static Task<HttpResponseMessage> AssignAsync(Setup s, Guid studentId, Guid stopId, Guid? routeId = null) =>
        s.School.Owner.PutAsJsonAsync($"/api/school/transport/assignments/{studentId}", new { routeId = routeId ?? s.RouteId, stopId }, Ct);

    [Fact]
    public async Task Route_fee_goes_on_the_invoice_and_follows_the_assignment()
    {
        var s = await SetupAsync("Transport Fee School");
        await ops.TuitionAsync(s.School, s.ClassId);
        await ops.GenerateAsync(s.School);
        var assigned = await Json(await AssignAsync(s, s.StudentId, s.FirstStop));
        Assert.Equal("Allen Junction", assigned.GetProperty("stopName").GetString());
        var invoice = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.Contains(("Transport: Ikeja", RouteFee), Lines(invoice));
        Assert.Equal(Tuition + RouteFee, invoice.GetProperty("total").GetInt64());

        // Moving stops keeps one charge; generating again keeps it; changing the fee changes this term's invoice.
        await Json(await AssignAsync(s, s.StudentId, s.SecondStop));
        await ops.GenerateAsync(s.School);
        Assert.Single(Lines((await ops.InvoiceAsync(s.School, s.StudentId))!.Value), l => l.Description.StartsWith("Transport"));
        var route = (await Json(await s.School.Owner.GetAsync("/api/school/transport/routes", Ct)))[0];
        Assert.Equal(1, route.GetProperty("assigned").GetInt32());
        var stops = route.GetProperty("stops").EnumerateArray().Select(x => new { id = (Guid?)x.GetProperty("id").GetGuid(), name = x.GetProperty("name").GetString(), pickupTime = x.GetProperty("pickupTime").GetString(), dropOffTime = (string?)null }).ToArray();
        await Json(await s.School.Owner.PutAsJsonAsync($"/api/school/transport/routes/{s.RouteId}", new { name = "Ikeja", feeMinor = 3_000_000L, busId = s.BusId, stops }, Ct));
        Assert.Equal(Tuition + 3_000_000L, (await ops.InvoiceAsync(s.School, s.StudentId))!.Value.GetProperty("total").GetInt64());

        // A stop with students can't be removed; a route with assignments can't be deleted.
        await ProblemAsync(await s.School.Owner.PutAsJsonAsync($"/api/school/transport/routes/{s.RouteId}",
            new { name = "Ikeja", feeMinor = 3_000_000L, busId = s.BusId, stops = new[] { stops[0] } }, Ct), HttpStatusCode.Conflict);
        await ProblemAsync(await s.School.Owner.DeleteAsync($"/api/school/transport/routes/{s.RouteId}", Ct), HttpStatusCode.Conflict);

        // A stop of another route is refused.
        await ProblemAsync(await AssignAsync(s, s.StudentId, Guid.NewGuid()), HttpStatusCode.BadRequest);

        // Off transport: the charge leaves the invoice.
        Assert.Equal(HttpStatusCode.NoContent, (await s.School.Owner.DeleteAsync($"/api/school/transport/assignments/{s.StudentId}", Ct)).StatusCode);
        var after = (await ops.InvoiceAsync(s.School, s.StudentId))!.Value;
        Assert.DoesNotContain(Lines(after), l => l.Description.StartsWith("Transport"));
        Assert.Equal(Tuition, after.GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task A_full_bus_refuses_more_students_even_at_once()
    {
        var s = await SetupAsync("Transport Seats School", seats: 2);
        var students = new List<Guid>();
        for (var i = 0; i < 6; i++) students.Add(await kit.StudentAsync(s.School, s.ClassId, $"Rider{i}"));
        var results = await Task.WhenAll(students.Select(id => AssignAsync(s, id, s.FirstStop)));
        Assert.Equal(2, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(2, await api.WithDbAsync(db => db.TransportAssignments.IgnoreQueryFilters().CountAsync(a => a.RouteId == s.RouteId, Ct)));
        // The bus can't shrink below the students it carries.
        await ProblemAsync(await s.School.Owner.PutAsJsonAsync($"/api/school/transport/buses/{s.BusId}", new { name = "Bus 1", capacity = 1 }, Ct), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Manifest_and_parent_view()
    {
        var s = await SetupAsync("Transport Manifest School");
        await Json(await AssignAsync(s, s.StudentId, s.SecondStop));
        var pdf = await s.School.Owner.GetAsync($"/api/school/transport/routes/{s.RouteId}/manifest.pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync(Ct), 0, 4));

        var mine = await Json(await s.Parent.GetAsync($"/api/parent/children/{s.StudentId}/transport", Ct));
        Assert.Equal("Ikeja", mine.GetProperty("route").GetString());
        Assert.Equal("Maryland Mall", mine.GetProperty("stop").GetString());
        Assert.Equal("07:05", mine.GetProperty("pickupTime").GetString());
        Assert.Equal("08030000001", mine.GetProperty("driverPhone").GetString());

        // Another family: 404. Another school: nothing of this one. A teacher or the bursar: 403.
        var other = await SetupAsync("Transport Other School");
        await ProblemAsync(await other.Parent.GetAsync($"/api/parent/children/{s.StudentId}/transport", Ct), HttpStatusCode.NotFound);
        Assert.Equal(JsonValueKind.Null, (await other.Parent.GetFromJsonAsync<JsonElement>($"/api/parent/children/{other.StudentId}/transport", Ct)).ValueKind);
        await ProblemAsync(await other.School.Owner.GetAsync($"/api/school/transport/routes/{s.RouteId}/manifest.pdf", Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.School.Owner.PutAsJsonAsync($"/api/school/transport/assignments/{s.StudentId}", new { routeId = other.RouteId, stopId = other.FirstStop }, Ct), HttpStatusCode.NotFound);
        await ProblemAsync(await other.School.Owner.PutAsJsonAsync($"/api/school/transport/assignments/{other.StudentId}", new { routeId = s.RouteId, stopId = s.FirstStop }, Ct), HttpStatusCode.BadRequest);
        var (teacher, _) = await kit.StaffAsync(s.School, MemberRole.Staff, "Teacher");
        await ProblemAsync(await teacher.GetAsync("/api/school/transport/routes", Ct), HttpStatusCode.Forbidden);
    }
}
