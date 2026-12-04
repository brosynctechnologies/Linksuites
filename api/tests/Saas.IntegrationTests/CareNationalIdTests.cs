using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4 (4c item 8): a patient's national health ID, the NIN (11 digits) and the NHIA number, both optional, validated, unique in the
/// clinic, shown on the record, found by an exact search (logged, without the number) and read from the patient import. No lookup.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class CareNationalIdTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly CareKit kit = new(api);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage r, HttpStatusCode status)
    {
        Assert.True(r.StatusCode == status, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        return await r.Content.ReadFromJsonAsync<JsonElement>(ApiFixture.Json, Ct);
    }

    private static object Body(string first, string? nin = null, string? nhiaNumber = null) =>
        new { firstName = first, lastName = "Okon", sex = "Female", dateOfBirth = "1991-05-06", nin, nhiaNumber };

    /// <summary>Unique digits per test run, so parallel runs and earlier tests never collide.</summary>
    private static string NewNin() => string.Concat(Guid.NewGuid().ToByteArray().Take(11).Select(b => (char)('0' + b % 10)));

    [Fact]
    public async Task The_nin_and_nhia_number_are_validated_cleaned_and_shown_on_the_record()
    {
        var clinic = await kit.ClinicAsync("National ID Clinic");
        var (desk, _) = await kit.StaffAsync(clinic, "FrontDesk");
        var nin = NewNin();
        var spaced = $"{nin[..3]} {nin[3..7]} {nin[7..]}";

        var saved = (await Json(await desk.PostAsJsonAsync("/api/care/patients", Body("Imaobong", spaced, " nhis/ab-123456 "), Ct))).GetProperty("patient");
        Assert.Equal(nin, saved.GetProperty("nin").GetString());
        Assert.Equal("NHIS/AB-123456", saved.GetProperty("nhiaNumber").GetString());
        var id = saved.GetProperty("id").GetGuid();
        var record = await Json(await desk.GetAsync($"/api/care/patients/{id}", Ct));
        Assert.Equal(nin, record.GetProperty("nin").GetString());
        Assert.Equal("NHIS/AB-123456", record.GetProperty("nhiaNumber").GetString());

        // Both stay optional; a blank clears them.
        var plain = (await Json(await desk.PostAsJsonAsync("/api/care/patients", Body("Eno"), Ct))).GetProperty("patient");
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("nin").ValueKind);

        foreach (var bad in new[] { "1234567890", "123456789012", "1234567890a" })
        {
            var refused = await ProblemAsync(await desk.PostAsJsonAsync("/api/care/patients", Body("Bad", bad), Ct), HttpStatusCode.BadRequest);
            Assert.True(refused.GetProperty("errors").TryGetProperty("nin", out _), refused.ToString());
        }
        foreach (var bad in new[] { "ab", "NHIS/ABCDEF", "#12345678", new string('1', 25) })
        {
            var refused = await ProblemAsync(await desk.PostAsJsonAsync("/api/care/patients", Body("Bad", nhiaNumber: bad), Ct), HttpStatusCode.BadRequest);
            Assert.True(refused.GetProperty("errors").TryGetProperty("nhiaNumber", out _), refused.ToString());
        }

        // The audit row names the fields, never the numbers.
        var audits = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.TenantId == clinic.TenantId && a.EntityId == id.ToString()).ToListAsync(Ct));
        Assert.Contains(audits, a => a.AfterJson!.Contains("\"nin\""));
        Assert.DoesNotContain(audits, a => (a.AfterJson ?? "").Contains(nin) || (a.AfterJson ?? "").Contains("123456"));
    }

    [Fact]
    public async Task A_national_id_belongs_to_one_patient_per_clinic()
    {
        var clinic = await kit.ClinicAsync("Unique ID Clinic");
        var other = await kit.ClinicAsync("Other ID Clinic");
        var nin = NewNin();
        var nhia = "NHIA-" + nin[..8];
        var first = (await Json(await clinic.Owner.PostAsJsonAsync("/api/care/patients", Body("First", nin, nhia), Ct))).GetProperty("patient");

        var twice = await ProblemAsync(await clinic.Owner.PostAsJsonAsync("/api/care/patients", Body("Second", nin), Ct), HttpStatusCode.BadRequest);
        Assert.True(twice.GetProperty("errors").TryGetProperty("nin", out _), twice.ToString());
        twice = await ProblemAsync(await clinic.Owner.PostAsJsonAsync("/api/care/patients", Body("Second", nhiaNumber: nhia.ToLowerInvariant()), Ct),
            HttpStatusCode.BadRequest);
        Assert.True(twice.GetProperty("errors").TryGetProperty("nhiaNumber", out _), twice.ToString());

        // Saving the same patient again keeps their own numbers; another clinic may hold the same person.
        var id = first.GetProperty("id").GetGuid();
        await Json(await clinic.Owner.PutAsJsonAsync($"/api/care/patients/{id}", Body("First", nin, nhia), Ct));
        await Json(await other.Owner.PostAsJsonAsync("/api/care/patients", Body("Elsewhere", nin, nhia), Ct));
    }

    [Fact]
    public async Task Search_finds_a_patient_by_the_exact_national_id_and_logs_it_without_the_number()
    {
        var clinic = await kit.ClinicAsync("ID Search Clinic");
        var (desk, deskId) = await kit.StaffAsync(clinic, "FrontDesk");
        var nin = NewNin();
        var nhia = "NHIS/" + nin[..9];
        var id = (await Json(await desk.PostAsJsonAsync("/api/care/patients", Body("Searchable", nin, nhia), Ct))).GetProperty("patient").GetProperty("id").GetGuid();
        await kit.PatientAsync(clinic, "Unrelated", "Person");

        var byNin = await Json(await desk.GetAsync($"/api/care/patients?q={nin}", Ct));
        Assert.Equal(id, Assert.Single(byNin.EnumerateArray()).GetProperty("id").GetGuid());
        var byNhia = await Json(await desk.GetAsync($"/api/care/patients?q={Uri.EscapeDataString(nhia.ToLowerInvariant())}", Ct));
        Assert.Equal(id, Assert.Single(byNhia.EnumerateArray()).GetProperty("id").GetGuid());
        // Exact match only: part of a number finds nobody.
        Assert.Empty((await Json(await desk.GetAsync($"/api/care/patients?q={nin[..9]}", Ct))).EnumerateArray());

        var logged = await api.WithDbAsync(db => db.AuditLogs.Where(a => a.TenantId == clinic.TenantId && a.Action == "patient.searched_by_national_id")
            .OrderBy(a => a.CreatedAt).ToListAsync(Ct));
        Assert.Equal(2, logged.Count);
        Assert.All(logged, a => Assert.Equal(deskId, a.ActorId));
        Assert.All(logged, a => Assert.DoesNotContain(nin[..9], a.AfterJson ?? ""));
        Assert.Contains(id.ToString(), logged[0].AfterJson);
    }

    [Fact]
    public async Task The_patient_import_reads_the_national_id_columns()
    {
        var clinic = await kit.ClinicAsync("ID Import Clinic");
        var (desk, _) = await kit.StaffAsync(clinic, "FrontDesk");
        var taken = NewNin();
        await Json(await desk.PostAsJsonAsync("/api/care/patients", Body("Holder", taken), Ct));
        var fresh = NewNin();
        var csv = "first_name,last_name,sex,date_of_birth,nin,nhia_number\r\n" +
                  $"Itoro,Udo,F,1990-04-12,{fresh},nhis/778899\r\n" +
                  $"Clash,Udo,F,1991-04-12,{taken},\r\n" +
                  "Short,Udo,F,1992-04-12,12345,\r\n";
        async Task<JsonElement> PreviewAsync(string body)
        {
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return await Json(await desk.PostAsync("/api/care/imports/care-patients/preview",
                new MultipartFormDataContent { { file, "file", "patients.csv" } }, Ct));
        }
        var preview = await PreviewAsync(csv);
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["New", "Error", "Error"], rows.Select(r => r.GetProperty("status").GetString()));
        Assert.Equal("Another patient at this clinic has this NIN.", rows[1].GetProperty("message").GetString());

        // A file with errors imports nothing; the corrected file imports the good row with its numbers.
        preview = await PreviewAsync(string.Join("\r\n", csv.Split("\r\n").Take(2)) + "\r\n");
        await Json(await desk.PostAsync($"/api/care/imports/{preview.GetProperty("token").GetString()}/confirm", null, Ct));
        var found = await Json(await desk.GetAsync($"/api/care/patients?q={fresh}", Ct));
        var itoro = await Json(await desk.GetAsync($"/api/care/patients/{Assert.Single(found.EnumerateArray()).GetProperty("id").GetGuid()}", Ct));
        Assert.Equal("NHIS/778899", itoro.GetProperty("nhiaNumber").GetString());
    }

    [Fact]
    public async Task Only_the_national_id_indexes_answer_national_id_taken()
    {
        var clinic = await kit.ClinicAsync("National ID Other Unique Clinic");
        var (desk, _) = await kit.StaffAsync(clinic, "FrontDesk");
        await Json(await desk.PostAsJsonAsync("/api/care/patients", Body("Uduak"), Ct));
        // Wind the patient counter back: the next registration collides on the patient number, not on a national ID.
        await api.WithDbAsync(db => db.ClinicProfiles.IgnoreQueryFilters().Where(p => p.TenantId == clinic.TenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.NextPatientNumber, 1), Ct));

        var r = await desk.PostAsJsonAsync("/api/care/patients", Body("Nsikak", NewNin()), Ct);
        Assert.False(r.IsSuccessStatusCode);
        Assert.DoesNotContain("national_id_taken", await r.Content.ReadAsStringAsync(Ct));
    }
}
