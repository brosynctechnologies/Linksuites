using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Common;
using Saas.Application.School;
using Saas.Domain.Core;
using Saas.Domain.School;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// SchoolLink demo data: a full school (Creche to SSS 3, arms A and B, about 15 students each) and a smaller branch school (Creche to
/// Primary 6, one arm) in one branch group, both owned by the demo owner. Enrolment, invoices, fee payments and results go through the
/// application's own services (StudentService, FeeService, FeePaymentService, ResultService); the rest is inserted in bulk. Only the kit's
/// fixed-seed random source is used, so every run makes the same school.
/// </summary>
public sealed class SchoolDemoSeeder : IDemoSeeder
{
    public string Product => Products.School;

    internal sealed record StaffSpec(string Key, string Tag, string Name, MemberRole Role, string JobTitle, bool Plus,
        bool Librarian = false, bool HouseMaster = false);

    internal sealed record SchoolPlan(string Prefix, string Address, string Motto, IReadOnlyList<string>? Levels, IReadOnlyList<string> Arms,
        int PerArm, IReadOnlyList<StaffSpec> Staff, IReadOnlyList<string> PlusClassTeachers, int PlusParents, bool Full);

    private static readonly SchoolPlan MainPlan = new("GFA", "12 Admiralty Way, Lekki Phase 1, Lagos", "Knowledge, Character, Service", null, ["A", "B"], 15,
    [
        new("principal", "principal", "Mrs. Folake Adeyemi", MemberRole.Admin, "Principal", true),
        new("bursar", "bursar", "Mr. Emeka Okonkwo", MemberRole.Accountant, "Bursar", true),
        new("librarian", "librarian", "Mrs. Ruth Bassey", MemberRole.Staff, "Librarian", true, Librarian: true),
        new("housemaster", "housemaster", "Mr. Abdullahi Garba", MemberRole.Staff, "House master", true, HouseMaster: true),
        new("maths.jss", "teacher.maths", "Mr. Tunde Balogun", MemberRole.Staff, "Mathematics teacher", true),
        new("english.jss", "school.teacher.english.jss", "Mrs. Chioma Nwachukwu", MemberRole.Staff, "English teacher", false),
        new("science.jss", "school.teacher.science.jss", "Mr. Kelechi Ihejirika", MemberRole.Staff, "Basic Science teacher", false),
        new("languages.jss", "school.teacher.languages", "Mme. Esther Ekpo", MemberRole.Staff, "French and Computer teacher", false),
        new("maths.sss", "school.teacher.maths.sss", "Mr. Yusuf Danjuma", MemberRole.Staff, "Mathematics teacher (senior)", false),
        new("english.sss", "school.teacher.english.sss", "Mrs. Nkechi Okeke", MemberRole.Staff, "English and Literature teacher", false),
        new("science.sss", "school.teacher.science.sss", "Dr. Osagie Igbinedion", MemberRole.Staff, "Physics, Chemistry and Biology teacher", false),
        new("arts.sss", "school.teacher.arts.sss", "Mr. Rotimi Oladipo", MemberRole.Staff, "Economics and Government teacher", false),
    ], ["Nursery 1A", "Primary 4A", "JSS 1A", "SSS 2A"], 5, true);

    private static readonly SchoolPlan BranchPlan = new("GFL", "5 Fola Osibo Road, Lekki, Lagos", "Knowledge, Character, Service",
        ["Creche", "Nursery 1", "Nursery 2", "Primary 1", "Primary 2", "Primary 3", "Primary 4", "Primary 5", "Primary 6"], ["A"], 10,
    [
        new("headteacher", "headteacher.lekki", "Mrs. Bukola Afolabi", MemberRole.Admin, "Head teacher", true),
        new("bursar", "school.lekki.bursar", "Mr. Segun Ojo", MemberRole.Accountant, "Bursar", false),
    ], [], 0, false);

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var main = await kit.CreateBusinessAsync("school:main", "Demo Greenfield Academy", "demo-greenfield-academy", ct);
        var branch = await kit.CreateBusinessAsync("school:branch", "Demo Greenfield Academy, Lekki", "demo-greenfield-lekki", ct);
        report.TenantIds.AddRange([main.Id, branch.Id]);
        report.Logins.Add(new DemoLogin(main.Name, "Proprietor (owner, both schools)", kit.Owner.Email!));

        await new SchoolSeed(kit, main, report, MainPlan).RunAsync(ct);
        await new SchoolSeed(kit, branch, report, BranchPlan).RunAsync(ct);

        using var scope = kit.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.SkipRowAudit = true;
        var group = new BranchGroup { Name = "Greenfield Schools", Product = Products.School, OwnerUserId = kit.Owner.Id, HeadTenantId = main.Id };
        db.BranchGroups.Add(group);
        db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = main.Id, AddedByUserId = kit.Owner.Id });
        db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = branch.Id, AddedByUserId = kit.Owner.Id });
        await db.SaveChangesAsync(ct);
        report.Count("branch groups", 1);
        return report;
    }

    private static readonly string[] PrimarySubjects = ["ENG", "MTH", "BSC", "SOS", "CVE", "CRS", "CCA", "PHE", "CMP", "YOR"];
    private static readonly string[] JssSubjects = ["ENG", "MTH", "BSC", "BTE", "SOS", "CVE", "CRS", "AGR", "CMP", "FRN", "BUS", "HEC"];
    private static readonly string[] SssSubjects = ["ENG", "MTH", "CVE", "PHY", "CHM", "BIO", "ECO", "GOV", "LIT", "FMT", "AGR"];
    private static readonly string[] EarlySubjects = ["ENG", "MTH", "CCA"];

    /// <summary>Which subject teacher (by staff key) takes a secondary subject; the class teacher takes the rest.</summary>
    private static string? SubjectTeacher(Stage stage, string code) => (stage, code) switch
    {
        (Stage.Jss, "MTH") => "maths.jss",
        (Stage.Jss, "ENG") => "english.jss",
        (Stage.Jss, "BSC" or "BTE") => "science.jss",
        (Stage.Jss, "FRN" or "CMP") => "languages.jss",
        (Stage.Sss, "MTH" or "FMT") => "maths.sss",
        (Stage.Sss, "ENG" or "LIT") => "english.sss",
        (Stage.Sss, "PHY" or "CHM" or "BIO") => "science.sss",
        (Stage.Sss, "ECO" or "GOV") => "arts.sss",
        _ => null,
    };

    private sealed class SchoolSeed(DemoKit kit, Tenant tenant, DemoSeedReport report, SchoolPlan plan)
    {
        private Random Rng => kit.Rng;
        private Guid Owner => kit.Owner.Id;

        private AcademicSession session = null!;
        private Term term = null!;
        private readonly List<Level> levels = [];
        private readonly Dictionary<string, Subject> subjects = [];
        private readonly List<SchoolClass> classes = [];
        private readonly Dictionary<Guid, Level> levelOf = [];
        private readonly Dictionary<string, StaffProfile> staff = [];
        private readonly Dictionary<Guid, StaffProfile> classTeacher = [];
        private readonly List<ClassSubject> classSubjects = [];
        private readonly List<Pupil> pupils = [];
        private DateOnly lastDay;
        private List<DateOnly> schoolDays = [];

        private sealed record Pupil(Guid StudentId, Guid EnrolmentId, SchoolClass Class, Level Level, string FirstName, string LastName, Gender Gender, int Index);

        private Task InSchoolAsync(Func<IServiceProvider, AppDbContext, Task> work) => kit.InBusinessAsync(tenant.Id, Owner, MemberRole.Owner, work);

        private string Label => tenant.Name;

        public async Task RunAsync(CancellationToken ct)
        {
            var steps = new List<(string Name, Func<CancellationToken, Task> Run)>
            {
                ("setup", SetUpAsync), ("staff", StaffAsync), ("classes", ClassesAsync), ("students", StudentsAsync), ("families", FamiliesAsync),
                ("timetable", TimetableAsync), ("attendance", AttendanceAsync), ("results", ScoresAndResultsAsync),
            };
            if (plan.Full) steps.AddRange([("transport and hostel", TransportAndHostelAsync), ("library", LibraryAsync)]);
            steps.Add(("fees", FeesAsync));
            if (plan.Full)
                steps.AddRange([("homework and CBT", HomeworkAndCbtAsync), ("lesson plans and exams", LessonPlansAndExamsAsync), ("payroll", PayrollAsync),
                    ("play", PlayAsync), ("messages", CommunicationAsync), ("class device", ClassDeviceAsync)]);
            var timings = new List<string>();
            foreach (var (name, run) in steps)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await run(ct);
                timings.Add($"{name} {watch.Elapsed.TotalSeconds:0.0}s");
            }
            await kit.Log.WriteLineAsync($"  {tenant.Name}: {string.Join(", ", timings)}");
        }

        // ---------- School, levels, subjects ----------

        private async Task SetUpAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            await sp.GetRequiredService<AcademicService>().ApplyTemplateAsync(new ApplyTemplateRequest(true, true), ct);
            var profile = await db.SchoolProfiles.FirstAsync(ct);
            profile.Address = plan.Address;
            profile.Motto = plan.Motto;
            profile.SubjectAttendanceEnabled = plan.Full;
            profile.PlayHighScoresEnabled = true;
            session = await db.AcademicSessions.AsNoTracking().FirstAsync(s => s.IsCurrent, ct);
            var terms = await db.Terms.AsNoTracking().Where(t => t.SessionId == session.Id).OrderBy(t => t.Number).ToListAsync(ct);
            // The term with today's teaching in it: the running term, or in the holidays the last one that started (else the first).
            term = terms.LastOrDefault(t => t.StartDate <= kit.Today) ?? terms[0];
            lastDay = kit.Today < term.EndDate ? kit.Today : term.EndDate;
            for (var d = term.StartDate; d <= lastDay; d = d.AddDays(1))
                if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) schoolDays.Add(d);
            var all = await db.Levels.OrderBy(l => l.Order).ToListAsync(ct);
            levels.AddRange(plan.Levels is null ? all : all.Where(l => plan.Levels.Contains(l.Name)));
            // A smaller school keeps only the levels it teaches.
            db.Levels.RemoveRange(all.Except(levels));
            foreach (var s in await db.Subjects.ToListAsync(ct)) subjects[s.Code] = s;
            await db.SaveChangesAsync(ct);
        });

        // ---------- Staff ----------

        private async Task<StaffProfile> AddStaffAsync(AppDbContext db, string key, string email, string name, MemberRole role, string jobTitle,
            bool plus, bool librarian, bool houseMaster, CancellationToken ct)
        {
            var user = await kit.EnsureUserAsync(email, name, ct);
            var membership = new Membership { UserId = user.Id, Role = role };
            db.Memberships.Add(membership);
            var profile = new StaffProfile
            {
                MembershipId = membership.Id, UserId = user.Id, JobTitle = jobTitle, IsLibrarian = librarian, IsHouseMaster = houseMaster,
                StaffNo = $"{plan.Prefix}-ST{staff.Count + 1:000}", Phone = DemoNames.Phone(Rng),
            };
            db.StaffProfiles.Add(profile);
            staff[key] = profile;
            if (plus) report.Logins.Add(new DemoLogin(Label, jobTitle, email));
            return profile;
        }

        private async Task StaffAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            staff["owner"] = await db.StaffProfiles.FirstAsync(p => p.UserId == Owner, ct);
            foreach (var s in plan.Staff)
                await AddStaffAsync(db, s.Key, s.Plus ? kit.PlusEmail(s.Tag) : DemoKit.BulkEmail(s.Tag), s.Name, s.Role, s.JobTitle, s.Plus,
                    s.Librarian, s.HouseMaster, ct);
            // A class teacher per arm.
            foreach (var level in levels)
                foreach (var arm in plan.Arms)
                {
                    var className = $"{level.Name}{arm}";
                    var plus = plan.PlusClassTeachers.Contains(className);
                    var female = Rng.NextDouble() < 0.6;
                    var name = $"{(female ? "Mrs." : "Mr.")} {kit.Pick(female ? DemoNames.Female : DemoNames.Male)} {kit.Pick(DemoNames.Surnames)}";
                    var tag = $"teacher.{className.Replace(" ", "").ToLowerInvariant()}";
                    await AddStaffAsync(db, $"class:{className}", plus ? kit.PlusEmail(tag) : DemoKit.BulkEmail($"school.{plan.Prefix.ToLowerInvariant()}.{tag}"),
                        name, MemberRole.Staff, $"Class teacher, {className}", plus, false, false, ct);
                }
            await db.SaveChangesAsync(ct);
            report.Count("staff", plan.Staff.Count + levels.Count * plan.Arms.Count);
        });

        // ---------- Classes and subjects ----------

        private async Task ClassesAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            foreach (var level in levels)
                foreach (var arm in plan.Arms)
                {
                    var cls = new SchoolClass
                    {
                        SessionId = session.Id, LevelId = level.Id, Arm = arm, Name = $"{level.Name}{arm}",
                        ClassTeacherStaffId = staff[$"class:{level.Name}{arm}"].Id,
                    };
                    db.SchoolClasses.Add(cls);
                    classes.Add(cls);
                    levelOf[cls.Id] = level;
                    classTeacher[cls.Id] = staff[$"class:{level.Name}{arm}"];
                    var codes = level.Stage switch
                    {
                        Stage.Creche or Stage.Nursery => EarlySubjects,
                        Stage.Primary => PrimarySubjects,
                        Stage.Jss => JssSubjects,
                        _ => SssSubjects,
                    };
                    foreach (var code in codes)
                    {
                        var teacherKey = SubjectTeacher(level.Stage, code);
                        var teacher = teacherKey is not null && staff.TryGetValue(teacherKey, out var t) ? t : classTeacher[cls.Id];
                        var cs = new ClassSubject { ClassId = cls.Id, SubjectId = subjects[code].Id, TeacherStaffId = teacher.Id };
                        db.ClassSubjects.Add(cs);
                        classSubjects.Add(cs);
                    }
                }
            await db.SaveChangesAsync(ct);
            report.Count("classes", classes.Count);
        });

        private string SubjectCode(ClassSubject cs) => subjects.Values.First(s => s.Id == cs.SubjectId).Code;

        // ---------- Students (enrolled through StudentService) ----------

        private static int AgeFor(Level level) => level.Order + 1; // Creche (order 1) is about 2, SSS 3 (order 15) about 16.

        private async Task StudentsAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var students = sp.GetRequiredService<StudentService>();
            var number = 0;
            // One transaction for the whole roll (the service saves each student; this only saves the commits).
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                foreach (var cls in classes)
                {
                    var level = levelOf[cls.Id];
                    for (var i = 1; i <= plan.PerArm; i++)
                    {
                        number++;
                        var gender = Rng.NextDouble() < 0.5 ? Gender.Female : Gender.Male;
                        var first = kit.Pick(gender == Gender.Female ? DemoNames.Female : DemoNames.Male);
                        var middle = Rng.NextDouble() < 0.6 ? kit.Pick(gender == Gender.Female ? DemoNames.Female : DemoNames.Male) : null;
                        var last = kit.Pick(DemoNames.Surnames);
                        var born = new DateOnly(session.StartDate.Year - AgeFor(level), 1, 1).AddDays(Rng.Next(0, 365));
                        var admittedYear = session.StartDate.Year - Math.Min(level.Order - 1, Rng.Next(0, level.Order));
                        var dto = await students.CreateAsync(new CreateStudentRequest($"{plan.Prefix}/{admittedYear}/{number:0000}", first, middle == first ? null : middle,
                            last, gender, born, cls.Id, new DateOnly(admittedYear, 9, 1) > kit.Today ? session.StartDate : new DateOnly(admittedYear, 9, 1)), ct);
                        var enrolment = await db.Enrolments.AsNoTracking().Where(e => e.StudentId == dto.Id && e.SessionId == session.Id).Select(e => e.Id).FirstAsync(ct);
                        pupils.Add(new Pupil(dto.Id, enrolment, cls, level, first, last, gender, i));
                    }
                    db.ChangeTracker.Clear(); // keep each save small: the service saves through this context
                }
                await tx.CommitAsync(ct);
            }
            report.Count("students", pupils.Count);

            if (!plan.Full) return;
            // A few student logins in levels that have them, made as the school makes them (synthetic address, no password: the school
            // sets one on the student's page before the student signs in on the school's page).
            var users = sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
            foreach (var p in pupils.Where(p => p.Level.HasStudentLogins && p.Index <= 2 && p.Class.Arm == "A" && p.Level.Stage is Stage.Jss or Stage.Sss).Take(6))
            {
                var student = await db.Students.FirstAsync(s => s.Id == p.StudentId, ct);
                var email = StudentLogins.EmailFor(student.AdmissionNo, tenant.Slug);
                var user = await users.FindByEmailAsync(email);
                if (user is null)
                {
                    user = new AppUser { FullName = $"{p.FirstName} {p.LastName}", Email = email, UserName = email, IsDemo = true };
                    var created = await users.CreateAsync(user);
                    if (!created.Succeeded) throw new InvalidOperationException("Could not create a demo student login.");
                }
                student.UserId = user.Id;
                report.Logins.Add(new DemoLogin(Label, $"Student {p.Class.Name} (admission no. {student.AdmissionNo}; the school sets the password)", email));
            }
            await db.SaveChangesAsync(ct);
        });

        // ---------- Parents ----------

        private async Task FamiliesAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var guardians = new List<Guardian>();
            var links = new List<StudentGuardian>();
            var plusParents = 0;
            var parentWithTwo = false;
            var byFamily = new List<(Guardian G, List<Pupil> Kids)>();
            var remaining = pupils.ToList();
            var familyNo = 0;
            while (remaining.Count > 0)
            {
                var first = remaining[0];
                remaining.RemoveAt(0);
                var kids = new List<Pupil> { first };
                // About one family in five has a second child in another level of the school.
                if (Rng.NextDouble() < 0.2)
                {
                    // (The first pupil of each class with a plus-address teacher heads a family of their own: that family gets a plus-address.)
                    var sibling = remaining.FirstOrDefault(p => p.Level.Id != first.Level.Id && Math.Abs(p.Level.Order - first.Level.Order) is >= 2 and <= 6
                        && !(p.Index == 1 && plan.PlusClassTeachers.Contains(p.Class.Name)) && Rng.NextDouble() < 0.15);
                    if (sibling is not null)
                    {
                        kids.Add(sibling);
                        remaining.Remove(sibling);
                    }
                }
                familyNo++;
                var mother = Rng.NextDouble() < 0.55;
                var name = $"{(mother ? "Mrs." : "Mr.")} {kit.Pick(mother ? DemoNames.Female : DemoNames.Male)} {first.LastName}";
                // Plus-address parents: the first family of the classes whose teachers have plus-addresses, and one family with two children.
                var plus = plan.PlusParents > 0 && plusParents < plan.PlusParents
                    && ((first.Index == 1 && plan.PlusClassTeachers.Contains(first.Class.Name)) || (kids.Count > 1 && !parentWithTwo));
                parentWithTwo |= plus && kids.Count > 1;
                string email;
                Guid? userId = null;
                if (plus)
                {
                    plusParents++;
                    email = kit.PlusEmail($"parent{plusParents:00}");
                    userId = (await kit.EnsureUserAsync(email, name, ct)).Id;
                    report.Logins.Add(new DemoLogin(Label, $"Parent of {string.Join(" and ", kids.Select(k => $"{k.FirstName} ({k.Class.Name})"))}", email));
                }
                else email = DemoKit.BulkEmail($"school.{plan.Prefix.ToLowerInvariant()}.parent{familyNo:0000}");
                var g = new Guardian { FullName = name, Phone = "+234" + DemoNames.Phone(Rng)[1..], Email = email, UserId = userId };
                guardians.Add(g);
                byFamily.Add((g, kids));
                foreach (var k in kids)
                    links.Add(new StudentGuardian { StudentId = k.StudentId, GuardianId = g.Id, Relationship = mother ? "Mother" : "Father", IsPrimary = true });
            }
            await DemoKit.BulkInsertAsync(db, guardians, ct);
            await DemoKit.BulkInsertAsync(db, links, ct);
            report.Count("parents", guardians.Count);
            parents = byFamily;
        });

        private List<(Guardian G, List<Pupil> Kids)> parents = [];

        // ---------- Timetable ----------

        private static readonly (TimeOnly Start, TimeOnly End)[] Periods =
        [
            (new(8, 0), new(8, 40)), (new(8, 40), new(9, 20)), (new(9, 20), new(10, 0)), (new(10, 30), new(11, 10)), (new(11, 10), new(11, 50)),
            (new(12, 30), new(13, 10)),
        ];

        private readonly List<TimetableSlot> slots = [];

        private async Task TimetableAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            SchoolDay[] days = [SchoolDay.Mon, SchoolDay.Tue, SchoolDay.Wed, SchoolDay.Thu, SchoolDay.Fri];
            foreach (var (cls, ci) in classes.Select((c, i) => (c, i)))
            {
                var mine = classSubjects.Where(c => c.ClassId == cls.Id).ToList();
                for (var d = 0; d < days.Length; d++)
                    for (var p = 0; p < Periods.Length; p++)
                    {
                        var cs = mine[(d * Periods.Length + p + ci) % mine.Count];
                        slots.Add(new TimetableSlot { ClassId = cls.Id, Day = days[d], Period = p + 1, Start = Periods[p].Start, End = Periods[p].End, ClassSubjectId = cs.Id });
                    }
            }
            await DemoKit.BulkInsertAsync(db, slots, ct);
            report.Count("timetable periods", slots.Count);
        });

        // ---------- Attendance ----------

        private AttendanceStatus Mark()
        {
            var r = Rng.NextDouble();
            return r < 0.91 ? AttendanceStatus.Present : r < 0.95 ? AttendanceStatus.Late : r < 0.985 ? AttendanceStatus.Absent : AttendanceStatus.Excused;
        }

        private async Task AttendanceAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var registers = new List<AttendanceRegister>();
            var marks = new List<AttendanceMark>();
            foreach (var cls in classes)
            {
                var roll = pupils.Where(p => p.Class.Id == cls.Id).ToList();
                foreach (var day in schoolDays)
                {
                    var reg = new AttendanceRegister { ClassId = cls.Id, Date = day, TakenByStaffId = classTeacher[cls.Id].Id, CreatedAt = DemoKit.At(day, 8, 5) };
                    registers.Add(reg);
                    foreach (var p in roll) marks.Add(new AttendanceMark { RegisterId = reg.Id, EnrolmentId = p.EnrolmentId, Status = Mark() });
                }
            }
            await DemoKit.BulkInsertAsync(db, registers, ct);
            await DemoKit.BulkInsertAsync(db, marks, ct);
            report.Count("attendance registers", registers.Count);
            report.Count("attendance marks", marks.Count);

            if (!plan.Full) return;
            // Subject attendance for the secondary A arms over the last two weeks, period by period from the timetable.
            var subjectRegisters = new List<SubjectRegister>();
            var subjectMarks = new List<SubjectAttendanceMark>();
            foreach (var cls in classes.Where(c => c.Arm == "A" && levelOf[c.Id].Stage is Stage.Jss or Stage.Sss))
            {
                var roll = pupils.Where(p => p.Class.Id == cls.Id).ToList();
                foreach (var day in schoolDays.TakeLast(10))
                {
                    var dayKey = Enum.Parse<SchoolDay>(day.DayOfWeek.ToString()[..3]);
                    foreach (var slot in slots.Where(s => s.ClassId == cls.Id && s.Day == dayKey))
                    {
                        var teacher = classSubjects.First(c => c.Id == slot.ClassSubjectId).TeacherStaffId;
                        var reg = new SubjectRegister
                        {
                            ClassId = cls.Id, ClassSubjectId = slot.ClassSubjectId, TermId = term.Id, Date = day, Period = slot.Period, Start = slot.Start,
                            End = slot.End, TakenByStaffId = teacher,
                        };
                        subjectRegisters.Add(reg);
                        foreach (var p in roll) subjectMarks.Add(new SubjectAttendanceMark { RegisterId = reg.Id, EnrolmentId = p.EnrolmentId, Status = Mark() });
                    }
                }
            }
            await DemoKit.BulkInsertAsync(db, subjectRegisters, ct);
            await DemoKit.BulkInsertAsync(db, subjectMarks, ct);
            report.Count("subject attendance marks", subjectMarks.Count);
        });

        // ---------- Scores and results (ResultService) ----------

        private async Task ScoresAndResultsAsync(CancellationToken ct)
        {
            var published = new HashSet<Guid>();
            await InSchoolAsync(async (sp, db) =>
            {
                var academic = sp.GetRequiredService<AcademicService>();
                var scores = new List<Score>();
                var ratings = new List<DevelopmentalRating>();
                var developmental = sp.GetRequiredService<DevelopmentalService>();
                foreach (var cls in classes)
                {
                    var level = levelOf[cls.Id];
                    var roll = pupils.Where(p => p.Class.Id == cls.Id).ToList();
                    if (level.AssessmentMode == AssessmentMode.Developmental)
                    {
                        var areas = await developmental.AreasForAsync(level.Id, ct);
                        var scale = await db.DevelopmentalScales.Where(s => s.LevelId == level.Id || s.LevelId == null).OrderBy(s => s.LevelId == null).ThenBy(s => s.Order).ToListAsync(ct);
                        if (areas.Count == 0 || scale.Count == 0) continue;
                        foreach (var p in roll)
                            foreach (var a in areas)
                                ratings.Add(new DevelopmentalRating { EnrolmentId = p.EnrolmentId, TermId = term.Id, AreaId = a.Id, ScaleId = scale[Math.Min(scale.Count - 1, Rng.Next(0, 3))].Id });
                        continue;
                    }
                    var components = await academic.EnsureSchemeAsync(level.Id, ct);
                    // Each pupil has an ability that carries across subjects, so positions look real.
                    foreach (var p in roll)
                    {
                        var ability = 0.45 + Rng.NextDouble() * 0.5;
                        foreach (var cs in classSubjects.Where(c => c.ClassId == cls.Id))
                            foreach (var c in components)
                            {
                                var share = Math.Clamp(ability + (Rng.NextDouble() - 0.5) * 0.3, 0.15, 1.0);
                                scores.Add(new Score
                                {
                                    EnrolmentId = p.EnrolmentId, ClassSubjectId = cs.Id, TermId = term.Id, ComponentId = c.Id,
                                    Value = Math.Round(c.MaxScore * (decimal)share), EnteredByStaffId = cs.TeacherStaffId,
                                });
                            }
                    }
                    // Most classes publish; the rest are still being marked.
                    if (cls.Arm == "A" || level.Stage == Stage.Sss) published.Add(cls.Id);
                }
                await DemoKit.BulkInsertAsync(db, scores, ct);
                await DemoKit.BulkInsertAsync(db, ratings, ct);
                report.Count("scores", scores.Count);
                report.Count("developmental ratings", ratings.Count);
            });

            await InSchoolAsync(async (sp, db) =>
            {
                var results = sp.GetRequiredService<ResultService>();
                foreach (var cls in classes) await results.ComputeAsync(cls.Id, term.Id, ct);
                var principal = (staff.GetValueOrDefault("principal") ?? staff["headteacher"]).UserId;
                db.Set<TermResultLock>().AddRange(published.Select(id => new TermResultLock { ClassId = id, TermId = term.Id, LockedAt = kit.Now.AddHours(-6), LockedBy = principal }));
                await db.SaveChangesAsync(ct);
                foreach (var id in published) await results.PublishAsync(id, term.Id, ct);
                report.Count("term results", await db.TermResults.CountAsync(r => r.TermId == term.Id, ct));
                report.Count("classes with published results", published.Count);
            });
        }

        // ---------- Transport and hostel ----------

        private async Task TransportAndHostelAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var buses = new[]
            {
                new SchoolBus { Name = "Bus 1 (Coaster)", PlateNo = "LND 482 KJ", Capacity = 30, DriverName = "Mr. Sunday Okoro", DriverPhone = "+2348034561230" },
                new SchoolBus { Name = "Bus 2 (Hiace)", PlateNo = "EPE 117 XA", Capacity = 18, DriverName = "Mr. Bello Usman", DriverPhone = "+2348055512341" },
            };
            db.Set<SchoolBus>().AddRange(buses);
            (string Name, long Fee, string[] Stops)[] routes =
            [
                ("Ajah route", 4_500_000, ["Abraham Adesanya roundabout", "Ajah under-bridge", "Ilaje bus stop", "Jakande roundabout"]),
                ("Ikoyi and VI route", 6_000_000, ["Falomo roundabout", "Awolowo Road", "Adeola Odeku", "Ozumba Mbadiwe"]),
                ("Chevron route", 3_500_000, ["Chevron Drive", "Orchid Road", "Ikota gate", "VGC gate"]),
            ];
            var stops = new List<TransportStop>();
            var routeRows = new List<TransportRoute>();
            foreach (var (r, i) in routes.Select((r, i) => (r, i)))
            {
                var route = new TransportRoute { Name = r.Name, FeeMinor = r.Fee, BusId = buses[i % 2].Id, Description = $"Morning pick-up and afternoon drop-off ({r.Stops.Length} stops)." };
                routeRows.Add(route);
                for (var s = 0; s < r.Stops.Length; s++)
                    stops.Add(new TransportStop { RouteId = route.Id, Name = r.Stops[s], Order = s + 1, PickupTime = new TimeOnly(6, 30).AddMinutes(10 * s), DropOffTime = new TimeOnly(14, 45).AddMinutes(10 * s) });
            }
            db.Set<TransportRoute>().AddRange(routeRows);
            db.Set<TransportStop>().AddRange(stops);
            var riders = pupils.Where(p => p.Level.Stage is not Stage.Sss && Rng.NextDouble() < 0.12).ToList();
            foreach (var p in riders)
            {
                var route = kit.Pick(routeRows);
                db.Set<TransportAssignment>().Add(new TransportAssignment { StudentId = p.StudentId, TermId = term.Id, RouteId = route.Id, StopId = kit.Pick(stops.Where(s => s.RouteId == route.Id).ToList()).Id });
            }

            var hostels = new[]
            {
                new Hostel { Name = "Unity House (boys)", Gender = "Male", FeeMinor = 25_000_000 },
                new Hostel { Name = "Grace House (girls)", Gender = "Female", FeeMinor = 25_000_000 },
            };
            db.Set<Hostel>().AddRange(hostels);
            var beds = new Dictionary<Guid, List<HostelBed>>();
            foreach (var h in hostels)
            {
                beds[h.Id] = [];
                for (var r = 1; r <= 4; r++)
                {
                    var room = new HostelRoom { HostelId = h.Id, Name = $"Room {r}" };
                    db.Set<HostelRoom>().Add(room);
                    for (var b = 1; b <= 6; b++)
                    {
                        var bed = new HostelBed { RoomId = room.Id, Label = $"{r}{(char)('A' + b - 1)}" };
                        db.Set<HostelBed>().Add(bed);
                        beds[h.Id].Add(bed);
                    }
                }
            }
            var boarders = pupils.Where(p => p.Level.Stage is Stage.Sss or Stage.Jss && p.Level.Order >= 12 && Rng.NextDouble() < 0.35).ToList();
            var used = new Dictionary<Guid, int> { [hostels[0].Id] = 0, [hostels[1].Id] = 0 };
            var allocated = new List<Pupil>();
            foreach (var p in boarders)
            {
                var h = p.Gender == Gender.Male ? hostels[0] : hostels[1];
                if (used[h.Id] >= beds[h.Id].Count) continue;
                db.Set<BedAllocation>().Add(new BedAllocation { BedId = beds[h.Id][used[h.Id]++].Id, StudentId = p.StudentId, TermId = term.Id });
                allocated.Add(p);
            }
            var house = staff["housemaster"].UserId;
            if (allocated.Count >= 2)
            {
                var a = allocated[0];
                var parentUser = parents.FirstOrDefault(f => f.Kids.Contains(a)).G?.UserId ?? house;
                db.Set<ExeatRequest>().Add(new ExeatRequest
                {
                    StudentId = a.StudentId, LeaveAt = DemoKit.At(lastDay.AddDays(-12), 15), ReturnAt = DemoKit.At(lastDay.AddDays(-10), 17),
                    Reason = "Family wedding in Ibadan.", Status = ExeatStatus.Approved, RequestedByUserId = parentUser, ByParent = parentUser != house,
                    DecidedByUserId = house, DecidedAt = DemoKit.At(lastDay.AddDays(-13), 10), DecisionNote = "Approved. Return by 5pm Sunday.",
                });
                db.Set<ExeatRequest>().Add(new ExeatRequest
                {
                    StudentId = allocated[1].StudentId, LeaveAt = DemoKit.At(kit.Today.AddDays(2), 14), ReturnAt = DemoKit.At(kit.Today.AddDays(4), 17),
                    Reason = "Hospital appointment (dental review).", Status = ExeatStatus.Pending, RequestedByUserId = house,
                });
            }
            await db.SaveChangesAsync(ct);
            report.Count("transport riders", riders.Count);
            report.Count("boarders", allocated.Count);
            report.Count("exeats", allocated.Count >= 2 ? 2 : 0);
        });

        // ---------- Library ----------

        private static readonly (string Title, string Author, string Category)[] Books =
        [
            ("Things Fall Apart", "Chinua Achebe", "Literature"), ("Arrow of God", "Chinua Achebe", "Literature"), ("The Lion and the Jewel", "Wole Soyinka", "Drama"),
            ("Purple Hibiscus", "Chimamanda Ngozi Adichie", "Literature"), ("Half of a Yellow Sun", "Chimamanda Ngozi Adichie", "Literature"),
            ("The Concubine", "Elechi Amadi", "Literature"), ("Second Class Citizen", "Buchi Emecheta", "Literature"), ("An African Night's Entertainment", "Cyprian Ekwensi", "Literature"),
            ("Eze Goes to School", "Onuora Nzekwu", "Junior fiction"), ("Without a Silver Spoon", "Eddie Iroh", "Junior fiction"), ("The Drummer Boy", "Cyprian Ekwensi", "Junior fiction"),
            ("New General Mathematics for SSS 1", "M. F. Macrae", "Mathematics"), ("New General Mathematics for SSS 2", "M. F. Macrae", "Mathematics"),
            ("Essential Mathematics for JSS 1", "A. J. S. Tuttuh-Adegun", "Mathematics"), ("New School Physics", "M. W. Anyakoha", "Science"),
            ("New School Chemistry", "Osei Yaw Ababio", "Science"), ("Modern Biology", "Sarojini T. Ramalingam", "Science"), ("Basic Science for JSS", "STAN", "Science"),
            ("Oxford Advanced Learner's Dictionary", "Oxford", "Reference"), ("Atlas for Nigerian Schools", "Macmillan", "Reference"),
            ("Comprehensive Certificate Economics", "J. U. Anyaele", "Social sciences"), ("Government for Senior Secondary Schools", "Ojo and Oyediran", "Social sciences"),
            ("Intensive English for JSS", "Evans", "English"), ("Countdown to WASSCE English", "Evans", "English"), ("Ladybird Read It Yourself: The Ugly Duckling", "Ladybird", "Early readers"),
            ("Chike and the River", "Chinua Achebe", "Junior fiction"), ("Sugar Girl", "Kola Onadipe", "Junior fiction"), ("The Passport of Mallam Ilia", "Cyprian Ekwensi", "Junior fiction"),
        ];

        private async Task LibraryAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var copies = new List<(LibraryCopy Copy, LibraryBook Book)>();
            var accession = 0;
            foreach (var (title, author, category) in Books)
            {
                var book = new LibraryBook { Title = title, Author = author, Category = category, Isbn = $"978{Rng.Next(100_000_000, 999_999_999)}{Rng.Next(0, 10)}" };
                db.Set<LibraryBook>().Add(book);
                for (var c = 0; c < Rng.Next(1, 4); c++)
                {
                    var copy = new LibraryCopy { BookId = book.Id, AccessionNo = $"{plan.Prefix}-L{++accession:0000}" };
                    db.Set<LibraryCopy>().Add(copy);
                    copies.Add((copy, book));
                }
            }
            var librarian = staff["librarian"].UserId;
            var readers = pupils.Where(p => p.Level.Order >= 6).OrderBy(_ => Rng.Next()).Take(30).ToList();
            int overdue = 0, onLoan = 0, returned = 0;
            for (var i = 0; i < readers.Count && i < copies.Count; i++)
            {
                var p = readers[i];
                var loaned = lastDay.AddDays(-Rng.Next(3, 40));
                var loan = new LibraryLoan
                {
                    CopyId = copies[i].Copy.Id, BorrowerKind = LibraryBorrowerKind.Student, StudentId = p.StudentId, LoanedOn = loaned, DueOn = loaned.AddDays(14),
                    LentByUserId = librarian,
                };
                if (i % 3 == 0)
                {
                    loan.ReturnedOn = loaned.AddDays(Rng.Next(5, 14));
                    loan.ReturnedByUserId = librarian;
                    returned++;
                }
                else if (loan.DueOn < kit.Today) overdue++;
                else onLoan++;
                db.Set<LibraryLoan>().Add(loan);
            }
            // A staff loan too.
            db.Set<LibraryLoan>().Add(new LibraryLoan
            {
                CopyId = copies[^1].Copy.Id, BorrowerKind = LibraryBorrowerKind.Staff, StaffId = staff["english.sss"].Id, LoanedOn = lastDay.AddDays(-5),
                DueOn = lastDay.AddDays(9), LentByUserId = librarian,
            });
            await db.SaveChangesAsync(ct);
            report.Count("library books", Books.Length);
            report.Count("library loans", readers.Count + 1);
            report.Count("overdue loans", overdue);
        });

        // ---------- Fees (FeeService and FeePaymentService) ----------

        private static long Tuition(Stage stage) => stage switch
        {
            Stage.Creche => 18_000_000, Stage.Nursery => 20_000_000, Stage.Primary => 25_000_000, Stage.Jss => 32_000_000, _ => 38_000_000,
        };

        private async Task FeesAsync(CancellationToken ct)
        {
            await InSchoolAsync(async (sp, db) =>
            {
                FeeItem Item(string name, bool optional) => new() { Name = name, IsOptional = optional };
                var tuition = Item("Tuition", false);
                var development = Item("Development levy", false);
                var pta = Item("PTA levy", false);
                var books = Item("Books and stationery", true);
                var uniform = Item("Uniform", true);
                db.Set<FeeItem>().AddRange(tuition, development, pta, books, uniform);
                foreach (var level in levels)
                {
                    db.Set<FeeStructureLine>().AddRange(
                        new FeeStructureLine { TermId = term.Id, LevelId = level.Id, FeeItemId = tuition.Id, AmountMinor = Tuition(level.Stage) },
                        new FeeStructureLine { TermId = term.Id, LevelId = level.Id, FeeItemId = development.Id, AmountMinor = 2_500_000 },
                        new FeeStructureLine { TermId = term.Id, LevelId = level.Id, FeeItemId = pta.Id, AmountMinor = 500_000 },
                        new FeeStructureLine { TermId = term.Id, LevelId = level.Id, FeeItemId = books.Id, AmountMinor = 1_500_000 + 250_000 * level.Order },
                        new FeeStructureLine { TermId = term.Id, LevelId = level.Id, FeeItemId = uniform.Id, AmountMinor = 1_200_000 });
                }
                await db.SaveChangesAsync(ct);
                var generated = await sp.GetRequiredService<FeeService>().GenerateAsync(new GenerateInvoicesRequest(term.Id), ct);
                report.Count("fee invoices", generated.Created);
            });

            // The bursar records what parents paid: most in full, some in part, some nothing yet (debtors).
            var bursar = staff["bursar"];
            await kit.InBusinessAsync(tenant.Id, bursar.UserId, MemberRole.Accountant, async (sp, db) =>
            {
                var payments = sp.GetRequiredService<FeePaymentService>();
                var invoices = await db.StudentInvoices.AsNoTracking().Where(i => i.TermId == term.Id).OrderBy(i => i.Number).Select(i => new { i.Id, i.Balance }).ToListAsync(ct);
                string[] methods = ["Transfer", "Transfer", "Cash", "Pos"];
                int full = 0, part = 0;
                // One transaction for the lot, as the payments import does (RecordAsync joins an open transaction).
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                foreach (var inv in invoices)
                {
                    var r = Rng.NextDouble();
                    if (r >= 0.8 || inv.Balance <= 0) continue;
                    var paidOn = term.StartDate.AddDays(Rng.Next(0, Math.Max(1, lastDay.DayNumber - term.StartDate.DayNumber)));
                    if (paidOn > kit.Today) paidOn = kit.Today;
                    var amount = r < 0.55 ? inv.Balance : inv.Balance / 100 * Rng.Next(30, 70) / 1000 * 1000;
                    if (amount <= 0) continue;
                    await payments.RecordAsync(inv.Id, new RecordPaymentRequest(amount, kit.Pick(methods), $"DEMO-{Rng.Next(100000, 999999)}", paidOn), ct);
                    db.ChangeTracker.Clear();
                    if (amount == inv.Balance) full++; else part++;
                }
                await tx.CommitAsync(ct);
                report.Count("fee payments", full + part);
                report.Count("invoices owing", invoices.Count - full);
            });
        }

        // ---------- Homework and CBT ----------

        private ClassSubject Cs(SchoolClass cls, string code) => classSubjects.First(c => c.ClassId == cls.Id && SubjectCode(c) == code);

        private async Task HomeworkAndCbtAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var assignments = new List<Assignment>();
            var submissions = new List<AssignmentSubmission>();
            foreach (var cls in classes.Where(c => levelOf[c.Id].Stage is Stage.Primary or Stage.Jss or Stage.Sss))
            {
                var roll = pupils.Where(p => p.Class.Id == cls.Id).ToList();
                foreach (var (code, title, days) in new[] { ("MTH", "Fractions and decimals exercise", -9), ("ENG", "Composition: My best holiday", -4), ("MTH", "Word problems worksheet", 3) })
                {
                    var cs = Cs(cls, code);
                    var teacherUser = staff.Values.First(s => s.Id == cs.TeacherStaffId).UserId;
                    var due = DemoKit.At(kit.Today.AddDays(days), 16);
                    var a = new Assignment
                    {
                        ClassSubjectId = cs.Id, TermId = term.Id, Title = title, Instructions = $"Complete the {title.ToLowerInvariant()} in your exercise book and upload a photo or type your answers.",
                        DueAt = due, MaxMarks = 10, CreatedBy = teacherUser, CreatedAt = due.AddDays(-7),
                    };
                    assignments.Add(a);
                    if (days > 0) continue;
                    foreach (var p in roll)
                    {
                        if (Rng.NextDouble() < 0.2) continue;
                        var submitted = due.AddHours(-Rng.Next(-20, 72));
                        var marked = days < -5 && Rng.NextDouble() < 0.8;
                        submissions.Add(new AssignmentSubmission
                        {
                            AssignmentId = a.Id, EnrolmentId = p.EnrolmentId, Body = "Answers typed in the portal.", SubmittedAt = submitted, Late = submitted > due,
                            Mark = marked ? Rng.Next(4, 11) : null, Feedback = marked ? kit.Pick(["Good work.", "Neat and correct.", "Show your working.", "Well done, keep it up."]) : null,
                            MarkedByStaffId = marked ? cs.TeacherStaffId : null, Status = marked ? AssignmentSubmissionStatus.Returned : AssignmentSubmissionStatus.Received,
                        });
                    }
                }
            }
            await DemoKit.BulkInsertAsync(db, assignments, ct);
            await DemoKit.BulkInsertAsync(db, submissions, ct);
            report.Count("assignments", assignments.Count);
            report.Count("assignment submissions", submissions.Count);

            // CBT: a JSS 1 mathematics question bank, a closed paper with marked attempts and an upcoming one.
            var jss1 = levels.First(l => l.Name == "JSS 1");
            var maths = subjects["MTH"];
            var author = staff["maths.jss"].UserId;
            (string Stem, string[] Options, int Correct)[] objective =
            [
                ("What is 3/4 + 1/8?", ["7/8", "4/12", "1", "5/8"], 0), ("Express 0.35 as a fraction in its lowest terms.", ["35/100", "7/20", "3/5", "7/10"], 1),
                ("Round 4,786 to the nearest hundred.", ["4,700", "4,790", "4,800", "5,000"], 2), ("What is the LCM of 4, 6 and 8?", ["12", "24", "48", "16"], 1),
                ("Simplify 2x + 3x - x.", ["4x", "5x", "6x", "4"], 0), ("Which of these is a prime number?", ["21", "27", "29", "33"], 2),
                ("What is 15% of 200?", ["15", "20", "30", "35"], 2), ("The HCF of 18 and 24 is", ["3", "6", "8", "12"], 1),
                ("Convert 101 (base two) to base ten.", ["3", "4", "5", "6"], 2), ("What is the value of 2 to the power 5?", ["10", "25", "32", "64"], 2),
                ("A triangle has angles 50 and 60 degrees. The third angle is", ["60", "70", "80", "90"], 1), ("Which is the largest: 0.6, 5/8, 0.59, 3/5?", ["0.6", "5/8", "0.59", "3/5"], 1),
            ];
            var bank = objective.Select(q => new BankQuestion
            {
                SubjectId = maths.Id, LevelId = jss1.Id, Stem = q.Stem, Options = [.. q.Options], CorrectIndex = q.Correct, Marks = 1, CreatedBy = author, Kind = QuestionKind.Objective,
            }).ToList();
            bank.Add(new BankQuestion
            {
                SubjectId = maths.Id, LevelId = jss1.Id, Stem = "A trader bought 40 oranges for N2,000 and sold them at N70 each. Find the profit and the profit per cent.",
                Marks = 4, CreatedBy = author, Kind = QuestionKind.Theory, CorrectIndex = -1, Guide = "Cost N2,000; sales 40 x 70 = N2,800; profit N800 (2 marks); 800/2000 x 100 = 40% (2 marks).",
            });
            db.Set<BankQuestion>().AddRange(bank);
            var closed = new CbtPaper
            {
                ClassSubjectId = Cs(classes.First(c => c.Name == "JSS 1A"), "MTH").Id, TermId = term.Id, Title = "JSS 1 Mathematics mid-term test", DurationMinutes = 30,
                OpenAt = DemoKit.At(kit.Today.AddDays(-14), 9), CloseAt = DemoKit.At(kit.Today.AddDays(-14), 12), PublishedAt = DemoKit.At(kit.Today.AddDays(-16), 10),
                ReleasedKeyAt = DemoKit.At(kit.Today.AddDays(-10), 10), CreatedBy = author,
            };
            var upcoming = new CbtPaper
            {
                ClassSubjectId = Cs(classes.First(c => c.Name == "JSS 1B"), "MTH").Id, TermId = term.Id, Title = "JSS 1 Mathematics revision quiz", DurationMinutes = 20,
                OpenAt = DemoKit.At(kit.Today.AddDays(3), 9), CloseAt = DemoKit.At(kit.Today.AddDays(3), 15), PublishedAt = kit.Now.AddHours(-2), CreatedBy = author, DrawCount = 0,
            };
            db.Set<CbtPaper>().AddRange(closed, upcoming);
            foreach (var paper in new[] { closed, upcoming })
                for (var i = 0; i < bank.Count; i++) db.Set<CbtPaperPick>().Add(new CbtPaperPick { PaperId = paper.Id, BankQuestionId = bank[i].Id, Order = i + 1 });
            var attempts = 0;
            foreach (var p in pupils.Where(p => p.Class.Name == "JSS 1A"))
            {
                if (Rng.NextDouble() < 0.15) continue;
                var started = closed.OpenAt.AddMinutes(Rng.Next(0, 20));
                var attempt = new CbtAttempt { PaperId = closed.Id, EnrolmentId = p.EnrolmentId, StartedAt = started, DeadlineAt = started.AddMinutes(30), SubmittedAt = started.AddMinutes(Rng.Next(12, 29)) };
                decimal total = 0;
                var theoryMarked = Rng.NextDouble() < 0.6;
                var order = Enumerable.Range(0, bank.Count).OrderBy(_ => Rng.Next()).ToList();
                for (var k = 0; k < order.Count; k++)
                {
                    var q = bank[order[k]];
                    if (q.Kind == QuestionKind.Theory)
                    {
                        decimal? awarded = theoryMarked ? Rng.Next(1, 5) : null;
                        total += awarded ?? 0;
                        db.Set<CbtAttemptItem>().Add(new CbtAttemptItem
                        {
                            AttemptId = attempt.Id, BankQuestionId = q.Id, Order = k + 1, Stem = q.Stem, CorrectShownIndex = -1, Marks = q.Marks, Kind = QuestionKind.Theory,
                            AnswerText = "Profit = 2800 - 2000 = N800. Profit per cent = 800/2000 x 100 = 40%.", MarksAwarded = awarded,
                            TeacherComment = theoryMarked ? "Good method." : null, MarkedBy = theoryMarked ? author : null, MarkedAt = theoryMarked ? closed.CloseAt.AddDays(1) : null,
                        });
                        continue;
                    }
                    var optionOrder = Enumerable.Range(0, q.Options.Count).OrderBy(_ => Rng.Next()).ToList();
                    var correctShown = optionOrder.IndexOf(q.CorrectIndex);
                    var chosen = Rng.NextDouble() < 0.7 ? correctShown : Rng.Next(0, q.Options.Count);
                    var marks = chosen == correctShown ? q.Marks : 0;
                    total += marks;
                    db.Set<CbtAttemptItem>().Add(new CbtAttemptItem
                    {
                        AttemptId = attempt.Id, BankQuestionId = q.Id, Order = k + 1, Stem = q.Stem, Options = optionOrder.Select(o => q.Options[o]).ToList(),
                        OptionOrder = optionOrder, CorrectShownIndex = correctShown, Marks = q.Marks, ChosenIndex = chosen, MarksAwarded = marks, Kind = QuestionKind.Objective,
                    });
                }
                attempt.TotalMarks = total;
                attempt.AutoMarked = true;
                db.Set<CbtAttempt>().Add(attempt);
                attempts++;
            }
            await db.SaveChangesAsync(ct);
            report.Count("CBT questions", bank.Count);
            report.Count("CBT papers", 2);
            report.Count("CBT attempts", attempts);
        });

        // ---------- Lesson plans and the exam timetable ----------

        private async Task LessonPlansAndExamsAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var weeks = Math.Max(1, (lastDay.DayNumber - term.StartDate.DayNumber) / 7 + 1);
            var count = 0;
            var principal = staff["principal"].UserId;
            string[] topics = ["Number bases", "Fractions", "Algebraic expressions", "Simple equations", "Angles and lines", "Plane shapes", "Perimeter and area",
                "Ratio and proportion", "Percentages", "Statistics: data collection", "Revision", "Examination week"];
            foreach (var cs in classSubjects.Where(c => c.TeacherStaffId == staff["maths.jss"].Id || c.TeacherStaffId == staff["english.jss"].Id))
            {
                var teacher = staff.Values.First(s => s.Id == cs.TeacherStaffId).UserId;
                for (var w = 1; w <= Math.Min(weeks + 1, 12); w++)
                {
                    var status = w < weeks - 1 ? LessonPlanStatus.Accepted : w == weeks - 1 ? LessonPlanStatus.Submitted : w == weeks ? (Rng.NextDouble() < 0.3 ? LessonPlanStatus.Returned : LessonPlanStatus.Submitted) : LessonPlanStatus.Draft;
                    var topic = topics[(w - 1) % topics.Length];
                    db.Set<LessonPlan>().Add(new LessonPlan
                    {
                        ClassSubjectId = cs.Id, TermId = term.Id, Week = w, Date = term.StartDate.AddDays(7 * (w - 1)), Topic = topic,
                        Objectives = $"By the end of the lesson, students should be able to explain and apply {topic.ToLowerInvariant()}.",
                        Materials = "Textbook, whiteboard, charts, exercise books.", Methods = "Demonstration, discussion and guided practice.",
                        Activities = "Teacher explains with examples; students solve problems in pairs; class review.", PreviousKnowledge = "Students have met related work in the previous class.",
                        Introduction = "A short quiz on last week's work.", Presentation = "Step 1: definitions. Step 2: worked examples. Step 3: practice.",
                        Conclusion = "Summary of key points.", Evaluation = "Five class-work questions.", Status = status,
                        SubmittedAt = status == LessonPlanStatus.Draft ? null : DemoKit.At(term.StartDate.AddDays(7 * (w - 1) - 2), 18),
                        ReviewedBy = status is LessonPlanStatus.Accepted or LessonPlanStatus.Returned ? principal : null,
                        ReviewerNote = status == LessonPlanStatus.Returned ? "Please add an evaluation for weaker students." : null, CreatedBy = teacher,
                    });
                    count++;
                }
            }
            var period = new ExamPeriod
            {
                TermId = term.Id, Name = $"{term.Name} examinations", Kind = ExamPeriodKind.Examination, Start = term.EndDate.AddDays(-11), End = term.EndDate.AddDays(-5),
                PublishedAt = kit.Now.AddDays(-3),
            };
            db.Set<ExamPeriod>().Add(period);
            var sittings = 0;
            foreach (var cls in classes.Where(c => levelOf[c.Id].Stage is Stage.Jss or Stage.Sss && c.Arm == "A"))
            {
                var day = period.Start;
                foreach (var cs in classSubjects.Where(c => c.ClassId == cls.Id).Take(5))
                {
                    while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(1);
                    db.Set<ExamSitting>().Add(new ExamSitting
                    {
                        PeriodId = period.Id, ClassSubjectId = cs.Id, Date = day, Start = new TimeOnly(9, 0), End = new TimeOnly(11, 0), DurationMinutes = 120,
                        Venue = $"{cls.Name} classroom", Instructions = "Bring a pen, pencil and ruler. No phones.", InvigilatorStaffId = classTeacher[cls.Id].Id,
                    });
                    day = day.AddDays(1);
                    sittings++;
                }
            }
            await db.SaveChangesAsync(ct);
            report.Count("lesson plans", count);
            report.Count("exam sittings", sittings);
        });

        // ---------- Payroll ----------

        private async Task PayrollAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var names = await (from s in db.StaffProfiles join u in db.Users on s.UserId equals u.Id select new { s.Id, u.FullName, s.JobTitle, s.StaffNo }).ToListAsync(ct);
            string[] banks = ["GTBank", "Access Bank", "Zenith Bank", "First Bank", "UBA"];
            var salaries = new List<StaffSalary>();
            foreach (var s in names.Where(n => n.Id != staff["owner"].Id))
            {
                var basic = s.JobTitle switch { "Principal" => 45_000_000L, "Bursar" => 30_000_000L, _ => (long)Rng.Next(15, 26) * 1_000_000 };
                var allowances = new[] { new PayLineDto("Housing", basic / 5), new PayLineDto("Transport", 2_000_000) };
                var deductions = new[] { new PayLineDto("Pension (8%)", basic * 8 / 100), new PayLineDto("PAYE tax", basic * 7 / 100) };
                salaries.Add(new StaffSalary
                {
                    StaffId = s.Id, BasicMinor = basic, AllowancesJson = JsonSerializer.Serialize(allowances, json), DeductionsJson = JsonSerializer.Serialize(deductions, json),
                    BankName = kit.Pick(banks), AccountNumber = $"0{Rng.Next(100_000_000, 999_999_999)}", AccountName = s.FullName.Replace("Mrs. ", "").Replace("Mr. ", "").Replace("Dr. ", "").Replace("Mme. ", ""),
                });
            }
            db.Set<StaffSalary>().AddRange(salaries);
            var month = kit.Today.AddMonths(-1);
            var run = new PayrollRun { Year = month.Year, Month = month.Month, Status = PayrollRunStatus.Finalised, FinalisedAt = DemoKit.At(new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1), 15), FinalisedByUserId = Owner };
            db.Set<PayrollRun>().Add(run);
            long gross = 0;
            foreach (var s in salaries)
            {
                var n = names.First(x => x.Id == s.StaffId);
                var allow = JsonSerializer.Deserialize<List<PayLineDto>>(s.AllowancesJson, json)!.Sum(a => a.AmountMinor);
                var ded = JsonSerializer.Deserialize<List<PayLineDto>>(s.DeductionsJson, json)!.Sum(a => a.AmountMinor);
                gross += s.BasicMinor + allow;
                db.Set<Payslip>().Add(new Payslip
                {
                    RunId = run.Id, StaffId = s.StaffId, Name = n.FullName, JobTitle = n.JobTitle, StaffNo = n.StaffNo, BasicMinor = s.BasicMinor, AllowancesJson = s.AllowancesJson,
                    DeductionsJson = s.DeductionsJson, GrossMinor = s.BasicMinor + allow, DeductionsMinor = ded, NetMinor = s.BasicMinor + allow - ded,
                    BankName = s.BankName, AccountNumber = s.AccountNumber, AccountName = s.AccountName,
                });
            }
            var expense = new SchoolExpense
            {
                Category = PayrollService.ExpenseCategory, AmountMinor = gross, Date = new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1),
                Note = $"Payroll for {new DateOnly(month.Year, month.Month, 1):MMMM yyyy}: {salaries.Count} staff (finalised run)", RecordedBy = Owner, PayrollRunId = run.Id,
            };
            run.ExpenseId = expense.Id;
            db.Set<SchoolExpense>().Add(expense);
            db.Set<SchoolExpense>().AddRange(
                new SchoolExpense { Category = "Diesel", AmountMinor = 45_000_000, Date = kit.Today.AddDays(-20), Note = "Generator diesel, 500 litres", RecordedBy = staff["bursar"].UserId },
                new SchoolExpense { Category = "Maintenance", AmountMinor = 12_500_000, Date = kit.Today.AddDays(-8), Note = "Plumbing repairs, junior block", RecordedBy = staff["bursar"].UserId });
            await db.SaveChangesAsync(ct);
            report.Count("payslips", salaries.Count);
        });

        // ---------- Play ----------

        private async Task PlayAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var lists = new List<WordList>();
            foreach (var level in levels.Where(l => l.Stage is Stage.Nursery or Stage.Primary))
            {
                var teacher = staff[$"class:{level.Name}A"].UserId;
                lists.Add(new WordList
                {
                    LevelId = level.Id, Name = $"{level.Name} spelling words", CreatedBy = teacher,
                    Words = level.Stage == Stage.Nursery ? ["cat", "dog", "sun", "bag", "pen", "cup", "hat", "bus"]
                        : ["because", "friend", "school", "people", "market", "teacher", "beautiful", "library", "family", "weather"],
                });
            }
            db.Set<WordList>().AddRange(lists);
            (string Prompt, string Answer)[] teasers =
            [
                ("What has hands but cannot clap?", "A clock"), ("I am an odd number. Take away a letter and I become even. What number am I?", "Seven"),
                ("What gets wetter the more it dries?", "A towel"), ("How many months have 28 days?", "All twelve"),
                ("What can you catch but not throw?", "A cold"), ("Which word is spelt wrongly in every dictionary?", "Wrongly"),
            ];
            db.Set<BrainTeaser>().AddRange(teasers.Select(t => new BrainTeaser { Prompt = t.Prompt, Answer = t.Answer, CreatedBy = Owner }));
            var rounds = 0;
            foreach (var p in pupils.Where(p => p.Level.Stage is Stage.Nursery or Stage.Primary && p.Class.Arm == "A" && p.Index <= 6))
            {
                for (var r = 0; r < 2; r++)
                {
                    var game = kit.Pick(new[] { PlayGame.SpellingBee, PlayGame.TimesTables, PlayGame.Matching });
                    var started = DemoKit.At(kit.Today.AddDays(-Rng.Next(1, 20)), 13, Rng.Next(0, 50));
                    var max = 10;
                    var items = game == PlayGame.SpellingBee ? lists.First(l => l.LevelId == p.Level.Id).Words.Take(max).ToList()
                        : Enumerable.Range(0, max).Select(_ => $"{Rng.Next(2, 10)}x{Rng.Next(2, 10)}").ToList();
                    db.Set<PlayRound>().Add(new PlayRound
                    {
                        StudentId = p.StudentId, ClassId = p.Class.Id, Game = game, Items = items, StartedAt = started, FinishedAt = started.AddMinutes(Rng.Next(2, 6)),
                        Score = Rng.Next(4, items.Count + 1), MaxScore = items.Count,
                    });
                    rounds++;
                }
            }
            await db.SaveChangesAsync(ct);
            report.Count("play rounds", rounds);
        });

        // ---------- Announcements and messages ----------

        private async Task CommunicationAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var principal = staff["principal"].UserId;
            var jss = levels.Where(l => l.Stage == Stage.Jss).Select(l => l.Id).ToList();
            db.Set<Announcement>().AddRange(
                new Announcement
                {
                    Title = "Inter-house sports day", Body = "Our inter-house sports day holds on Friday at the school field from 9am. Parents are welcome. Pupils should wear their house T-shirts.",
                    Audience = AnnouncementAudience.School, PostedBy = principal, PostedAt = kit.Now.AddDays(-12),
                },
                new Announcement
                {
                    Title = "First term examinations", Body = $"Examinations begin on {term.EndDate.AddDays(-11):dddd d MMMM}. The timetable is on the portal. Please make sure fees are settled before then.",
                    Audience = AnnouncementAudience.School, PostedBy = principal, PostedAt = kit.Now.AddDays(-3),
                },
                new Announcement
                {
                    Title = "JSS excursion to the National Museum, Onikan", Body = "JSS students visit the National Museum next Wednesday. Consent forms are due by Monday. The trip fee is N5,000.",
                    Audience = AnnouncementAudience.Levels, LevelIds = jss, PostedBy = principal, PostedAt = kit.Now.AddDays(-6),
                },
                new Announcement
                {
                    Title = "Staff meeting", Body = "All staff meet in the hall on Monday at 2:30pm to review mid-term results and the examination timetable.",
                    Audience = AnnouncementAudience.Staff, PostedBy = principal, PostedAt = kit.Now.AddDays(-2),
                });
            var threads = 0;
            foreach (var (g, kids) in parents.Where(f => f.G.UserId is not null))
            {
                var child = kids[0];
                var teacher = classTeacher[child.Class.Id];
                var thread = new MessageThread { GuardianId = g.Id, StudentId = child.StudentId, StaffId = teacher.Id, LastMessageAt = kit.Now.AddDays(-1) };
                db.Set<MessageThread>().Add(thread);
                db.Set<Message>().AddRange(
                    new Message { ThreadId = thread.Id, SenderUserId = g.UserId!.Value, FromParent = true, Body = $"Good afternoon. Please how is {child.FirstName} coping with mathematics this term?", CreatedAt = kit.Now.AddDays(-2), ReadAt = kit.Now.AddDays(-2).AddHours(3) },
                    new Message { ThreadId = thread.Id, SenderUserId = teacher.UserId, FromParent = false, Body = $"Good evening. {child.FirstName} is doing well and participates in class. A little more practice on word problems at home will help.", CreatedAt = kit.Now.AddDays(-1) });
                threads++;
            }
            await db.SaveChangesAsync(ct);
            report.Count("announcements", 4);
            report.Count("message threads", threads);
        });

        // ---------- A class device for a nursery class ----------

        private async Task ClassDeviceAsync(CancellationToken ct) => await InSchoolAsync(async (sp, db) =>
        {
            var nursery = classes.First(c => c.Name == "Nursery 1A");
            var cls = await db.SchoolClasses.FirstAsync(c => c.Id == nursery.Id, ct);
            cls.DeviceSignInEnabled = true;
            // The device's token is random and thrown away: the tablet shows as registered; staff register a real one from the class page.
            db.Set<ClassDevice>().Add(new ClassDevice
            {
                ClassId = cls.Id, TokenHash = Codes.Sha256(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))), Label = "Nursery 1A tablet",
                ExpiresAt = kit.Now.AddDays(180), RegisteredBy = classTeacher[cls.Id].UserId, LastSeenAt = kit.Now.AddHours(-20),
            });
            await db.SaveChangesAsync(ct);
            report.Count("class devices", 1);
        });
    }
}
