using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Saas.Application.Care;
using Saas.Domain.Care;

namespace Saas.IntegrationTests;

/// <summary>
/// Wave 4, CareLink module 4c item 3: HMO claims (one generic claim file for any HMO, the owner's choice). HMO providers, a patient's cover
/// (logged reads), the bill split into an HMO portion and the patient's portion (money correctness: totals, balance, discounts, payments,
/// credit, debtors), monthly claims with diagnosis codes as PDF and CSV, the status tracked by hand, HMO payments, the HMO debtors report,
/// the cashier-and-director role rule and tenant isolation.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class CareHmoTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly CareKit kit = new(api);
    private static DateOnly Today => CareCalendar.Today(DateTimeOffset.UtcNow);
    private static string ThisMonth => Today.ToString("yyyy-MM");

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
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

    private sealed record World(
        CareKit.Clinic Clinic, HttpClient Cashier, Guid CashierId, HttpClient Desk, HttpClient Doctor, Guid ProviderId, Guid PatientId, Guid BillId,
        Guid ConsultLine, Guid DrugLine, Guid TestLine);

    /// <summary>
    /// A clinic with a cashier, the desk and a doctor; an HMO; a patient covered by it (recorded by the desk) seen by the doctor, who signs a
    /// consultation with two coded diagnoses; the visit's bill with a consultation (₦50), 2 × a drug (₦20 each) and a test (₦75): ₦165.
    /// </summary>
    private async Task<World> WorldAsync(string name, string member = "HYG/123/A")
    {
        var clinic = await kit.ClinicAsync(name);
        var (cashier, cashierId) = await kit.StaffAsync(clinic, "Cashier");
        var (desk, _) = await kit.StaffAsync(clinic, "FrontDesk");
        var (doctor, doctorId) = await kit.StaffAsync(clinic, "Doctor");
        var providerId = Id(await Json(await cashier.PostAsJsonAsync("/api/care/hmo/providers",
            new { name = "Hygeia HMO", contactName = "Claims desk", phone = "01-2800000", claimEmail = "claims@hygeia.example", tariff = "Consultation ₦5,000" }, Ct)));
        var patientId = Id(await kit.PatientAsync(clinic, "Ngozi", "Eze"));
        await Json(await desk.PutAsJsonAsync($"/api/care/patients/{patientId}/hmo-cover",
            new { providerId, scheme = "Gold family", memberNumber = member, expiresOn = Today.AddYears(1), principal = true }, Ct));

        var visitId = Id(await kit.CheckInAsync(desk, patientId));
        await Json(await clinic.Owner.PostAsJsonAsync($"/api/care/visits/{visitId}/triage", new
        {
            vitals = new { temperatureC = 37.0, systolic = 118, diastolic = 76, pulse = 80, respRate = 16, spO2 = 98 }, urgency = "Routine", doctorUserId = doctorId,
        }, Ct));
        var consultationId = Id(await Json(await doctor.PostAsync($"/api/care/visits/{visitId}/consultation", null, Ct)));
        await Json(await doctor.PutAsJsonAsync($"/api/care/consultations/{consultationId}", new
        {
            complaint = "Hmofever for three days", history = "x", examination = "x", plan = "x",
            diagnoses = new[] { new { text = "Hmomalaria text", code = "B50.9", primary = false }, new { text = "Hmotyphoid text", code = "A01.0", primary = true } },
        }, Ct));
        await Json(await doctor.PostAsync($"/api/care/consultations/{consultationId}/sign", null, Ct));

        var consult = await kit.PriceItemAsync(clinic, "GP consultation", "Consultation", 5_000);
        var drug = await kit.PriceItemAsync(clinic, "Artemether tablets", "Drug", 2_000);
        var test = await kit.PriceItemAsync(clinic, "Malaria parasite test", "Test", 7_500);
        var (billId, lines) = await api.AsTenantAsync<BillingService, (Guid, Guid[])>(clinic.TenantId, async b =>
        {
            var bill = await b.OpenBillForVisitAsync(patientId, visitId, Ct);
            var l1 = await b.AddLineAsync(bill.Id, consult, 1, null, Ct);
            var l2 = await b.AddLineAsync(bill.Id, drug, 2, null, Ct);
            var l3 = await b.AddLineAsync(bill.Id, test, 1, null, Ct);
            return (bill.Id, new[] { l1.Id, l2.Id, l3.Id });
        });
        return new World(clinic, cashier, cashierId, desk, doctor, providerId, patientId, billId, lines[0], lines[1], lines[2]);
    }

    private Task<HttpResponseMessage> SplitAsync(HttpClient client, Guid billId, Guid? providerId, params object[] lines) =>
        client.PostAsJsonAsync($"/api/care/bills/{billId}/hmo", new { hmoProviderId = providerId, lines }, Ct);

    private static (long Total, long Hmo, long Share, long Adjusted, long Paid, long Balance, long Credit, string Status) Money(JsonElement bill) =>
        (bill.GetProperty("totalMinor").GetInt64(), bill.GetProperty("hmoMinor").GetInt64(), bill.GetProperty("patientShareMinor").GetInt64(),
            bill.GetProperty("adjustedMinor").GetInt64(), bill.GetProperty("paidMinor").GetInt64(), bill.GetProperty("balanceMinor").GetInt64(),
            bill.GetProperty("creditMinor").GetInt64(), bill.GetProperty("status").GetString()!);

    private Task<List<RecordAccess>> AccessLogAsync(Guid patientId, string area) =>
        api.WithDbAsync(db => db.RecordAccesses.IgnoreQueryFilters().Where(a => a.PatientId == patientId && a.Area == area).OrderBy(a => a.At).ToListAsync(Ct));

    // ---------- Providers and cover ----------

    [Fact]
    public async Task Providers_and_cover_follow_the_roles_and_cover_reads_are_logged()
    {
        var w = await WorldAsync("Hmo Cover Clinic");
        var (admin, _) = await kit.StaffAsync(w.Clinic, "Admin");
        var (nurse, _) = await kit.StaffAsync(w.Clinic, "Nurse");

        // Every member reads the HMO list (the desk picks one at registration); only the cashier and the director edit it.
        var list = await Json(await w.Desk.GetAsync("/api/care/hmo/providers", Ct));
        var provider = Assert.Single(list.EnumerateArray());
        Assert.Equal(("Hygeia HMO", "claims@hygeia.example", "Consultation ₦5,000"),
            (provider.GetProperty("name").GetString(), provider.GetProperty("claimEmail").GetString(), provider.GetProperty("tariff").GetString()));
        foreach (var client in new[] { w.Desk, admin, w.Doctor })
            await AssertProblemAsync(await client.PostAsJsonAsync("/api/care/hmo/providers", new { name = "Other HMO" }, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync("/api/care/hmo/providers", new { name = "hygeia hmo" }, Ct), HttpStatusCode.Conflict, "hmo_exists");
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync("/api/care/hmo/providers", new { name = "Bad", claimEmail = "nope" }, Ct), HttpStatusCode.BadRequest, field: "claimEmail");
        var inactive = await Json(await w.Clinic.Owner.PostAsJsonAsync("/api/care/hmo/providers", new { name = "Closed HMO", active = false }, Ct));
        Assert.Single((await Json(await w.Desk.GetAsync("/api/care/hmo/providers?active=true", Ct))).EnumerateArray());

        // The cover: the desk, the cashier and leadership read it; every read is on the patient's access log (never clinical staff).
        var cover = await Json(await w.Cashier.GetAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct));
        Assert.Equal(("HYG/123/A", "Gold family", "Hygeia HMO", false),
            (cover.GetProperty("memberNumber").GetString(), cover.GetProperty("scheme").GetString(), cover.GetProperty("providerName").GetString(),
                cover.GetProperty("expired").GetBoolean()));
        await Json(await admin.GetAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct));
        foreach (var client in new[] { w.Doctor, nurse })
            await AssertProblemAsync(await client.GetAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct), HttpStatusCode.Forbidden);
        var log = await AccessLogAsync(w.PatientId, "hmo-cover");
        Assert.Equal(["Cashier", "Admin"], log.Select(a => a.Role));
        Assert.All(log, a => Assert.False(a.Emergency));
        var labels = (await Json(await w.Clinic.Owner.GetAsync($"/api/care/patients/{w.PatientId}/access-log", Ct))).EnumerateArray()
            .Select(e => e.GetProperty("areaLabel").GetString()).ToList();
        Assert.Contains("HMO cover", labels);

        // An inactive HMO can't be chosen; a dependant keeps the principal's name; the audit rows hold ids, never the member number.
        await AssertProblemAsync(await w.Desk.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover",
            new { providerId = Id(inactive), scheme = "x", memberNumber = "1" }, Ct), HttpStatusCode.BadRequest, field: "providerId");
        await AssertProblemAsync(await w.Desk.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover",
            new { providerId = w.ProviderId, scheme = "x", memberNumber = "" }, Ct), HttpStatusCode.BadRequest, field: "memberNumber");
        var dependant = await Json(await w.Desk.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover",
            new { providerId = w.ProviderId, scheme = "Gold family", memberNumber = "HYG/123/B", principal = false, principalName = "Chike Eze", expiresOn = Today.AddDays(-1) }, Ct));
        Assert.Equal(("Chike Eze", true), (dependant.GetProperty("principalName").GetString(), dependant.GetProperty("expired").GetBoolean()));
        var audits = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.TenantId == w.Clinic.TenantId && a.Action.StartsWith("care.hmo_cover")).ToListAsync(Ct));
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.DoesNotContain("HYG/123", a.AfterJson ?? ""));

        // Removing it: the patient has none (null), and the removal is audited.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Desk.DeleteAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Json(await w.Desk.GetAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct))).ValueKind);
    }

    // ---------- The bill split ----------

    [Fact]
    public async Task Split_bill_keeps_money_right_for_the_patient_and_the_hmo()
    {
        var w = await WorldAsync("Hmo Split Clinic");
        var desk = w.Desk;

        // Before: ₦165, all the patient's.
        var bill = await Json(await w.Cashier.GetAsync($"/api/care/bills/{w.BillId}", Ct));
        Assert.Equal((16_500L, 0L, 16_500L, 0L, 0L, 16_500L, 0L, "Unpaid"), Money(bill));

        // Only the cashier and the director split; the desk and an admin get 403.
        var (admin, _) = await kit.StaffAsync(w.Clinic, "Admin");
        foreach (var client in new[] { desk, admin, w.Doctor })
            await AssertProblemAsync(await SplitAsync(client, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }), HttpStatusCode.Forbidden);

        // The consultation in full, the test at 60 % (₦45); the drugs stay the patient's. HMO ₦95, patient ₦70.
        bill = await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId,
            new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.TestLine, sharePercent = 60 }));
        Assert.Equal((16_500L, 9_500L, 7_000L, 0L, 0L, 7_000L, 0L, "Unpaid"), Money(bill));
        Assert.Equal("Hygeia HMO", bill.GetProperty("hmoProviderName").GetString());
        var lineShares = bill.GetProperty("lines").EnumerateArray().ToDictionary(l => Id(l), l => l.GetProperty("hmoMinor").GetInt64());
        Assert.Equal((5_000L, 0L, 4_500L), (lineShares[w.ConsultLine], lineShares[w.DrugLine], lineShares[w.TestLine]));

        // A discount is the patient's portion only (at most the patient's balance), then the patient pays the rest: Paid.
        await AssertProblemAsync(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/bills/{w.BillId}/adjustments",
            new { kind = "Discount", amountMinor = 7_001, reason = "Too much" }, Ct), HttpStatusCode.BadRequest, field: "amountMinor");
        bill = await Json(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/bills/{w.BillId}/adjustments", new { kind = "Discount", amountMinor = 1_000, reason = "Staff relative" }, Ct));
        Assert.Equal((16_500L, 9_500L, 7_000L, 1_000L, 0L, 6_000L, 0L, "Unpaid"), Money(bill));
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/bills/{w.BillId}/payments", new { amountMinor = 6_000, method = "Cash" }, Ct));
        bill = await Json(await w.Cashier.GetAsync($"/api/care/bills/{w.BillId}", Ct));
        Assert.Equal((16_500L, 9_500L, 7_000L, 1_000L, 6_000L, 0L, 0L, "Paid"), Money(bill));
        // The patient owes nothing: not on the patient debtors report (the HMO's portion is the HMO's debt, not the patient's).
        var debtors = await Json(await w.Cashier.GetAsync("/api/care/reports/debtors", Ct));
        Assert.DoesNotContain(debtors.GetProperty("debtors").EnumerateArray(), d => d.GetProperty("patientId").GetGuid() == w.PatientId);

        // The HMO covers more now (the drugs too, by amount): the patient paid ₦60 for a ₦20 net (₦30 less the ₦10 discount), so ₦40 is credit.
        bill = await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId,
            new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.TestLine, sharePercent = 60 }, new { lineId = w.DrugLine, hmoMinor = 4_000 }));
        Assert.Equal((16_500L, 13_500L, 3_000L, 1_000L, 6_000L, 0L, 4_000L, "InCredit"), Money(bill));

        // Back to the patient entirely (no HMO): the balance is the full net again.
        bill = await Json(await SplitAsync(w.Cashier, w.BillId, null));
        Assert.Equal((16_500L, 0L, 16_500L, 1_000L, 6_000L, 9_500L, 0L, "PartPaid"), Money(bill));
        Assert.Equal(JsonValueKind.Null, bill.GetProperty("hmoProviderId").ValueKind);
        debtors = await Json(await w.Cashier.GetAsync("/api/care/reports/debtors", Ct));
        Assert.Equal(9_500L, debtors.GetProperty("debtors").EnumerateArray().Single(d => d.GetProperty("patientId").GetGuid() == w.PatientId).GetProperty("balanceMinor").GetInt64());

        // Percentages round to the kobo; a share above the line, both or neither, a line from elsewhere and a duplicate are refused.
        bill = await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.TestLine, sharePercent = 33.333m }));
        Assert.Equal(2_500L, bill.GetProperty("hmoMinor").GetInt64());
        foreach (var bad in new object[]
                 {
                     new { lineId = w.TestLine, hmoMinor = 7_501 }, new { lineId = w.TestLine, hmoMinor = 100, sharePercent = 10 }, new { lineId = w.TestLine },
                     new { lineId = Guid.NewGuid(), hmoMinor = 1 }, new { lineId = w.TestLine, sharePercent = 101 },
                 })
            await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, bad), HttpStatusCode.BadRequest, field: "lines");
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.TestLine, hmoMinor = 1 }, new { lineId = w.TestLine, hmoMinor = 1 }),
            HttpStatusCode.BadRequest, field: "lines");
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, null, new { lineId = w.TestLine, hmoMinor = 1 }), HttpStatusCode.BadRequest, field: "hmoProviderId");

        // Removing a covered line takes its share out with it.
        bill = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/bills/{w.BillId}/lines/{w.TestLine}/remove", new { reason = "Not done" }, Ct));
        Assert.Equal((9_000L, 0L, 9_000L, 1_000L, 6_000L, 2_000L, 0L, "PartPaid"), Money(bill));

        // The split is audited with ids and amounts.
        Assert.True(await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.Action == "care.bill_hmo_split" && a.EntityId == w.BillId.ToString(), Ct)));
    }

    [Fact]
    public async Task Split_needs_live_cover_with_that_hmo_and_a_fully_covered_bill_is_settled()
    {
        var w = await WorldAsync("Hmo Cover Rule Clinic");
        var other = Id(await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/providers", new { name = "Avon HMO" }, Ct)));
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, other, new { lineId = w.ConsultLine, sharePercent = 100 }), HttpStatusCode.Conflict, "no_hmo_cover");
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, Guid.NewGuid(), new { lineId = w.ConsultLine, sharePercent = 100 }), HttpStatusCode.BadRequest, field: "hmoProviderId");

        // Cover that expired before the bill's date doesn't cover it.
        await Json(await w.Desk.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover",
            new { providerId = w.ProviderId, scheme = "Gold", memberNumber = "HYG/9", expiresOn = Today.AddDays(-1) }, Ct));
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }), HttpStatusCode.Conflict, "hmo_cover_expired");
        await Json(await w.Desk.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover",
            new { providerId = w.ProviderId, scheme = "Gold", memberNumber = "HYG/9", expiresOn = Today }, Ct));

        // Everything covered: nothing for the patient to pay, so the bill is settled (Paid) with no payment, and no balance.
        var bill = await Json(await SplitAsync(w.Clinic.Owner, w.BillId, w.ProviderId,
            new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.DrugLine, sharePercent = 100 }, new { lineId = w.TestLine, sharePercent = 100 }));
        Assert.Equal((16_500L, 16_500L, 0L, 0L, 0L, 0L, 0L, "Paid"), Money(bill));
        // A payment on it is credit.
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/bills/{w.BillId}/payments", new { amountMinor = 1_000, method = "Pos" }, Ct));
        Assert.Equal((16_500L, 16_500L, 0L, 0L, 1_000L, 0L, 1_000L, "InCredit"), Money(await Json(await w.Cashier.GetAsync($"/api/care/bills/{w.BillId}", Ct))));
        // The portal shows the HMO's portion beside the patient's balance.
        var (portal, _) = await kit.PortalAccountAsync(w.Clinic, w.PatientId, "Self");
        var portalBill = (await Json(await portal.GetAsync($"/api/care-portal/patients/{w.PatientId}/bills", Ct))).EnumerateArray().Single();
        Assert.Equal((16_500L, 0L), (portalBill.GetProperty("hmoMinor").GetInt64(), portalBill.GetProperty("balanceMinor").GetInt64()));
    }

    // ---------- Claims ----------

    [Fact]
    public async Task Monthly_claim_freezes_encounters_and_tracks_status_payments_and_debts()
    {
        var w = await WorldAsync("Hmo Claim Clinic");
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.TestLine, sharePercent = 60 }));
        var (desk, admin) = (w.Desk, (await kit.StaffAsync(w.Clinic, "Admin")).Client);

        // Debtors before a claim: ₦95 not yet claimed.
        var report = await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct));
        var row = Assert.Single(report.GetProperty("providers").EnumerateArray());
        Assert.Equal((0L, 0L, 9_500L), (row.GetProperty("outstandingMinor").GetInt64(), row.GetProperty("draftMinor").GetInt64(), row.GetProperty("unclaimedMinor").GetInt64()));

        // Only the cashier and the director make claims; a future month or no month is refused.
        foreach (var client in new[] { desk, admin, w.Doctor })
            await AssertProblemAsync(await client.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = Today.AddMonths(1).ToString("yyyy-MM") }, Ct),
            HttpStatusCode.BadRequest, field: "month");
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = "11/2026" }, Ct), HttpStatusCode.BadRequest, field: "month");

        // Two at once: one claim, the other finds nothing left (the bill lock).
        var both = await Task.WhenAll(
            w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct),
            w.Clinic.Owner.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        await AssertProblemAsync(both.Single(r => !r.IsSuccessStatusCode), HttpStatusCode.Conflict, "nothing_to_claim");
        var claim = await Json(both.Single(r => r.IsSuccessStatusCode));
        var claimId = Id(claim.GetProperty("claim"));
        Assert.Equal(("Draft", 1, 9_500L, 9_500L), (claim.GetProperty("claim").GetProperty("status").GetString(), claim.GetProperty("claim").GetProperty("encounters").GetInt32(),
            claim.GetProperty("claim").GetProperty("totalMinor").GetInt64(), claim.GetProperty("claim").GetProperty("outstandingMinor").GetInt64()));
        var line = Assert.Single(claim.GetProperty("lines").EnumerateArray());
        Assert.Equal(("Ngozi Eze", "HYG/123/A", "Gold family", 9_500L), (line.GetProperty("patientName").GetString(), line.GetProperty("memberNumber").GetString(),
            line.GetProperty("scheme").GetString(), line.GetProperty("amountMinor").GetInt64()));
        // Codes only, the primary first; never the diagnosis text.
        Assert.Equal(["A01.0", "B50.9"], line.GetProperty("diagnosisCodes").EnumerateArray().Select(c => c.GetString()));
        var text = claim.ToString();
        Assert.DoesNotContain("Hmomalaria", text);
        Assert.DoesNotContain("Hmofever", text);
        Assert.Equal([("GP consultation", 5_000L), ("Malaria parasite test", 4_500L)],
            line.GetProperty("services").EnumerateArray().Select(s => (s.GetProperty("description").GetString(), s.GetProperty("hmoMinor").GetInt64())));

        // The bill is frozen on the claim: no new split, and its covered lines can't be removed (an uncovered one can).
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 50 }), HttpStatusCode.Conflict, "bill_on_claim");
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/bills/{w.BillId}/lines/{w.ConsultLine}/remove", new { reason = "x" }, Ct),
            HttpStatusCode.Conflict, "bill_on_claim");
        Assert.Equal(claimId, (await Json(await w.Cashier.GetAsync($"/api/care/bills/{w.BillId}", Ct))).GetProperty("hmoClaimId").GetGuid());

        // Every read of the claim logs the patient on it (area hmo-claim), so the director sees who put the codes on a claim.
        var before = (await AccessLogAsync(w.PatientId, "hmo-claim")).Count;
        Assert.True(before >= 1);
        await Json(await w.Cashier.GetAsync($"/api/care/hmo/claims/{claimId}", Ct));
        Assert.Equal(before + 1, (await AccessLogAsync(w.PatientId, "hmo-claim")).Count);
        foreach (var client in new[] { desk, admin, w.Doctor })
        {
            await AssertProblemAsync(await client.GetAsync($"/api/care/hmo/claims/{claimId}", Ct), HttpStatusCode.Forbidden);
            await AssertProblemAsync(await client.GetAsync($"/api/care/hmo/claims/{claimId}/claim.csv", Ct), HttpStatusCode.Forbidden);
        }
        Assert.Equal(before + 1, (await AccessLogAsync(w.PatientId, "hmo-claim")).Count);

        // The CSV: one row per covered service with the encounter repeated, a total row; formula-safe, private.
        var csvResponse = await w.Cashier.GetAsync($"/api/care/hmo/claims/{claimId}/claim.csv", Ct);
        Assert.Equal("text/csv", csvResponse.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", csvResponse.Headers.CacheControl?.ToString());
        var csv = Encoding.UTF8.GetString(await csvResponse.Content.ReadAsByteArrayAsync(Ct)).TrimStart('﻿');
        var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("clinic,hmo,period,patient_name,patient_number,member_number,plan,service_date,bill_number,diagnosis_codes,service,quantity,amount,hmo_amount", rows[0]);
        Assert.Equal(4, rows.Length);
        Assert.Contains("\"HYG/123/A\"", rows[1]);
        Assert.Contains("\"A01.0; B50.9\"", rows[1]);
        Assert.EndsWith(",95.00", rows[3]);
        var pdfResponse = await w.Cashier.GetAsync($"/api/care/hmo/claims/{claimId}/claim.pdf", Ct);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString((await pdfResponse.Content.ReadAsByteArrayAsync(Ct))[..4]));

        // Debtors: the draft is not owed yet.
        row = Assert.Single((await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct))).GetProperty("providers").EnumerateArray());
        Assert.Equal((0L, 9_500L, 0L), (row.GetProperty("outstandingMinor").GetInt64(), row.GetProperty("draftMinor").GetInt64(), row.GetProperty("unclaimedMinor").GetInt64()));

        // Status by hand: a draft can't be paid or take a payment; submitted, it owes ₦95.
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Paid" }, Ct), HttpStatusCode.Conflict, "claim_status");
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/payments", new { amountMinor = 100 }, Ct), HttpStatusCode.Conflict, "claim_not_open");
        claim = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Submitted", comment = "Emailed to claims desk" }, Ct));
        Assert.Equal("Submitted", claim.GetProperty("claim").GetProperty("status").GetString());
        await AssertProblemAsync(await w.Cashier.DeleteAsync($"/api/care/hmo/claims/{claimId}", Ct), HttpStatusCode.Conflict, "claim_not_draft");
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "PartPaid" }, Ct), HttpStatusCode.Conflict, "claim_no_payment");
        row = Assert.Single((await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct))).GetProperty("providers").EnumerateArray());
        Assert.Equal((1, 9_500L, 9_500L, 0L), (row.GetProperty("openClaims").GetInt32(), row.GetProperty("claimedMinor").GetInt64(), row.GetProperty("outstandingMinor").GetInt64(),
            row.GetProperty("draftMinor").GetInt64()));

        // The HMO pays ₦60 of ₦95: more than is outstanding is refused; then part paid, then closed as paid with ₦35 written off.
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/payments", new { amountMinor = 9_501 }, Ct), HttpStatusCode.BadRequest, field: "amountMinor");
        claim = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/payments", new { amountMinor = 6_000, reference = "NIP-778", receivedOn = Today }, Ct));
        Assert.Equal((6_000L, 3_500L), (claim.GetProperty("claim").GetProperty("paidMinor").GetInt64(), claim.GetProperty("claim").GetProperty("outstandingMinor").GetInt64()));
        Assert.Equal("NIP-778", claim.GetProperty("payments")[0].GetProperty("reference").GetString());
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "PartPaid" }, Ct));
        row = Assert.Single((await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct))).GetProperty("providers").EnumerateArray());
        Assert.Equal((6_000L, 3_500L), (row.GetProperty("paidMinor").GetInt64(), row.GetProperty("outstandingMinor").GetInt64()));
        claim = await Json(await w.Clinic.Owner.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Paid", comment = "Test disallowed by tariff" }, Ct));
        Assert.Equal(("Paid", 3_500L, 0L), (claim.GetProperty("claim").GetProperty("status").GetString(), claim.GetProperty("claim").GetProperty("writtenOffMinor").GetInt64(),
            claim.GetProperty("claim").GetProperty("outstandingMinor").GetInt64()));
        Assert.Equal(["Submitted", "PartPaid", "Paid"], claim.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("to").GetString()));
        Assert.Empty((await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct))).GetProperty("providers").EnumerateArray());
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Rejected" }, Ct), HttpStatusCode.Conflict, "claim_status");

        // The claim list (no lines) and audit rows with ids and amounts only.
        var claims = await Json(await w.Cashier.GetAsync($"/api/care/hmo/claims?providerId={w.ProviderId}", Ct));
        Assert.Equal(claimId, Id(Assert.Single(claims.EnumerateArray())));
        var audits = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.TenantId == w.Clinic.TenantId && a.Action.StartsWith("care.hmo_")).ToListAsync(Ct));
        Assert.Contains(audits, a => a.Action == "care.hmo_payment");
        Assert.All(audits, a => Assert.DoesNotContain("B50.9", a.AfterJson ?? ""));
    }

    [Fact]
    public async Task Discarded_or_rejected_claims_free_their_bills()
    {
        var w = await WorldAsync("Hmo Reject Clinic");
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }));
        var first = Id((await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct))).GetProperty("claim"));

        // A discarded draft is gone, and its bill can be split and claimed again.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Cashier.DeleteAsync($"/api/care/hmo/claims/{first}", Ct)).StatusCode);
        await AssertProblemAsync(await w.Cashier.GetAsync($"/api/care/hmo/claims/{first}", Ct), HttpStatusCode.NotFound);
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.DrugLine, sharePercent = 50 }));
        var second = await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct));
        var secondId = Id(second.GetProperty("claim"));
        Assert.Equal(7_000L, second.GetProperty("claim").GetProperty("totalMinor").GetInt64());

        // Rejected: everything is written off, and the bill can be split again (here back to the patient) and claimed afresh.
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{secondId}/status", new { status = "Submitted" }, Ct));
        var rejected = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{secondId}/status", new { status = "Rejected", comment = "Member not eligible" }, Ct));
        Assert.Equal((7_000L, "Member not eligible"), (rejected.GetProperty("claim").GetProperty("writtenOffMinor").GetInt64(), rejected.GetProperty("claim").GetProperty("comment").GetString()));
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{secondId}/payments", new { amountMinor = 100 }, Ct), HttpStatusCode.Conflict, "claim_not_open");
        var report = await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct));
        Assert.Equal(7_000L, report.GetProperty("unclaimedMinor").GetInt64()); // back in the queue to be claimed
        var bill = await Json(await SplitAsync(w.Cashier, w.BillId, null));
        Assert.Equal((16_500L, 0L, 16_500L, 0L, 0L, 16_500L, 0L, "Unpaid"), Money(bill));
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct), HttpStatusCode.Conflict, "nothing_to_claim");
    }

    [Fact]
    public async Task A_claim_the_hmo_paid_part_of_cannot_be_rejected_and_keeps_its_bills_claimed()
    {
        var w = await WorldAsync("Hmo Paid Reject Clinic");
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }));
        var claimId = Id((await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct))).GetProperty("claim"));
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Submitted" }, Ct));
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/payments", new { amountMinor = 2_000 }, Ct));

        // Submitted with a payment, or part paid: rejecting would put the whole bill back in the queue, so it is refused.
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Rejected", comment = "x" }, Ct),
            HttpStatusCode.Conflict, "claim_has_payments");
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "PartPaid" }, Ct));
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Rejected", comment = "x" }, Ct),
            HttpStatusCode.Conflict, "claim_has_payments");
        // Closing as paid writes off the rest, and needs the reason.
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Paid" }, Ct), HttpStatusCode.BadRequest, field: "comment");
        var closed = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Paid", comment = "HMO tariff is ₦20" }, Ct));
        Assert.Equal((2_000L, 3_000L, 0L), (closed.GetProperty("claim").GetProperty("paidMinor").GetInt64(), closed.GetProperty("claim").GetProperty("writtenOffMinor").GetInt64(),
            closed.GetProperty("claim").GetProperty("outstandingMinor").GetInt64()));
        Assert.Equal(0, closed.GetProperty("billsToMoveToPatient").GetInt32());

        // A claim rejected with payments before this rule (old data) still holds its bills: not unclaimed, not claimable, not re-split.
        await api.WithDbAsync(db => db.HmoClaims.IgnoreQueryFilters().Where(c => c.Id == claimId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, HmoClaimStatus.Rejected), Ct));
        var report = await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct));
        Assert.Equal((0L, 0L), (report.GetProperty("unclaimedMinor").GetInt64(), report.GetProperty("outstandingMinor").GetInt64()));
        await AssertProblemAsync(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct), HttpStatusCode.Conflict, "nothing_to_claim");
        await AssertProblemAsync(await SplitAsync(w.Cashier, w.BillId, null), HttpStatusCode.Conflict, "bill_on_claim");
        await AssertProblemAsync(await w.Cashier.PostAsync($"/api/care/hmo/claims/{claimId}/move-to-patient", null, Ct), HttpStatusCode.Conflict, "claim_has_payments");
    }

    [Fact]
    public async Task Rejecting_an_unpaid_claim_offers_moving_the_hmo_portions_to_the_patient()
    {
        var w = await WorldAsync("Hmo Rebill Clinic");
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }, new { lineId = w.TestLine, hmoMinor = 7_500 }));
        var claimId = Id((await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct))).GetProperty("claim"));
        Assert.Equal(0, (await Json(await w.Cashier.GetAsync($"/api/care/hmo/claims/{claimId}", Ct))).GetProperty("billsToMoveToPatient").GetInt32());
        // Only a rejected claim's bills can be moved.
        await AssertProblemAsync(await w.Cashier.PostAsync($"/api/care/hmo/claims/{claimId}/move-to-patient", null, Ct), HttpStatusCode.Conflict, "claim_not_rejected");
        await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Submitted" }, Ct));
        var rejected = await Json(await w.Cashier.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Rejected", comment = "Not covered" }, Ct));
        Assert.Equal(1, rejected.GetProperty("billsToMoveToPatient").GetInt32()); // the prompt: its bills still carry an HMO portion
        Assert.Equal(12_500L, (await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct))).GetProperty("unclaimedMinor").GetInt64());

        // The desk can't; the cashier moves the HMO portion of each bill to the patient, audited.
        await AssertProblemAsync(await w.Desk.PostAsync($"/api/care/hmo/claims/{claimId}/move-to-patient", null, Ct), HttpStatusCode.Forbidden);
        var moved = await Json(await w.Cashier.PostAsync($"/api/care/hmo/claims/{claimId}/move-to-patient", null, Ct));
        Assert.Equal(0, moved.GetProperty("billsToMoveToPatient").GetInt32());
        var bill = await Json(await w.Cashier.GetAsync($"/api/care/bills/{w.BillId}", Ct));
        Assert.Equal((16_500L, 0L, 16_500L, 0L, 0L, 16_500L, 0L, "Unpaid"), Money(bill));
        var report = await Json(await w.Cashier.GetAsync("/api/care/hmo/debtors", Ct));
        Assert.Equal(0L, report.GetProperty("unclaimedMinor").GetInt64());
        var debtors = await Json(await w.Cashier.GetAsync("/api/care/reports/debtors", Ct));
        Assert.Equal(16_500L, debtors.GetProperty("debtors").EnumerateArray().Single(d => d.GetProperty("patientId").GetGuid() == w.PatientId).GetProperty("balanceMinor").GetInt64());
        var audit = await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters()
            .SingleAsync(a => a.TenantId == w.Clinic.TenantId && a.Action == "care.bill_hmo_moved_to_patient", Ct));
        Assert.Equal(w.BillId.ToString(), audit.EntityId);
        Assert.Contains("12500", audit.AfterJson);
        // Twice: nothing left to move.
        Assert.Equal(0, (await Json(await w.Cashier.PostAsync($"/api/care/hmo/claims/{claimId}/move-to-patient", null, Ct))).GetProperty("billsToMoveToPatient").GetInt32());
        Assert.Single(await api.WithDbAsync(db => db.AuditLogs.IgnoreQueryFilters()
            .Where(a => a.TenantId == w.Clinic.TenantId && a.Action == "care.bill_hmo_moved_to_patient").ToListAsync(Ct)));
    }

    [Fact]
    public async Task Another_clinics_hmo_records_are_not_found()
    {
        var w = await WorldAsync("Hmo Home Clinic");
        await Json(await SplitAsync(w.Cashier, w.BillId, w.ProviderId, new { lineId = w.ConsultLine, sharePercent = 100 }));
        var claimId = Id((await Json(await w.Cashier.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct))).GetProperty("claim"));

        var other = await kit.ClinicAsync("Hmo Other Clinic");
        var intruder = other.Owner;
        await AssertProblemAsync(await intruder.GetAsync($"/api/care/hmo/claims/{claimId}", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.GetAsync($"/api/care/hmo/claims/{claimId}/claim.pdf", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.GetAsync($"/api/care/hmo/claims/{claimId}/claim.csv", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/status", new { status = "Submitted" }, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.PostAsJsonAsync($"/api/care/hmo/claims/{claimId}/payments", new { amountMinor = 100 }, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.DeleteAsync($"/api/care/hmo/claims/{claimId}", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.PutAsJsonAsync($"/api/care/hmo/providers/{w.ProviderId}", new { name = "Stolen" }, Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.GetAsync($"/api/care/patients/{w.PatientId}/hmo-cover", Ct), HttpStatusCode.NotFound);
        await AssertProblemAsync(await intruder.PutAsJsonAsync($"/api/care/patients/{w.PatientId}/hmo-cover", new { providerId = w.ProviderId, scheme = "x", memberNumber = "1" }, Ct),
            HttpStatusCode.NotFound);
        await AssertProblemAsync(await SplitAsync(intruder, w.BillId, null), HttpStatusCode.NotFound);
        // Their own lists don't show ours, and their claim can't be made from our HMO.
        Assert.Empty((await Json(await intruder.GetAsync("/api/care/hmo/providers", Ct))).EnumerateArray());
        Assert.Empty((await Json(await intruder.GetAsync("/api/care/hmo/claims", Ct))).EnumerateArray());
        await AssertProblemAsync(await intruder.PostAsJsonAsync("/api/care/hmo/claims", new { hmoProviderId = w.ProviderId, month = ThisMonth }, Ct), HttpStatusCode.BadRequest, field: "hmoProviderId");
        Assert.Equal("Hygeia HMO", (await api.WithDbAsync(db => db.HmoProviders.IgnoreQueryFilters().SingleAsync(h => h.Id == w.ProviderId, Ct))).Name);
    }
}
