using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Saas.Domain.Care;
using Saas.Domain.Core;

namespace Saas.IntegrationTests;

/// <summary>The CareLink demo seeder: what it makes, its logins, running it again, and removing it.</summary>
[Collection(nameof(DemoCollection))]
public sealed class CareDemoTests(ApiFixture api, ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Care_seed_makes_a_hospital_and_a_branch_with_three_months_of_activity_then_reseeds_and_removes_cleanly()
    {
        var ownerId = await DemoTestKit.EnsureOwnerAsync(api);
        var ownerHash = await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct));
        // A real clinic of the same product, which removal must leave alone.
        var real = await new CareKit(api).ClinicAsync("Real Care Clinic");

        var watch = Stopwatch.StartNew();
        var seeded = await DemoTestKit.SeedAsync(api, "care");
        output.WriteLine($"care seed: {watch.Elapsed.TotalSeconds:0.0}s; " + string.Join(", ", seeded.Counts.Select(c => $"{c.Value} {c.Key}")));
        Assert.False(seeded.Skipped);
        Assert.Equal(2, seeded.TenantIds.Count);

        var tenants = await api.WithDbAsync(db => db.Tenants.Where(t => seeded.TenantIds.Contains(t.Id)).ToListAsync(Ct));
        Assert.All(tenants, t => Assert.True(t.IsDemo && t.DemoSeededAt != null && t.Product == "care"));
        var main = tenants.Single(t => t.DemoKey == "care:main");
        var branch = tenants.Single(t => t.DemoKey == "care:branch");

        // Both on the top care plan, as a comp that never ends; both branches of one group headed by the hospital.
        var subs = await api.WithDbAsync(db => db.Subscriptions.IgnoreQueryFilters().Include(s => s.Plan).Where(s => seeded.TenantIds.Contains(s.TenantId)).ToListAsync(Ct));
        Assert.All(subs, s => Assert.True(s.Plan!.Code == "hospital" && s.CurrentPeriodEnd == null && s.Provider == "comp" && s.Status == SubscriptionStatus.Active));
        var group = await api.WithDbAsync(db => db.BranchGroups.SingleAsync(g => g.HeadTenantId == main.Id, Ct));
        Assert.Equal(ownerId, group.OwnerUserId);
        Assert.Equal(2, await api.WithDbAsync(db => db.BranchGroupMembers.CountAsync(m => m.GroupId == group.Id, Ct)));

        var counts = await Counts(main.Id);
        Assert.InRange(counts["patients"], 190, 210);
        Assert.True(counts["branch patients"] is > 20 and < 60);
        Assert.True(counts["future appointments"] >= 20);
        Assert.True(counts["video appointments"] >= 3);
        Assert.True(counts["past visits"] >= 300);
        Assert.True(counts["signed consultations"] >= 300);
        Assert.True(counts["current admissions"] >= 5);
        Assert.True(counts["discharged"] >= 15);
        Assert.Equal(counts["discharged"], counts["discharge summaries"]);
        Assert.True(counts["ward rounds"] > 0 && counts["medication doses"] > 0 && counts["nursing notes"] > 0);
        Assert.True(counts["amended results"] >= 1);
        Assert.True(counts["near expiry batches"] >= 3);
        Assert.True(counts["dispensings"] > 50);
        Assert.True(counts["debtor bills"] >= 5);
        Assert.True(counts["online payments"] > 0 && counts["desk payments"] > 0);
        Assert.True(counts["claim statuses"] >= 4);
        Assert.True(counts["risk antenatal"] >= 1 && counts["deliveries"] == 1 && counts["postnatal"] >= 1);
        Assert.True(counts["done procedures with full checklist"] >= 1 && counts["booked procedures"] >= 1);
        Assert.True(counts["portal links"] >= 3);

        // Bills agree with their lines and payments.
        await api.WithDbAsync(async db =>
        {
            var bills = await db.PatientBills.IgnoreQueryFilters().Where(b => b.TenantId == main.Id).ToListAsync(Ct);
            var lineSums = await db.BillLines.IgnoreQueryFilters().Where(l => l.TenantId == main.Id && l.RemovedAt == null).GroupBy(l => l.BillId)
                .Select(g => new { g.Key, Sum = g.Sum(l => l.AmountMinor) }).ToDictionaryAsync(x => x.Key, x => x.Sum, Ct);
            var paid = await db.CarePayments.IgnoreQueryFilters().Where(p => p.TenantId == main.Id).GroupBy(p => p.BillId)
                .Select(g => new { g.Key, Sum = g.Sum(p => p.AmountMinor) }).ToDictionaryAsync(x => x.Key, x => x.Sum, Ct);
            Assert.All(bills, b =>
            {
                Assert.Equal(lineSums.GetValueOrDefault(b.Id), b.TotalMinor);
                Assert.Equal(paid.GetValueOrDefault(b.Id), b.PaidMinor);
                Assert.Equal(Math.Max(0, b.TotalMinor - b.HmoMinor - b.AdjustedMinor - b.PaidMinor), b.BalanceMinor);
            });
            // The clinic's counters are past every number used.
            var profile = await db.ClinicProfiles.IgnoreQueryFilters().SingleAsync(p => p.TenantId == main.Id, Ct);
            Assert.Equal(counts["patients"] + 1, profile.NextPatientNumber);
            Assert.Equal(bills.Count + 1, profile.NextBillNumber);
            return 0;
        });

        // Logins: plus-addresses for the key roles and the portal patients, no passwords; everyone else on the undeliverable domain.
        var careUserIds = await api.WithDbAsync(async db => (await db.Memberships.IgnoreQueryFilters().Where(m => seeded.TenantIds.Contains(m.TenantId)).Select(m => m.UserId).ToListAsync(Ct))
            .Concat(await db.PatientLinks.IgnoreQueryFilters().Where(l => seeded.TenantIds.Contains(l.TenantId)).Select(l => l.UserId).ToListAsync(Ct)).Distinct().ToList());
        var demoUsers = await api.WithDbAsync(db => db.Users.Where(u => u.IsDemo && careUserIds.Contains(u.Id)).Select(u => new { u.Email, u.PasswordHash, u.EmailConfirmed }).ToListAsync(Ct));
        Assert.Equal(careUserIds.Count - 1, demoUsers.Count); // everyone but the owner was made by the seeder
        var plus = demoUsers.Where(u => u.Email!.StartsWith("guysky19+")).Select(u => u.Email!).ToList();
        foreach (var tag in new[] { "doctor1", "doctor2", "nurse1", "midwife", "frontdesk", "cashier", "labsci", "pharmacist", "branch.admin", "patient01" })
            Assert.Contains($"guysky19+{tag}@gmail.com", plus);
        Assert.InRange(plus.Count, 10, 20);
        Assert.All(demoUsers, u => Assert.True(u.PasswordHash is null && u.EmailConfirmed));
        Assert.All(demoUsers.Where(u => !u.Email!.StartsWith("guysky19+")), u => Assert.EndsWith("@demo.linksuite.invalid", u.Email));
        Assert.Equal(seeded.Logins.Count, seeded.Logins.Select(l => (l.Business, l.Email)).Distinct().Count());
        output.WriteLine(string.Join("\n", seeded.Logins.Select(l => $"{l.Business} | {l.Role} | {l.Email}")));
        Assert.Equal(ownerHash, await api.WithDbAsync(db => db.Users.Where(u => u.Id == ownerId).Select(u => u.PasswordHash).SingleAsync(Ct)));

        // Again without --reseed: skipped, nothing doubled. With --reseed: rebuilt with the same counts.
        var users = demoUsers.Count;
        var again = await DemoTestKit.SeedAsync(api, "care");
        Assert.True(again.Skipped);
        Assert.Equal(counts, await Counts(main.Id));
        var reseeded = await DemoTestKit.SeedAsync(api, "care", reseed: true);
        Assert.False(reseeded.Skipped);
        var newMain = await api.WithDbAsync(db => db.Tenants.Where(t => t.DemoKey == "care:main").Select(t => t.Id).SingleAsync(Ct));
        var recount = await Counts(newMain);
        Assert.Equal(counts["patients"], recount["patients"]);
        Assert.Equal(counts["past visits"], recount["past visits"]);
        Assert.Equal(counts["current admissions"], recount["current admissions"]);
        Assert.Equal(users, await api.WithDbAsync(async db => (await db.Memberships.IgnoreQueryFilters().Where(m => reseeded.TenantIds.Contains(m.TenantId)).Select(m => m.UserId).ToListAsync(Ct))
            .Concat(await db.PatientLinks.IgnoreQueryFilters().Where(l => reseeded.TenantIds.Contains(l.TenantId)).Select(l => l.UserId).ToListAsync(Ct)).Distinct().Count() - 1));
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == main.Id, Ct)));

        // Removal: the care demo data and its accounts go; the owner and the real clinic stay.
        var (code, text) = await DemoTestKit.CliAsync(api, "remove", "--yes", "--product", "care");
        Assert.Equal(0, code);
        output.WriteLine(text);
        Assert.False(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.IsDemo && t.Product == "care", Ct)));
        Assert.False(await api.WithDbAsync(db => db.Patients.IgnoreQueryFilters().AnyAsync(p => reseeded.TenantIds.Contains(p.TenantId), Ct)));
        Assert.False(await api.WithDbAsync(db => db.BranchGroups.AnyAsync(g => reseeded.TenantIds.Contains(g.HeadTenantId), Ct)));
        Assert.False(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Email!.StartsWith("guysky19+doctor1"), Ct)));
        Assert.True(await api.WithDbAsync(db => db.Users.AnyAsync(u => u.Id == ownerId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == real.TenantId, Ct)));
        Assert.True(await api.WithDbAsync(db => db.ClinicProfiles.IgnoreQueryFilters().AnyAsync(p => p.TenantId == real.TenantId, Ct)));
    }

    private Task<Dictionary<string, int>> Counts(Guid main) => api.WithDbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var near = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(90));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var branch = await db.BranchGroupMembers.Where(m => db.BranchGroups.Any(g => g.Id == m.GroupId && g.HeadTenantId == main) && m.TenantId != main).Select(m => m.TenantId).FirstAsync(Ct);
        var procedures = db.TheatreProcedures.IgnoreQueryFilters().Where(x => x.TenantId == main);
        return new Dictionary<string, int>
        {
            ["patients"] = await db.Patients.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["branch patients"] = await db.Patients.IgnoreQueryFilters().CountAsync(x => x.TenantId == branch, Ct),
            ["future appointments"] = await db.Appointments.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Start > now && x.Status == AppointmentStatus.Booked, Ct),
            ["video appointments"] = await db.Appointments.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Kind == AppointmentKind.Video, Ct),
            ["past visits"] = await db.Visits.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Stage == VisitStage.Done, Ct),
            ["signed consultations"] = await db.Consultations.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Status == NoteStatus.Signed, Ct),
            ["current admissions"] = await db.Admissions.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Status == AdmissionStatus.Admitted, Ct),
            ["discharged"] = await db.Admissions.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Status == AdmissionStatus.Discharged, Ct),
            ["discharge summaries"] = await db.DischargeSummaries.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["ward rounds"] = await db.WardRounds.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["medication doses"] = await db.MedicationDoses.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["nursing notes"] = await db.NursingNotes.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["amended results"] = await db.TestResultAmendments.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["near expiry batches"] = await db.DrugBatches.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.QuantityOnHand > 0 && x.ExpiresOn <= near, Ct),
            ["dispensings"] = await db.Dispensings.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["debtor bills"] = await db.PatientBills.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.BalanceMinor > 0 && x.CreatedAt < now.AddDays(-7), Ct),
            ["online payments"] = await db.CarePayments.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Method == PayMethod.Online, Ct),
            ["desk payments"] = await db.CarePayments.IgnoreQueryFilters().CountAsync(x => x.TenantId == main && x.Method != PayMethod.Online, Ct),
            ["claim statuses"] = await db.HmoClaims.IgnoreQueryFilters().Where(x => x.TenantId == main).Select(x => x.Status).Distinct().CountAsync(Ct),
            ["risk antenatal"] = (await db.AntenatalVisits.IgnoreQueryFilters().Where(x => x.TenantId == main).Select(x => x.Flags).ToListAsync(Ct)).Count(f => f.Count > 0),
            ["deliveries"] = await db.DeliveryRecords.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["postnatal"] = await db.PostnatalChecks.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
            ["done procedures with full checklist"] = await procedures.CountAsync(p => p.Status == ProcedureStatus.Done
                && db.TheatreChecklistTicks.IgnoreQueryFilters().Count(t => t.ProcedureId == p.Id) == Saas.Application.Care.TheatreChecklist.Items.Count, Ct),
            ["booked procedures"] = await procedures.CountAsync(p => p.Status == ProcedureStatus.Booked, Ct),
            ["portal links"] = await db.PatientLinks.IgnoreQueryFilters().CountAsync(x => x.TenantId == main, Ct),
        };
    });
}
