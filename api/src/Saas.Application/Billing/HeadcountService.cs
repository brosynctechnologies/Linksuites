using Microsoft.EntityFrameworkCore;
using Saas.Application.Common;
using Saas.Domain.Care;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.Billing;

/// <summary>
/// The people a pay-as-you-go business is charged for. <see cref="Staff"/> is the team without the owner: active members plus
/// unexpired invitations (an invitation holds a place, as it does for the team-seat limit). <see cref="PatientsSeen"/>: distinct
/// patients with a visit, a checked-in appointment or an admission in the window.
/// </summary>
public sealed record Headcount(int Students, int Staff, int PatientsSeen);

/// <summary>Counts a business's people for pay as you go (billing, limits and the admin console use the same numbers).</summary>
public sealed class HeadcountService(IAppDbContext db, TimeProvider clock)
{
    public async Task<Headcount> CountAsync(Guid tenantId, string product, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var staff = await db.Memberships.IgnoreQueryFilters()
                .CountAsync(m => m.TenantId == tenantId && m.Status == MembershipStatus.Active && m.Role != MemberRole.Owner, ct)
            + await db.Invitations.IgnoreQueryFilters().CountAsync(i => i.TenantId == tenantId && i.AcceptedAt == null && i.ExpiresAt > now, ct);

        var students = product == Products.School
            ? await db.Students.IgnoreQueryFilters().CountAsync(s => s.TenantId == tenantId && s.Status == StudentStatus.Active, ct)
            : 0;

        var patients = 0;
        if (product == Products.Care)
        {
            var visits = db.Visits.IgnoreQueryFilters().Where(v => v.TenantId == tenantId && v.ArrivedAt >= from && v.ArrivedAt < to).Select(v => v.PatientId);
            var appointments = db.Appointments.IgnoreQueryFilters()
                .Where(a => a.TenantId == tenantId && (a.Status == AppointmentStatus.CheckedIn || a.Status == AppointmentStatus.Done) && a.Start >= from && a.Start < to)
                .Select(a => a.PatientId);
            // An admission counts in every window it overlaps (a patient on the ward across a month end is seen in both months).
            var admissions = db.Admissions.IgnoreQueryFilters()
                .Where(a => a.TenantId == tenantId && a.AdmittedAt < to && (a.DischargedAt == null || a.DischargedAt >= from))
                .Select(a => a.PatientId);
            patients = await visits.Union(appointments).Union(admissions).CountAsync(ct);
        }
        return new Headcount(students, staff, patients);
    }
}
