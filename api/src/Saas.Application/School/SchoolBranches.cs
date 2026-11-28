using Microsoft.EntityFrameworkCore;
using Saas.Application.Billing;
using Saas.Application.Branches;
using Saas.Application.Common;
using Saas.Domain.Core;
using Saas.Domain.School;

namespace Saas.Application.School;

/// <summary>
/// Wave 4 multi-branch: one school's figures for the group dashboard, read as that school (the group service sets the tenant). Attendance
/// and fees come from the school's own attendance summary and finance summary, so the dashboard always agrees with the school's screens.
/// </summary>
public sealed class SchoolBranchFigures(IAppDbContext db, AttendanceService attendance, FinanceService finance)
{
    public async Task<SchoolBranchFiguresDto> GetAsync(CancellationToken ct)
    {
        var students = await db.Students.CountAsync(s => s.Status == StudentStatus.Active, ct);
        var staff = await db.Memberships.CountAsync(m => m.Status == MembershipStatus.Active, ct);
        var registers = await attendance.SummaryAsync(null, ct);
        int present = registers.Sum(r => r.Present), absent = registers.Sum(r => r.Absent), late = registers.Sum(r => r.Late), excused = registers.Sum(r => r.Excused);
        var term = await db.Terms.AsNoTracking().Where(t => t.IsCurrent).Select(t => t.Name).FirstOrDefaultAsync(ct);
        FinanceSummaryDto? fees = term is null ? null : await finance.SummaryAsync(null, ct);
        return new SchoolBranchFiguresDto(students, staff, registers.Count, registers.Count(r => r.Taken), present, absent, late, excused,
            Percent(present, absent, late, excused), term, fees?.Expected ?? 0, fees?.Collected ?? 0, fees?.Outstanding ?? 0);
    }

    /// <summary>Present and late over marked, one decimal, as the school's attendance summary; null when nothing was marked.</summary>
    private static double? Percent(int present, int absent, int late, int excused)
    {
        var marked = present + absent + late + excused;
        return marked > 0 ? Math.Round((present + late) * 100.0 / marked, 1, MidpointRounding.AwayFromZero) : null;
    }

    /// <summary>The group's totals: counts and money add up; the attendance percent is worked out again from the summed marks.</summary>
    public static SchoolBranchFiguresDto Total(IReadOnlyList<SchoolBranchFiguresDto> rows)
    {
        int present = rows.Sum(r => r.Present), absent = rows.Sum(r => r.Absent), late = rows.Sum(r => r.Late), excused = rows.Sum(r => r.Excused);
        return new SchoolBranchFiguresDto(rows.Sum(r => r.Students), rows.Sum(r => r.Staff), rows.Sum(r => r.Classes), rows.Sum(r => r.RegistersTaken),
            present, absent, late, excused, Percent(present, absent, late, excused), null,
            rows.Sum(r => r.FeesBilled), rows.Sum(r => r.FeesCollected), rows.Sum(r => r.FeesOutstanding));
    }
}

/// <summary>
/// Copies a school's setup into a new branch: its levels, its subjects, and the classes of its current session (into the new school's
/// current session) with the subjects each class takes. No teachers, students, fees or scores.
/// </summary>
public sealed class SchoolSetupCopier(IAppDbContext db, ITenantContext tenant) : IBranchSetupCopier
{
    public string Product => Products.School;

    public async Task CopyAsync(Guid fromTenantId, CancellationToken ct)
    {
        var to = tenant.TenantId ?? throw new ForbiddenException();
        var levels = await db.Levels.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == fromTenantId).ToListAsync(ct);
        var subjects = await db.Subjects.IgnoreQueryFilters().AsNoTracking().Where(s => s.TenantId == fromTenantId).ToListAsync(ct);
        var sourceSession = await db.AcademicSessions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == fromTenantId && s.IsCurrent).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var classes = await db.SchoolClasses.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == fromTenantId && c.SessionId == sourceSession).ToListAsync(ct);
        var classIds = classes.Select(c => c.Id).ToList();
        var classSubjects = await db.ClassSubjects.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == fromTenantId && classIds.Contains(c.ClassId)).ToListAsync(ct);
        var session = await db.AcademicSessions.Where(s => s.IsCurrent).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);

        var levelMap = new Dictionary<Guid, Guid>();
        foreach (var l in levels)
        {
            var copy = new Level { TenantId = to, Name = l.Name, Stage = l.Stage, Order = l.Order, HasStudentLogins = l.HasStudentLogins, AssessmentMode = l.AssessmentMode };
            levelMap[l.Id] = copy.Id;
            db.Levels.Add(copy);
        }
        var subjectMap = new Dictionary<Guid, Guid>();
        foreach (var s in subjects)
        {
            var copy = new Subject { TenantId = to, Name = s.Name, Code = s.Code };
            subjectMap[s.Id] = copy.Id;
            db.Subjects.Add(copy);
        }
        if (session is { } sessionId)
        {
            var classMap = new Dictionary<Guid, Guid>();
            foreach (var c in classes.Where(c => levelMap.ContainsKey(c.LevelId)))
            {
                var copy = new SchoolClass { TenantId = to, SessionId = sessionId, LevelId = levelMap[c.LevelId], Arm = c.Arm, Name = c.Name };
                classMap[c.Id] = copy.Id;
                db.SchoolClasses.Add(copy);
            }
            foreach (var cs in classSubjects.Where(cs => classMap.ContainsKey(cs.ClassId) && subjectMap.ContainsKey(cs.SubjectId)))
                db.ClassSubjects.Add(new ClassSubject { TenantId = to, ClassId = classMap[cs.ClassId], SubjectId = subjectMap[cs.SubjectId] });
        }
        await db.SaveChangesAsync(ct);
    }
}
