using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Domain.Care;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.IntegrationTests;

/// <summary>Pay as you go: the people a school or clinic is charged for.</summary>
[Collection(nameof(ApiCollection))]
public sealed class HeadcountTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Headcount> CountAsync(Guid tenantId, string product, DateTimeOffset from, DateTimeOffset to)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HeadcountService>().CountAsync(tenantId, product, from, to, Ct);
    }

    [Fact]
    public async Task School_counts_active_students_and_staff_without_the_owner()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Headcount Academy");
        var classId = await kit.ClassAsync(school);
        var students = new List<Guid>();
        foreach (var name in new[] { "Ada", "Bola", "Chidi", "Dayo", "Emeka" }) students.Add(await kit.StudentAsync(school, classId, name));
        await api.WithDbAsync(db => db.Students.IgnoreQueryFilters().Where(s => s.Id == students[3]).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, StudentStatus.Withdrawn), Ct));
        await api.WithDbAsync(db => db.Students.IgnoreQueryFilters().Where(s => s.Id == students[4]).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, StudentStatus.Graduated), Ct));

        await kit.StaffAsync(school, MemberRole.Staff, "Teacher");
        await kit.StaffAsync(school, MemberRole.Accountant, "Bursar");
        var (_, leaver) = await kit.StaffAsync(school, MemberRole.Staff, "Teacher");
        await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == school.TenantId && m.UserId == leaver)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, MembershipStatus.Disabled), Ct));

        var now = DateTimeOffset.UtcNow;
        var count = await CountAsync(school.TenantId, Products.School, now.AddMonths(-1), now);
        Assert.Equal(3, count.Students);
        Assert.Equal(2, count.Staff);
    }

    [Fact]
    public async Task An_outstanding_invitation_holds_a_staff_place()
    {
        var kit = new SchoolKit(api);
        var school = await kit.SchoolAsync("Headcount Invites");
        await api.WithDbAsync(async db =>
        {
            db.Invitations.Add(new Invitation
            {
                TenantId = school.TenantId, Email = $"pending-{Guid.NewGuid():N}@example.com", Role = MemberRole.Staff, TokenHash = Guid.NewGuid().ToString("N"),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(3),
            });
            db.Invitations.Add(new Invitation
            {
                TenantId = school.TenantId, Email = $"expired-{Guid.NewGuid():N}@example.com", Role = MemberRole.Staff, TokenHash = Guid.NewGuid().ToString("N"),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1),
            });
            return await db.SaveChangesAsync(Ct);
        });
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(1, (await CountAsync(school.TenantId, Products.School, now.AddMonths(-1), now)).Staff);
    }

    [Fact]
    public async Task Care_counts_staff_and_distinct_patients_seen_in_the_window()
    {
        var kit = new CareKit(api);
        var clinic = await kit.ClinicAsync("Headcount Clinic");
        await kit.StaffAsync(clinic, "Nurse");
        var ids = new List<Guid>();
        foreach (var name in new[] { "Ada", "Bola", "Chidi", "Dayo", "Emeka" })
            ids.Add((await kit.PatientAsync(clinic, name)).GetProperty("id").GetGuid());
        var doctor = await api.WithDbAsync(db => db.Memberships.IgnoreQueryFilters().Where(m => m.TenantId == clinic.TenantId).Select(m => m.UserId).FirstAsync(Ct));

        var now = DateTimeOffset.UtcNow;
        var from = now.AddDays(-30);
        await api.WithDbAsync(async db =>
        {
            Visit V(Guid patient, DateTimeOffset at) => new() { TenantId = clinic.TenantId, PatientId = patient, ArrivedAt = at };
            Appointment A(Guid patient, AppointmentStatus status, int daysAgo) => new()
            {
                TenantId = clinic.TenantId, PatientId = patient, DoctorUserId = doctor, Start = now.AddDays(-daysAgo), End = now.AddDays(-daysAgo).AddMinutes(20), Status = status,
            };
            db.Visits.AddRange(V(ids[0], now.AddDays(-5)), V(ids[0], now.AddDays(-2)), V(ids[3], from.AddDays(-1)));
            db.Appointments.AddRange(A(ids[1], AppointmentStatus.CheckedIn, 3), A(ids[4], AppointmentStatus.Booked, 4));
            db.Admissions.Add(new Admission { TenantId = clinic.TenantId, PatientId = ids[2], AdmittingDoctorUserId = doctor, AdmittedAt = now.AddDays(-1) });
            return await db.SaveChangesAsync(Ct);
        });

        var count = await CountAsync(clinic.TenantId, Products.Care, from, now);
        Assert.Equal(3, count.PatientsSeen);
        Assert.Equal(1, count.Staff);
        Assert.Equal(0, count.Students);
    }
}
