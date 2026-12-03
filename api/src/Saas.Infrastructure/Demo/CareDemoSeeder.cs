using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Saas.Application.Billing;
using Saas.Application.Care;
using Saas.Application.School;
using Saas.Domain.Care;
using Saas.Domain.Core;
using Saas.Infrastructure.Persistence;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// CareLink demo data: a main hospital (about 200 patients, three months of outpatient, ward, lab, pharmacy, HMO, maternity and theatre
/// activity) and a smaller branch clinic in one branch group, both owned by the demo owner. Clinical free text is protected with
/// <see cref="ClinicalText"/> exactly as the services store it; numbers (patients, bills, receipts, samples) follow the services' formats and
/// the clinic's counters are moved past them; bill totals, balances and statuses come from <c>Saas.Application.Care.BillingService.Compute</c>.
/// Rows are inserted in bulk (no row-by-row audit). Only the kit's fixed-seed random source is used, so every run makes the same data.
/// </summary>
public sealed class CareDemoSeeder(ClinicalText clinicalText) : IDemoSeeder
{
    public string Product => Products.Care;
    private ClinicalText Text { get; } = clinicalText;

    public async Task<DemoSeedReport> SeedAsync(DemoKit kit, CancellationToken ct)
    {
        var report = new DemoSeedReport();
        var main = await kit.CreateBusinessAsync("care:main", "Demo Lifeline Specialist Hospital", "demo-lifeline-hospital", ct);
        var branch = await kit.CreateBusinessAsync("care:branch", "Demo Lifeline Clinic, Ajah", "demo-lifeline-ajah", ct);
        report.TenantIds.AddRange([main.Id, branch.Id]);
        report.Logins.Add(new DemoLogin(main.Name, "Medical director (owner)", kit.Owner.Email!));

        await new ClinicSeed(this, kit, main, report, MainPlan).RunAsync(ct);
        await new ClinicSeed(this, kit, branch, report, BranchPlan).RunAsync(ct);

        using (var scope = kit.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SkipRowAudit = true;
            var group = new BranchGroup { Name = "Lifeline Health Group", Product = Products.Care, OwnerUserId = kit.Owner.Id, HeadTenantId = main.Id };
            db.BranchGroups.Add(group);
            db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = main.Id, AddedByUserId = kit.Owner.Id });
            db.BranchGroupMembers.Add(new BranchGroupMember { GroupId = group.Id, TenantId = branch.Id, AddedByUserId = kit.Owner.Id });
            await db.SaveChangesAsync(ct);
            report.Count("branch groups", 1);
        }
        return report;
    }

    // ---------- What each clinic gets ----------

    internal sealed record StaffSpec(string Tag, string Name, MemberRole Role, ClinicalRole Clinical, string Title, bool Plus);

    internal sealed record ClinicPlan(string Prefix, string Address, string Phone, IReadOnlyList<StaffSpec> Staff, int Patients, int PortalPatients,
        int Days, double VisitsPerDay, int Admissions, int CurrentAdmissions, IReadOnlyList<(string Name, WardKind Kind, int Beds, long PriceMinor)> Wards,
        bool Theatre, bool Maternity, bool Hmo, int FutureAppointments);

    private static readonly ClinicPlan MainPlan = new("LSH", "14 Allen Avenue, Ikeja, Lagos", "+2348031234500",
    [
        new("doctor1", "Dr. Chinedu Okafor", MemberRole.Staff, ClinicalRole.Doctor, "Consultant physician", true),
        new("doctor2", "Dr. Funmilayo Adebayo", MemberRole.Staff, ClinicalRole.Doctor, "Consultant paediatrician", true),
        new("care.doctor3", "Dr. Ibrahim Musa", MemberRole.Staff, ClinicalRole.Doctor, "Obstetrician and gynaecologist", false),
        new("care.doctor4", "Dr. Ngozi Eze", MemberRole.Staff, ClinicalRole.Doctor, "General surgeon", false),
        new("care.doctor5", "Dr. Olumide Ajayi", MemberRole.Staff, ClinicalRole.Doctor, "Anaesthetist", false),
        new("care.doctor6", "Dr. Halima Yakubu", MemberRole.Staff, ClinicalRole.Doctor, "Medical officer", false),
        new("nurse1", "Blessing Etim", MemberRole.Staff, ClinicalRole.Nurse, "Nursing officer", true),
        new("midwife", "Adaeze Nwosu", MemberRole.Staff, ClinicalRole.Nurse, "Midwife", true),
        new("care.nurse3", "Esther Okon", MemberRole.Staff, ClinicalRole.Nurse, "Staff nurse", false),
        new("care.nurse4", "Grace Umoh", MemberRole.Staff, ClinicalRole.Nurse, "Staff nurse", false),
        new("care.nurse5", "Rukayat Lawal", MemberRole.Staff, ClinicalRole.Nurse, "Theatre nurse", false),
        new("frontdesk", "Temitope Balogun", MemberRole.Staff, ClinicalRole.FrontDesk, "Front desk", true),
        new("care.frontdesk2", "Uchechi Amadi", MemberRole.Staff, ClinicalRole.FrontDesk, "Front desk", false),
        new("cashier", "Emeka Obi", MemberRole.Accountant, ClinicalRole.None, "Cashier", true),
        new("labsci", "Kelechi Anyanwu", MemberRole.Staff, ClinicalRole.LabScientist, "Medical laboratory scientist", true),
        new("care.labsci2", "Damilola Ogunleye", MemberRole.Staff, ClinicalRole.LabScientist, "Medical laboratory scientist", false),
        new("pharmacist", "Zainab Bello", MemberRole.Staff, ClinicalRole.Pharmacist, "Pharmacist", true),
        new("care.admin", "Yetunde Akinola", MemberRole.Admin, ClinicalRole.None, "Hospital administrator", false),
    ], Patients: 200, PortalPatients: 4, Days: 90, VisitsPerDay: 5.2, Admissions: 30, CurrentAdmissions: 8,
    [("Male ward", WardKind.Male, 12, 1_000_000), ("Female ward", WardKind.Female, 12, 1_000_000), ("Maternity ward", WardKind.Maternity, 8, 1_200_000),
        ("Children's ward", WardKind.Paediatric, 8, 1_000_000), ("Private rooms", WardKind.Private, 6, 2_500_000)],
    Theatre: true, Maternity: true, Hmo: true, FutureAppointments: 45);

    private static readonly ClinicPlan BranchPlan = new("LCA", "22 Lekki-Epe Expressway, Ajah, Lagos", "+2348031234600",
    [
        new("branch.admin", "Osagie Igbinedion", MemberRole.Admin, ClinicalRole.None, "Clinic manager", true),
        new("care.branch.doctor", "Dr. Effiong Bassey", MemberRole.Staff, ClinicalRole.Doctor, "Medical officer", false),
        new("care.branch.nurse", "Ifeoma Ekwueme", MemberRole.Staff, ClinicalRole.Nurse, "Staff nurse", false),
        new("care.branch.frontdesk", "Tolulope Salami", MemberRole.Staff, ClinicalRole.FrontDesk, "Front desk", false),
        new("care.branch.pharmacist", "Musa Garba", MemberRole.Staff, ClinicalRole.Pharmacist, "Pharmacist", false),
    ], Patients: 36, PortalPatients: 0, Days: 60, VisitsPerDay: 1.3, Admissions: 3, CurrentAdmissions: 1,
    [("General ward", WardKind.General, 6, 900_000)], Theatre: false, Maternity: false, Hmo: false, FutureAppointments: 8);

    // ---------- Clinical content ----------

    internal sealed record Drug(string Name, string Form, string Unit, long PriceMinor, int Reorder, int Received);

    private static readonly Drug[] Drugs =
    [
        new("Artemether/Lumefantrine 80/480mg", "Tablet", "pack", 250_000, 20, 300),
        new("Paracetamol 500mg", "Tablet", "tablet", 2_000, 300, 4000),
        new("Amoxicillin 500mg", "Capsule", "capsule", 5_000, 150, 2500),
        new("Ciprofloxacin 500mg", "Tablet", "tablet", 8_000, 100, 1500),
        new("Metronidazole 400mg", "Tablet", "tablet", 3_000, 100, 1500),
        new("Amlodipine 10mg", "Tablet", "tablet", 6_000, 150, 2500),
        new("Metformin 500mg", "Tablet", "tablet", 4_000, 200, 3000),
        new("Omeprazole 20mg", "Capsule", "capsule", 5_000, 100, 1500),
        new("Ibuprofen 400mg", "Tablet", "tablet", 3_000, 100, 1500),
        new("Ceftriaxone 1g injection", "Injection", "vial", 350_000, 30, 250),
        new("Normal saline 0.9% 500ml", "Infusion", "bag", 120_000, 30, 250),
        new("Folic acid 5mg", "Tablet", "tablet", 1_000, 100, 1500),
        new("Ferrous sulphate 200mg", "Tablet", "tablet", 1_500, 100, 1500),
        new("Salbutamol inhaler", "Inhaler", "inhaler", 250_000, 15, 60),
        new("Oral rehydration salts", "Sachet", "sachet", 20_000, 60, 120),
        new("Artesunate 60mg injection", "Injection", "vial", 300_000, 40, 300),
    ];

    private const int AL = 0, PCM = 1, AMOX = 2, CIPRO = 3, METRO = 4, AMLO = 5, METF = 6, OMEP = 7, IBU = 8, CEF = 9, SALINE = 10, FOLIC = 11, FERROUS = 12, SALB = 13, ORS = 14, ARTS = 15;

    internal sealed record RxLine(int Drug, string Dose, DoseFrequency Frequency, int? Days, int Quantity, string Route);

    internal sealed record Case(string Code, string Diagnosis, string Complaint, string History, string Examination, string Plan, RxLine[] Rx,
        string[] Tests, bool Admit = false, string? Treatment = null);

    private static readonly Case[] Outpatient =
    [
        new("B50.9", "Plasmodium falciparum malaria", "Fever, headache and body aches for 3 days.", "Intermittent fever with chills, poor appetite. No vomiting. No recent travel.",
            "Febrile (38.4 C), mildly pale, not jaundiced. Chest clear. Abdomen soft.", "Oral ACT, antipyretics, fluids. Review if not better in 72 hours.",
            [new(AL, "4 tablets", DoseFrequency.BD, 3, 1, "Oral"), new(PCM, "1 g", DoseFrequency.TDS, 3, 18, "Oral")], ["Malaria parasite (MP)", "Full blood count"]),
        new("A01.0", "Typhoid fever", "Fever and abdominal pain for one week.", "Step-ladder fever, constipation, malaise. Drinks borehole water.",
            "Febrile, coated tongue, mild right iliac fossa tenderness.", "Oral ciprofloxacin for 7 days, hydration, hygiene advice.",
            [new(CIPRO, "500 mg", DoseFrequency.BD, 7, 14, "Oral"), new(PCM, "1 g", DoseFrequency.TDS, 3, 18, "Oral")], ["Widal test", "Full blood count"]),
        new("J06.9", "Acute upper respiratory infection", "Sore throat, cough and catarrh for 4 days.", "Dry cough, nasal discharge, low-grade fever. No breathlessness.",
            "Injected pharynx, no exudate. Chest clear.", "Symptomatic care, amoxicillin, return if breathless.",
            [new(AMOX, "500 mg", DoseFrequency.TDS, 5, 15, "Oral"), new(PCM, "1 g", DoseFrequency.TDS, 3, 18, "Oral")], []),
        new("I10", "Essential hypertension", "Routine blood pressure review.", "Known hypertensive for 4 years, on amlodipine. Occasional headaches.",
            "BP 148/94, pulse 82 regular. Heart sounds normal.", "Continue amlodipine, salt reduction, review in 4 weeks.",
            [new(AMLO, "10 mg", DoseFrequency.OD, 30, 30, "Oral")], ["Lipid profile"]),
        new("E11.9", "Type 2 diabetes mellitus", "Diabetes clinic review.", "On metformin. Reports good adherence. Mild polyuria.",
            "Well, BMI 31. Feet: sensation intact.", "Continue metformin, diet counselling, fasting sugar today.",
            [new(METF, "1 g", DoseFrequency.BD, 30, 60, "Oral")], ["Fasting blood sugar"]),
        new("K29.7", "Gastritis", "Upper abdominal pain and heartburn for 2 weeks.", "Burning epigastric pain, worse when hungry. Takes analgesics often.",
            "Epigastric tenderness, no guarding.", "Omeprazole for 2 weeks, stop NSAIDs, small regular meals.",
            [new(OMEP, "20 mg", DoseFrequency.BD, 14, 28, "Oral")], []),
        new("N39.0", "Urinary tract infection", "Painful and frequent urination for 3 days.", "Dysuria, frequency, suprapubic discomfort. No fever.",
            "Mild suprapubic tenderness, no loin tenderness.", "Ciprofloxacin 5 days, fluids, urine test.",
            [new(CIPRO, "500 mg", DoseFrequency.BD, 5, 10, "Oral")], ["Urinalysis"]),
        new("A09", "Infectious gastroenteritis", "Watery stooling and vomiting since yesterday.", "Six episodes of watery stool. Ate at a party.",
            "Mildly dehydrated, abdomen soft, bowel sounds active.", "ORS, metronidazole, return if unable to keep fluids down.",
            [new(ORS, "1 sachet in 1 litre", DoseFrequency.QDS, 2, 6, "Oral"), new(METRO, "400 mg", DoseFrequency.TDS, 5, 15, "Oral")], []),
        new("M54.5", "Low back pain", "Lower back pain for 2 weeks.", "Started after lifting a heavy load. No leg weakness or numbness.",
            "Paraspinal tenderness, straight leg raise negative.", "Ibuprofen, posture advice, physiotherapy if not better.",
            [new(IBU, "400 mg", DoseFrequency.BD, 5, 10, "Oral")], []),
        new("J45.9", "Asthma", "Wheeze and chest tightness at night.", "Known asthmatic. Worse with dust and cold weather.",
            "Scattered wheeze, SpO2 96%.", "Salbutamol inhaler as needed, avoid triggers, asthma action plan.",
            [new(SALB, "2 puffs", DoseFrequency.PRN, null, 1, "Inhaled")], []),
    ];

    private static readonly Case[] Inpatient =
    [
        new("B50.9", "Severe malaria", "High fever, vomiting and weakness for 2 days.", "Unable to keep oral drugs down. Passed dark urine once.",
            "Febrile 39.2 C, pale, dehydrated. Pulse 112.", "Admit. IV artesunate, IV fluids, monitor vitals and urine output.",
            [new(ARTS, "2.4 mg/kg", DoseFrequency.BD, 3, 6, "IV"), new(SALINE, "500 ml", DoseFrequency.Q8H, 2, 6, "IV"), new(PCM, "1 g", DoseFrequency.Q6H, 3, 12, "Oral")],
            ["Malaria parasite (MP)", "Full blood count"], true, "IV artesunate then oral ACT, IV fluids, antipyretics."),
        new("J18.9", "Community-acquired pneumonia", "Cough, fever and difficulty breathing for 5 days.", "Productive cough, right-sided chest pain on breathing.",
            "RR 28, SpO2 92% on air, crackles right lower zone.", "Admit. IV ceftriaxone, oxygen as needed, chest X-ray.",
            [new(CEF, "1 g", DoseFrequency.OD, 5, 5, "IV"), new(PCM, "1 g", DoseFrequency.Q6H, 3, 12, "Oral")], ["Full blood count", "Chest X-ray"], true,
            "IV ceftriaxone for 5 days, oxygen for the first 24 hours, chest physiotherapy."),
        new("A09", "Gastroenteritis with dehydration", "Profuse watery stool and vomiting.", "More than ten episodes in 24 hours. Very weak.",
            "Severely dehydrated, sunken eyes, BP 95/60.", "Admit. IV fluids, metronidazole, strict input and output.",
            [new(SALINE, "500 ml", DoseFrequency.Q6H, 2, 8, "IV"), new(METRO, "400 mg", DoseFrequency.TDS, 5, 15, "Oral")], [], true,
            "IV rehydration, metronidazole, then oral fluids."),
        new("K40.9", "Inguinal hernia", "Swelling in the right groin for 6 months.", "Swelling enlarges on standing, reduces lying down. No vomiting.",
            "Reducible right inguinal hernia.", "Admit for elective herniorrhaphy.",
            [new(CEF, "1 g", DoseFrequency.Stat, null, 1, "IV"), new(IBU, "400 mg", DoseFrequency.TDS, 3, 9, "Oral")], ["Full blood count"], true,
            "Right herniorrhaphy under spinal anaesthesia, analgesia."),
    ];

    internal sealed record Analyte(string Name, string? Unit, LabRange[] Ranges, Func<Random, decimal?>? Numeric, string[]? TextValues);

    internal sealed record LabSpec(string Name, string Sample, long PriceMinor, int Hours, Analyte[] Analytes);

    private static LabRange R(decimal? low, decimal? high, decimal? critLow = null, decimal? critHigh = null, PatientSex? sex = null) =>
        new() { Low = low, High = high, CriticalLow = critLow, CriticalHigh = critHigh, Sex = sex };

    private static readonly LabSpec[] Labs =
    [
        new("Full blood count", "EDTA blood", 500_000, 4,
        [
            new("Haemoglobin", "g/dL", [R(12, 16, 7, sex: PatientSex.Female), R(13, 17, 7, sex: PatientSex.Male)], r => Math.Round(9m + (decimal)r.NextDouble() * 7m, 1), null),
            new("White cell count", "x10^9/L", [R(4, 11, null, 30)], r => Math.Round(3.5m + (decimal)r.NextDouble() * 10m, 1), null),
            new("Platelets", "x10^9/L", [R(150, 400, 50)], r => Math.Round(110m + (decimal)r.NextDouble() * 300m, 0), null),
        ]),
        new("Malaria parasite (MP)", "EDTA blood", 200_000, 2, [new("Malaria parasites", null, [], null, ["Not seen", "Seen (+)", "Seen (++)", "Seen (+++)"])]),
        new("Fasting blood sugar", "Fluoride blood", 250_000, 2, [new("Glucose (fasting)", "mmol/L", [R(3.9m, 5.5m, 2.5m, 25)], r => Math.Round(4.2m + (decimal)r.NextDouble() * 6m, 1), null)]),
        new("Urinalysis", "Urine", 200_000, 2,
        [
            new("Protein", null, [], null, ["Negative", "Trace", "+"]), new("Glucose", null, [], null, ["Negative", "Negative", "+"]),
            new("Leucocytes", null, [], null, ["Negative", "+", "++"]), new("Nitrite", null, [], null, ["Negative", "Positive"]),
        ]),
        new("Lipid profile", "Serum", 800_000, 24,
        [
            new("Total cholesterol", "mmol/L", [R(null, 5.2m)], r => Math.Round(3.8m + (decimal)r.NextDouble() * 3m, 1), null),
            new("HDL cholesterol", "mmol/L", [R(1.0m, null)], r => Math.Round(0.8m + (decimal)r.NextDouble() * 1m, 1), null),
            new("LDL cholesterol", "mmol/L", [R(null, 3.4m)], r => Math.Round(2m + (decimal)r.NextDouble() * 2.5m, 1), null),
        ]),
        new("Widal test", "Serum", 300_000, 24, [new("S. typhi O", null, [], null, ["1/40", "1/80", "1/160"]), new("S. typhi H", null, [], null, ["1/80", "1/160", "1/320"])]),
    ];

    private static readonly (string Name, long PriceMinor, string Result)[] Imaging =
    [
        ("Chest X-ray", 800_000, "Right lower zone consolidation. No effusion. Heart size normal."),
        ("Obstetric ultrasound", 1_000_000, "Single live intrauterine foetus, cephalic. Placenta fundal. Liquor adequate."),
    ];

    private static readonly (string Name, PriceCategory Category, long PriceMinor)[] Services =
    [
        ("Registration (new patient)", PriceCategory.Registration, 300_000), ("General consultation", PriceCategory.Consultation, 800_000),
        ("Follow-up consultation", PriceCategory.Consultation, 500_000), ("Wound dressing", PriceCategory.Procedure, 300_000),
        ("IV cannulation", PriceCategory.Procedure, 200_000), ("Herniorrhaphy", PriceCategory.Procedure, 30_000_000),
        ("Caesarean section", PriceCategory.Procedure, 45_000_000), ("Theatre fee", PriceCategory.Procedure, 5_000_000),
        ("Antenatal visit", PriceCategory.Consultation, 400_000), ("Normal delivery", PriceCategory.Procedure, 15_000_000),
    ];

    /// <summary>The work for one clinic: everything is built in memory, then bulk inserted parents first.</summary>
    private sealed class ClinicSeed(CareDemoSeeder owner, DemoKit kit, Tenant tenant, DemoSeedReport report, ClinicPlan plan)
    {
        private readonly ClinicalText text = owner.Text;
        private Random Rng => kit.Rng;
        private string P(string plain) => text.Protect(plain);

        private readonly List<(StaffSpec Spec, AppUser User)> staff = [];
        private Guid Doc(int i) => Doctors[i % Doctors.Count];
        private List<Guid> Doctors => staff.Where(s => s.Spec.Clinical == ClinicalRole.Doctor).Select(s => s.User.Id).ToList();
        private List<Guid> Nurses => staff.Where(s => s.Spec.Clinical == ClinicalRole.Nurse).Select(s => s.User.Id).ToList();
        private Guid Role(ClinicalRole r, MemberRole? m = null) =>
            staff.Where(s => s.Spec.Clinical == r && (m == null || s.Spec.Role == m)).Select(s => s.User.Id).DefaultIfEmpty(kit.Owner.Id).First();
        private Guid ByTitle(string title) => staff.Where(s => s.Spec.Title == title).Select(s => s.User.Id).DefaultIfEmpty(Doctors[0]).First();

        // Rows, inserted in this order.
        private readonly List<Membership> memberships = [];
        private readonly List<CareStaffProfile> profiles = [];
        private readonly List<PriceItem> prices = [];
        private readonly List<LabTest> labTests = [];
        private readonly List<LabAnalyte> analytes = [];
        private readonly List<DrugItem> drugItems = [];
        private readonly List<StockReceipt> receipts = [];
        private readonly List<DrugBatch> batches = [];
        private readonly List<Ward> wards = [];
        private readonly List<Bed> beds = [];
        private readonly List<TheatreRoom> rooms = [];
        private readonly List<HmoProvider> providers = [];
        private readonly List<DoctorSchedule> schedules = [];
        private readonly List<Patient> patients = [];
        private readonly List<PatientHmoCover> covers = [];
        private readonly List<PatientLink> links = [];
        private readonly List<Appointment> appointments = [];
        private readonly List<Visit> visits = [];
        private readonly List<VitalSigns> vitals = [];
        private readonly List<Consultation> consultations = [];
        private readonly List<Diagnosis> diagnoses = [];
        private readonly List<Admission> admissions = [];
        private readonly List<BedMove> bedMoves = [];
        private readonly List<Prescription> prescriptions = [];
        private readonly List<PrescriptionItem> rxItems = [];
        private readonly List<TestRequest> tests = [];
        private readonly List<LabResultValue> labValues = [];
        private readonly List<TestResultAmendment> amendments = [];
        private readonly List<PatientBill> bills = [];
        private readonly List<BillLine> lines = [];
        private readonly List<CarePayment> payments = [];
        private readonly List<CareAssignment> assignments = [];
        private readonly List<WardRound> rounds = [];
        private readonly List<NursingNote> nursingNotes = [];
        private readonly List<FluidEntry> fluids = [];
        private readonly List<MedicationDose> doses = [];
        private readonly List<DischargeSummary> discharges = [];
        private readonly List<Dispensing> dispensings = [];
        private readonly List<StockMovement> movements = [];
        private readonly List<HmoClaim> claims = [];
        private readonly List<HmoClaimLine> claimLines = [];
        private readonly List<HmoClaimEvent> claimEvents = [];
        private readonly List<HmoPayment> hmoPayments = [];
        private readonly List<Pregnancy> pregnancies = [];
        private readonly List<AntenatalVisit> antenatal = [];
        private readonly List<DeliveryRecord> deliveries = [];
        private readonly List<PostnatalCheck> postnatal = [];
        private readonly List<TheatreProcedure> procedures = [];
        private readonly List<TheatreChecklistTick> ticks = [];
        private readonly List<OperationNote> opNotes = [];

        private long billNo, receiptNo, sampleNo;
        private readonly Dictionary<Guid, (Guid Ward, List<(DateTimeOffset From, DateTimeOffset? To)> Busy)> bedUse = [];
        private readonly Dictionary<Guid, HashSet<DateTimeOffset>> doctorSlots = [];
        private readonly HashSet<Guid> registered = [];
        private readonly HashSet<Guid> openAdmission = [];
        private readonly Dictionary<Guid, Guid> coverOf = [];

        private PriceItem Price(string name) => prices.First(p => p.Name == name);
        private DateTimeOffset Now => kit.Now;
        private DateOnly Today => kit.Today;

        public async Task RunAsync(CancellationToken ct)
        {
            await StaffAccountsAsync(ct);
            await kit.InBusinessAsync(tenant.Id, kit.Owner.Id, MemberRole.Owner, async (sp, db) =>
            {
                Catalogue();
                Patients();
                Appointments();
                Encounters();
                if (plan.Maternity) Maternity();
                if (plan.Theatre) TheatreList();
                if (plan.Hmo) Claims();
                Dispense();
                await SaveAsync(db, ct);
            });
            report.Count("care patients", patients.Count);
            report.Count("care visits", visits.Count);
            report.Count("care appointments", appointments.Count);
            report.Count("care admissions", admissions.Count);
            report.Count("care bills", bills.Count);
            report.Count("care payments", payments.Count);
            report.Count("care tests", tests.Count);
            report.Count("care prescriptions", prescriptions.Count);
            report.Count("care staff", memberships.Count + 1);
        }

        // ---------- Staff ----------

        private async Task StaffAccountsAsync(CancellationToken ct)
        {
            foreach (var spec in plan.Staff)
            {
                var email = spec.Plus ? kit.PlusEmail(spec.Tag) : DemoKit.BulkEmail(spec.Tag);
                var user = await kit.EnsureUserAsync(email, spec.Name, ct);
                staff.Add((spec, user));
                var m = new Membership { TenantId = tenant.Id, UserId = user.Id, Role = spec.Role, CreatedAt = Now.AddDays(-plan.Days - 30) };
                memberships.Add(m);
                profiles.Add(new CareStaffProfile
                {
                    TenantId = tenant.Id, MembershipId = m.Id, UserId = user.Id, ClinicalRole = spec.Clinical, Title = spec.Title,
                    LicenceNumber = spec.Clinical is ClinicalRole.Doctor ? $"MDCN/{Rng.Next(10000, 99999)}" : spec.Clinical is ClinicalRole.Nurse ? $"NMCN/{Rng.Next(10000, 99999)}" : null,
                });
                if (spec.Plus) report.Logins.Add(new DemoLogin(tenant.Name, RoleLabel(spec), email));
            }
        }

        private static string RoleLabel(StaffSpec s) => s.Title == "Midwife" ? "Midwife (nurse)" : CareStaff.RoleLabel(s.Role, s.Clinical) + (s.Role == MemberRole.Staff ? "" : $" ({s.Title})");

        // ---------- Price list, lab, pharmacy, wards, theatre, HMOs, schedules ----------

        private void Catalogue()
        {
            var at = Now.AddDays(-plan.Days - 30);
            foreach (var s in Services) prices.Add(new PriceItem { TenantId = tenant.Id, Name = s.Name, Category = s.Category, PriceMinor = s.PriceMinor, CreatedAt = at });
            foreach (var s in Imaging) prices.Add(new PriceItem { TenantId = tenant.Id, Name = s.Name, Category = PriceCategory.Test, PriceMinor = s.PriceMinor, CreatedAt = at });
            foreach (var l in Labs)
            {
                var price = new PriceItem { TenantId = tenant.Id, Name = l.Name, Category = PriceCategory.Test, PriceMinor = l.PriceMinor, CreatedAt = at };
                prices.Add(price);
                var test = new LabTest { TenantId = tenant.Id, Name = l.Name, SampleType = l.Sample, PriceItemId = price.Id, TurnaroundHours = l.Hours, CreatedAt = at };
                labTests.Add(test);
                var pos = 0;
                foreach (var a in l.Analytes)
                    analytes.Add(new LabAnalyte { TenantId = tenant.Id, LabTestId = test.Id, Position = pos++, Name = a.Name, Unit = a.Unit, Ranges = [.. a.Ranges], CreatedAt = at });
            }
            var pharmacist = Role(ClinicalRole.Pharmacist);
            var first = new StockReceipt { TenantId = tenant.Id, Supplier = "Emzor Pharmaceutical Distributors", Reference = "INV-30412", ReceivedOn = Today.AddDays(-plan.Days - 10), ReceivedBy = pharmacist, CreatedAt = DemoKit.At(Today.AddDays(-plan.Days - 10), 11) };
            var second = new StockReceipt { TenantId = tenant.Id, Supplier = "Fidson Healthcare Depot", Reference = "FHD-88710", ReceivedOn = Today.AddDays(-30), ReceivedBy = pharmacist, CreatedAt = DemoKit.At(Today.AddDays(-30), 12) };
            receipts.AddRange([first, second]);
            var scale = plan.Patients < 100 ? 4 : 1;
            for (var i = 0; i < Drugs.Length; i++)
            {
                var d = Drugs[i];
                var price = new PriceItem { TenantId = tenant.Id, Name = d.Name, Category = PriceCategory.Drug, PriceMinor = d.PriceMinor, CreatedAt = at };
                prices.Add(price);
                var item = new DrugItem { TenantId = tenant.Id, Name = d.Name, Form = d.Form, Unit = d.Unit, PriceItemId = price.Id, ReorderLevel = d.Reorder / scale, CreatedAt = at };
                drugItems.Add(item);
                // The older batch: a third of the drugs expire within the 90-day alert window, one has already expired.
                var oldExpiry = i == ORS ? Today.AddDays(-5) : i % 3 == 0 ? Today.AddDays(20 + i * 3) : Today.AddDays(300 + i * 10);
                var qty1 = Math.Max(10, d.Received / scale);
                var qty2 = i == SALB ? 0 : Math.Max(10, d.Received / scale / 2); // the inhaler runs low: only the first delivery
                batches.Add(Batch(item, first, $"B{24000 + i * 7}", oldExpiry, qty1, d.PriceMinor * 55 / 100));
                if (qty2 > 0) batches.Add(Batch(item, second, $"B{25100 + i * 7}", Today.AddDays(540 + i * 5), qty2, d.PriceMinor * 60 / 100));
            }
            foreach (var r in receipts) r.TotalCostMinor = batches.Where(b => b.ReceiptId == r.Id).Sum(b => b.QuantityReceived * b.UnitCostMinor);
            foreach (var b in batches)
            {
                var receipt = receipts.First(r => r.Id == b.ReceiptId);
                movements.Add(new StockMovement
                {
                    TenantId = tenant.Id, DrugItemId = b.DrugItemId, DrugBatchId = b.Id, Kind = StockMovementKind.Receipt, Quantity = b.QuantityReceived,
                    BalanceAfter = b.QuantityReceived, ByUserId = pharmacist, At = receipt.CreatedAt, ReceiptId = receipt.Id, CreatedAt = receipt.CreatedAt,
                });
            }

            var nurses = Nurses;
            foreach (var (name, kind, count, price) in plan.Wards)
            {
                var bedPrice = new PriceItem { TenantId = tenant.Id, Name = $"Bed - {name} (per day)", Category = PriceCategory.Bed, PriceMinor = price, CreatedAt = at };
                prices.Add(bedPrice);
                var ward = new Ward
                {
                    TenantId = tenant.Id, Name = name, Kind = kind, BedPriceItemId = bedPrice.Id, MinDepositMinor = kind == WardKind.Private ? 10_000_000 : 5_000_000,
                    NurseUserIds = nurses.Where((_, n) => (n + wards.Count) % 2 == 0).DefaultIfEmpty(nurses[0]).ToList(), CreatedAt = at,
                };
                wards.Add(ward);
                var code = new string(name.Where(char.IsUpper).ToArray());
                for (var n = 1; n <= count; n++)
                {
                    var bed = new Bed { TenantId = tenant.Id, WardId = ward.Id, Label = $"{code}-{n:D2}", CreatedAt = at };
                    beds.Add(bed);
                    bedUse[bed.Id] = (ward.Id, []);
                }
            }
            if (plan.Theatre)
            {
                rooms.Add(new TheatreRoom { TenantId = tenant.Id, Name = "Theatre 1 (general)", CreatedAt = at });
                rooms.Add(new TheatreRoom { TenantId = tenant.Id, Name = "Theatre 2 (obstetric)", CreatedAt = at });
            }
            if (plan.Hmo)
            {
                providers.Add(new HmoProvider { TenantId = tenant.Id, Name = "Harmony Health HMO", ContactName = "Claims desk", Phone = "+2348021110001", ClaimEmail = DemoKit.BulkEmail("care.claims.harmony"), TariffNotes = "Consultation and basic tests at our price list; drugs 90%.", CreatedAt = at });
                providers.Add(new HmoProvider { TenantId = tenant.Id, Name = "Crestline Care HMO", ContactName = "Mrs. Ayodele", Phone = "+2348021110002", ClaimEmail = DemoKit.BulkEmail("care.claims.crestline"), CreatedAt = at });
                providers.Add(new HmoProvider { TenantId = tenant.Id, Name = "Unity Shield Health", ContactName = "Provider relations", Phone = "+2348021110003", ClaimEmail = DemoKit.BulkEmail("care.claims.unity"), CreatedAt = at });
            }
            foreach (var (doctor, i) in Doctors.Select((d, i) => (d, i)))
                foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
                {
                    if (i % 3 == 2 && day is DayOfWeek.Monday or DayOfWeek.Wednesday) continue; // part-time specialists
                    schedules.Add(new DoctorSchedule { TenantId = tenant.Id, DoctorUserId = doctor, Weekday = day, Start = new TimeOnly(9, 0), End = new TimeOnly(16, 0), SlotMinutes = 15, CreatedAt = at });
                }
        }

        private DrugBatch Batch(DrugItem item, StockReceipt receipt, string number, DateOnly expires, int qty, long unitCost) => new()
        {
            TenantId = tenant.Id, DrugItemId = item.Id, BatchNumber = number, ExpiresOn = expires, QuantityReceived = qty, QuantityOnHand = qty,
            UnitCostMinor = unitCost, ReceiptId = receipt.Id, CreatedAt = receipt.CreatedAt,
        };

        // ---------- Patients ----------

        private static readonly string[] BloodGroups = ["O+", "O+", "O+", "A+", "B+", "AB+", "O-", "A-"];
        private static readonly string[] Genotypes = ["AA", "AA", "AA", "AS", "AS", "AC", "SS"];
        private static readonly string[] Relations = ["Spouse", "Mother", "Father", "Brother", "Sister", "Son", "Daughter"];

        private void Patients()
        {
            for (var n = 1; n <= plan.Patients; n++)
            {
                var female = n % 2 == 1 || n % 7 == 0;
                // A spread of ages: children, many adults, older patients; the first women of child-bearing age carry the maternity records.
                var age = n % 9 == 0 ? Rng.Next(1, 13) : n % 11 == 0 ? Rng.Next(60, 86) : Rng.Next(19, 58);
                if (female && n <= 40) age = Rng.Next(21, 38);
                var first = kit.Pick(female ? DemoNames.Female : DemoNames.Male);
                var last = kit.Pick(DemoNames.Surnames);
                var dob = Today.AddYears(-age).AddDays(-Rng.Next(0, 360));
                var portal = n <= plan.PortalPatients;
                var tag = $"{tenant.DemoKey!.Replace(":", ".")}.patient{n:D3}";
                var email = portal ? kit.PlusEmail($"patient{n:D2}") : n % 4 == 0 ? null : DemoKit.BulkEmail(tag);
                StudentService.TryNormalisePhone(DemoNames.Phone(Rng), out var phone);
                StudentService.TryNormalisePhone(DemoNames.Phone(Rng), out var kinPhone);
                var allergies = n % 13 == 0 ? new[] { "Penicillin" } : n % 17 == 0 ? ["Sulfonamides"] : Array.Empty<string>();
                var conditions = age > 45 && n % 3 == 0 ? new[] { "Hypertension" } : age > 45 && n % 5 == 0 ? ["Type 2 diabetes"] : n % 19 == 0 ? ["Asthma"] : Array.Empty<string>();
                var registeredAt = n <= plan.Patients * 3 / 4
                    ? DemoKit.At(Today.AddDays(-plan.Days - Rng.Next(10, 600)), Rng.Next(8, 16), Rng.Next(0, 60))
                    : DemoKit.At(Today.AddDays(-Rng.Next(1, plan.Days)), Rng.Next(8, 12), Rng.Next(0, 60));
                var patient = new Patient
                {
                    TenantId = tenant.Id, Number = $"{plan.Prefix}-{n:D6}", FirstName = first, LastName = last,
                    MiddleName = n % 3 == 0 ? kit.Pick(female ? DemoNames.Female : DemoNames.Male) : null,
                    Sex = female ? PatientSex.Female : PatientSex.Male, DateOfBirth = dob, Phone = age < 16 ? null : phone, Email = age < 16 ? null : email,
                    Address = $"{Rng.Next(1, 120)} {kit.Pick(DemoNames.Streets)}",
                    NextOfKinName = $"{kit.Pick(DemoNames.Female)} {last}", NextOfKinPhone = kinPhone,
                    NextOfKinRelationship = age < 16 ? "Mother" : kit.Pick(Relations),
                    BloodGroup = kit.Pick(BloodGroups), Genotype = kit.Pick(Genotypes),
                    Allergies = text.ProtectAll(allergies), Conditions = text.ProtectAll(conditions), CreatedAt = registeredAt,
                };
                if (portal) patient.Email = email;
                patients.Add(patient);
                if (plan.Hmo && n % 5 == 0)
                {
                    var provider = providers[n % providers.Count];
                    covers.Add(new PatientHmoCover
                    {
                        TenantId = tenant.Id, PatientId = patient.Id, ProviderId = provider.Id, Scheme = n % 10 == 0 ? "Corporate Gold" : "Family Plus",
                        MemberNumber = $"{provider.Name[..2].ToUpperInvariant()}/{Rng.Next(100000, 999999)}/{n % 4}", ExpiresOn = Today.AddMonths(Rng.Next(2, 14)),
                        Principal = n % 10 != 5, PrincipalName = n % 10 == 5 ? $"{kit.Pick(DemoNames.Male)} {last}" : null, CreatedAt = registeredAt,
                    });
                    coverOf[patient.Id] = provider.Id;
                }
                if (registeredAt < Now.AddDays(-plan.Days)) registered.Add(patient.Id); // registration was charged before the window
            }
        }

        private async Task PortalLinksAsync(CancellationToken ct)
        {
            foreach (var patient in patients.Take(plan.PortalPatients))
            {
                var user = await kit.EnsureUserAsync(patient.Email!, $"{patient.FirstName} {patient.LastName}", ct);
                links.Add(new PatientLink { TenantId = tenant.Id, PatientId = patient.Id, UserId = user.Id, Relationship = PatientLinkRelationship.Self, CreatedAt = Now.AddDays(-20) });
                report.Logins.Add(new DemoLogin(tenant.Name, $"Patient portal ({patient.Number})", patient.Email!));
            }
        }

        // ---------- Appointments (future, cancelled, no-shows) ----------

        private bool TakeSlot(Guid doctor, DateTimeOffset start)
        {
            if (!doctorSlots.TryGetValue(doctor, out var set)) doctorSlots[doctor] = set = [];
            return set.Add(start);
        }

        private DateTimeOffset? Slot(Guid doctor, DateOnly day)
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return null;
            for (var tries = 0; tries < 20; tries++)
            {
                var start = DemoKit.At(day, Rng.Next(9, 16), Rng.Next(0, 4) * 15);
                if (TakeSlot(doctor, start)) return start;
            }
            return null;
        }

        private void Appointments()
        {
            var desk = Role(ClinicalRole.FrontDesk);
            var made = 0;
            for (var i = 0; made < plan.FutureAppointments && i < plan.FutureAppointments * 4; i++)
            {
                var day = Today.AddDays(1 + i % 14);
                var doctor = Doc(i);
                if (Slot(doctor, day) is not { } start) continue;
                var patient = patients[Rng.Next(patients.Count)];
                var video = i % 5 == 0;
                appointments.Add(new Appointment
                {
                    TenantId = tenant.Id, PatientId = patient.Id, DoctorUserId = doctor, Start = start, End = start.AddMinutes(15),
                    Reason = video ? "Video follow-up" : i % 3 == 0 ? "Blood pressure review" : "Follow-up visit", Source = i % 4 == 0 ? AppointmentSource.Portal : AppointmentSource.Desk,
                    BookedByUserId = i % 4 == 0 ? null : desk, Kind = video ? AppointmentKind.Video : AppointmentKind.InPerson, CreatedAt = Now.AddDays(-Rng.Next(1, 10)),
                });
                made++;
            }
            // Past appointments that never became visits: no-shows and cancellations.
            for (var i = 0; i < plan.FutureAppointments / 3; i++)
            {
                var day = Today.AddDays(-Rng.Next(2, plan.Days));
                var doctor = Doc(i + 1);
                if (Slot(doctor, day) is not { } start) continue;
                var cancelled = i % 2 == 0;
                appointments.Add(new Appointment
                {
                    TenantId = tenant.Id, PatientId = patients[Rng.Next(patients.Count)].Id, DoctorUserId = doctor, Start = start, End = start.AddMinutes(15),
                    Reason = "Review", Status = cancelled ? AppointmentStatus.Cancelled : AppointmentStatus.NoShow, BookedByUserId = desk,
                    CancelledAt = cancelled ? start.AddDays(-1) : null, CreatedAt = start.AddDays(-5),
                });
            }
        }

        // ---------- Visits, consultations, tests, prescriptions, bills, admissions ----------

        private PatientBill NewBill(Guid patientId, Guid? visitId, Guid? admissionId, DateTimeOffset at)
        {
            billNo++;
            var bill = new PatientBill
            {
                TenantId = tenant.Id, PatientId = patientId, VisitId = visitId, AdmissionId = admissionId, CreatedAt = at,
                Number = $"BILL-{at.ToOffset(DemoKit.Lagos).Year.ToString(CultureInfo.InvariantCulture)}-{billNo.ToString("D5", CultureInfo.InvariantCulture)}",
            };
            if (coverOf.TryGetValue(patientId, out var provider)) bill.HmoProviderId = provider;
            bills.Add(bill);
            return bill;
        }

        private BillLine AddLine(PatientBill bill, PriceItem item, int qty, DateTimeOffset at, Guid by, string? clinicalRef = null, DateOnly? chargeDay = null, string? description = null)
        {
            var amount = item.PriceMinor * qty;
            var line = new BillLine
            {
                TenantId = tenant.Id, BillId = bill.Id, PriceItemId = item.Id, Description = description ?? item.Name, Quantity = qty, UnitPriceMinor = item.PriceMinor,
                AmountMinor = amount, Source = BillLineSource.Auto, ClinicalRef = clinicalRef, AddedByUserId = by, ChargeDay = chargeDay, CreatedAt = at,
                // HMO-covered patients: the HMO pays 90% of each charge, the patient the rest.
                HmoMinor = bill.HmoProviderId is null ? 0 : amount * 9 / 10,
            };
            lines.Add(line);
            return line;
        }

        /// <summary>Totals, HMO portion, balance and status exactly as BillingService recalculates them.</summary>
        private void Recalculate(PatientBill bill)
        {
            var own = lines.Where(l => l.BillId == bill.Id && l.RemovedAt == null).ToList();
            bill.TotalMinor = own.Sum(l => l.AmountMinor);
            bill.HmoMinor = Math.Clamp(own.Sum(l => l.HmoMinor), 0, bill.TotalMinor);
            if (bill.HmoMinor == 0) bill.HmoProviderId = null;
            var (status, balance, credit) = Saas.Application.Care.BillingService.Compute(bill.TotalMinor, bill.HmoMinor, bill.AdjustedMinor, bill.PaidMinor, false);
            bill.Status = status;
            bill.BalanceMinor = balance;
            bill.CreditMinor = credit;
        }

        private long PatientShare(PatientBill bill)
        {
            Recalculate(bill);
            return bill.BalanceMinor;
        }

        private void Pay(PatientBill bill, long amount, DateTimeOffset at, bool deposit = false, PayMethod? method = null)
        {
            if (amount <= 0) return;
            receiptNo++;
            var m = method ?? (receiptNo % 6) switch { 0 => PayMethod.Online, 1 or 2 => PayMethod.Pos, 3 => PayMethod.Transfer, _ => PayMethod.Cash };
            bill.PaidMinor += amount;
            Recalculate(bill);
            payments.Add(new CarePayment
            {
                TenantId = tenant.Id, BillId = bill.Id, PatientId = bill.PatientId, AmountMinor = amount, Method = m, IsDeposit = deposit,
                Reference = m switch { PayMethod.Transfer => $"TRF{Rng.Next(100000, 999999)}", PayMethod.Pos => $"POS-{Rng.Next(1000, 9999)}", _ => null },
                ReceiptNumber = $"RCP-{at.ToOffset(DemoKit.Lagos).Year.ToString(CultureInfo.InvariantCulture)}-{receiptNo.ToString("D5", CultureInfo.InvariantCulture)}",
                BalanceAfterMinor = bill.BalanceMinor, RecordedByUserId = m == PayMethod.Online ? null : Role(ClinicalRole.None, MemberRole.Accountant),
                PaidAt = at, ProviderPaidAt = m == PayMethod.Online ? at : null, ProviderRef = m == PayMethod.Online ? $"care_demo_{receiptNo:D6}" : null,
                ChargedAmountMinor = m == PayMethod.Online ? amount : null, ChargedCurrency = m == PayMethod.Online ? "NGN" : null, CreatedAt = at,
            });
        }

        private Prescription Prescribe(Guid patientId, Guid doctor, Guid? consultationId, Guid? admissionId, IEnumerable<RxLine> rx, DateTimeOffset at)
        {
            var p = new Prescription { TenantId = tenant.Id, PatientId = patientId, DoctorUserId = doctor, ConsultationId = consultationId, AdmissionId = admissionId, CreatedAt = at };
            prescriptions.Add(p);
            var pos = 0;
            foreach (var r in rx)
            {
                var item = new PrescriptionItem
                {
                    TenantId = tenant.Id, PrescriptionId = p.Id, Position = pos++, Drug = P(Drugs[r.Drug].Name), Dose = P(r.Dose), Frequency = r.Frequency,
                    DurationDays = r.Days, Quantity = r.Quantity, Route = P(r.Route), PriceItemId = Price(Drugs[r.Drug].Name).Id, CreatedAt = at,
                };
                rxItems.Add(item);
                p.Items.Add(item);
            }
            return p;
        }

        private VitalSigns Vitals(Guid patientId, Guid? visitId, Guid? admissionId, Guid nurse, DateTimeOffset at, bool unwell)
        {
            var v = new VitalSigns
            {
                TenantId = tenant.Id, PatientId = patientId, VisitId = visitId, AdmissionId = admissionId, TakenBy = nurse, TakenAt = at, CreatedAt = at,
                TemperatureC = Math.Round(unwell ? 37.6m + (decimal)Rng.NextDouble() * 1.8m : 36.4m + (decimal)Rng.NextDouble() * 0.9m, 1),
                Systolic = Rng.Next(108, unwell ? 150 : 138), Diastolic = Rng.Next(68, 92), Pulse = Rng.Next(66, unwell ? 116 : 96),
                RespRate = Rng.Next(14, unwell ? 26 : 20), SpO2 = Rng.Next(unwell ? 92 : 96, 100),
                WeightKg = Math.Round(55m + (decimal)Rng.NextDouble() * 40m, 1), HeightCm = Rng.Next(152, 188),
            };
            v.Bmi = Saas.Application.Care.Vitals.Bmi(v.WeightKg, v.HeightCm);
            v.Flags = Saas.Application.Care.Vitals.Flag(v);
            vitals.Add(v);
            return v;
        }

        private void Test(Guid patientId, Guid doctor, Guid? consultationId, Guid? admissionId, string name, DateTimeOffset at, bool resulted, PatientBill bill, bool amend = false)
        {
            var lab = labTests.FirstOrDefault(l => l.Name == name);
            var imaging = Imaging.FirstOrDefault(i => i.Name == name);
            var price = Price(name);
            var patient = patients.First(p => p.Id == patientId);
            var labSci = staff.Where(s => s.Spec.Clinical == ClinicalRole.LabScientist).Select(s => s.User.Id).DefaultIfEmpty(doctor).ToList();
            var scientist = labSci[Rng.Next(labSci.Count)];
            var test = new TestRequest
            {
                TenantId = tenant.Id, PatientId = patientId, ConsultationId = consultationId, AdmissionId = admissionId, RequestedBy = doctor,
                Kind = lab is null ? TestKind.Imaging : TestKind.Lab, Description = P(name), PriceItemId = price.Id, LabTestId = lab?.Id, CreatedAt = at,
            };
            tests.Add(test);
            AddLine(bill, price, 1, at, doctor, test.Id.ToString());
            if (lab is not null)
            {
                sampleNo++;
                test.SampleNumber = $"S{at.ToOffset(DemoKit.Lagos).Year}-{sampleNo:00000}";
                test.CollectedBy = scientist;
                test.CollectedAt = at.AddMinutes(20);
            }
            if (!resulted) return;
            var resultedAt = at.AddHours(lab?.TurnaroundHours > 4 ? 6 : 2);
            if (resultedAt > Now) resultedAt = Now.AddMinutes(-10);
            string summary;
            if (lab is not null)
            {
                var spec = Labs.First(l => l.Name == name);
                var ageYears = LabRules.AgeYears(patient.DateOfBirth, CareCalendar.Today(at));
                summary = LabValues(test, spec, patient, ageYears, scientist, resultedAt, null);
                if (amend)
                {
                    // The first result was re-run: its values and text are superseded and kept in the amendment history.
                    foreach (var v in labValues.Where(v => v.TestRequestId == test.Id)) v.SupersededAt = resultedAt.AddHours(3);
                    amendments.Add(new TestResultAmendment
                    {
                        TenantId = tenant.Id, TestRequestId = test.Id, PatientId = patientId, ResultText = P(summary), ResultedBy = scientist, ResultedAt = resultedAt,
                        ReviewedBy = doctor, ReviewedAt = resultedAt.AddHours(1), SupersededBy = scientist, SupersededAt = resultedAt.AddHours(3),
                        Reason = P("Sample was haemolysed; repeated on a fresh sample."), CreatedAt = resultedAt.AddHours(3),
                    });
                    summary = LabValues(test, spec, patient, ageYears, scientist, resultedAt.AddHours(3), "Repeat sample.");
                    test.AmendedAt = resultedAt.AddHours(3);
                }
            }
            else summary = imaging.Result;
            test.Status = TestStatus.Resulted;
            test.ResultText = P(summary);
            test.ResultedBy = lab is null ? doctor : scientist;
            test.ResultedAt = test.AmendedAt ?? resultedAt;
            test.FirstResultedAt = resultedAt;
            if (resultedAt.AddHours(1) < Now)
            {
                test.ReviewedBy = doctor;
                test.ReviewedAt = (test.AmendedAt ?? resultedAt).AddHours(1);
                test.FirstReviewedAt = resultedAt.AddHours(1);
            }
        }

        private string LabValues(TestRequest test, LabSpec spec, Patient patient, int ageYears, Guid scientist, DateTimeOffset at, string? comment)
        {
            var testRow = labTests.First(l => l.Name == spec.Name);
            var rows = new List<(string, string?, string, LabFlag, decimal?, decimal?)>();
            for (var i = 0; i < spec.Analytes.Length; i++)
            {
                var a = spec.Analytes[i];
                var analyte = analytes.First(x => x.LabTestId == testRow.Id && x.Position == i);
                var range = LabRules.Pick(a.Ranges, patient.Sex, ageYears);
                decimal? number = a.Numeric?.Invoke(Rng);
                var raw = number is null ? a.TextValues![Rng.Next(a.TextValues.Length)] : LabRules.Number(number.Value);
                var flag = LabRules.Flag(number, range);
                labValues.Add(new LabResultValue
                {
                    TenantId = tenant.Id, TestRequestId = test.Id, PatientId = patient.Id, AnalyteId = analyte.Id, Position = i, Name = a.Name, Unit = a.Unit,
                    NumericValue = number, TextValue = number is null ? P(raw) : null, Low = range?.Low, High = range?.High, CriticalLow = range?.CriticalLow,
                    CriticalHigh = range?.CriticalHigh, Flag = flag, EnteredBy = scientist, EnteredAt = at, CreatedAt = at,
                });
                rows.Add((a.Name, a.Unit, raw, flag, range?.Low, range?.High));
            }
            return LabRules.Summary(rows, comment);
        }

        private void Encounters()
        {
            var desk = staff.Where(s => s.Spec.Clinical == ClinicalRole.FrontDesk).Select(s => s.User.Id).DefaultIfEmpty(kit.Owner.Id).ToList();
            var nurses = Nurses;
            var lagosHour = Now.ToOffset(DemoKit.Lagos).Hour;
            var totalVisits = (int)(plan.Days * plan.VisitsPerDay);
            // Discharged stays spread over the window (before the last week); the patients on the wards now were admitted this week.
            var pastAdmits = plan.Admissions - plan.CurrentAdmissions;
            var admitEvery = Math.Max(2, totalVisits * (plan.Days - 8) / plan.Days / Math.Max(1, pastAdmits));
            int pastMade = 0, currentMade = 0;
            var amended = 0;
            for (var n = 0; n < totalVisits; n++)
            {
                // Spread over the window, oldest first; today's visits only once the clinic has been open a while.
                var dayOffset = plan.Days - (int)((long)n * plan.Days / totalVisits);
                var day = Today.AddDays(-dayOffset + 1);
                if (day > Today) day = Today;
                if (day.DayOfWeek == DayOfWeek.Sunday) day = day.AddDays(-1);
                var isToday = day == Today;
                if (isToday && lagosHour < 11) day = day.AddDays(-1);
                isToday = day == Today;
                var arrived = DemoKit.At(day, Rng.Next(8, isToday ? Math.Min(lagosHour - 3, 16) : 16), Rng.Next(0, 60));
                var recent = day > Today.AddDays(-7);
                var current = !isToday && recent && currentMade < plan.CurrentAdmissions && n % 3 == 0;
                var wantAdmit = current || (!recent && pastMade < pastAdmits && n % admitEvery == admitEvery / 2);
                var patient = patients[(n * 37 + Rng.Next(0, 5)) % patients.Count];
                while (patient.CreatedAt > arrived || openAdmission.Contains(patient.Id)) patient = patients[Rng.Next(patients.Count * 3 / 4)];
                if (wantAdmit && patients.IndexOf(patient) < plan.PortalPatients) { wantAdmit = false; current = false; }
                var cs = wantAdmit ? Inpatient[(pastMade + currentMade) % Inpatient.Length] : Outpatient[(n + Rng.Next(0, 3)) % Outpatient.Length];
                var doctor = cs.Code == "K40.9" ? ByTitle("General surgeon") : Doc(n);
                var nurse = nurses[n % nurses.Count];

                Appointment? appointment = null;
                if (n % 5 < 3 && day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    var start = DemoKit.At(day, arrived.ToOffset(DemoKit.Lagos).Hour < 9 ? 9 : Math.Min(15, arrived.ToOffset(DemoKit.Lagos).Hour), 0);
                    var taken = false;
                    for (var q = 0; q < 4 && !(taken = TakeSlot(doctor, start)); q++) start = start.AddMinutes(15);
                    if (taken)
                    {
                        appointment = new Appointment
                        {
                            TenantId = tenant.Id, PatientId = patient.Id, DoctorUserId = doctor, Start = start, End = start.AddMinutes(15), Reason = "Clinic appointment",
                            Status = isToday && n % 3 == 0 ? AppointmentStatus.CheckedIn : AppointmentStatus.Done, Source = n % 4 == 0 ? AppointmentSource.Portal : AppointmentSource.Desk,
                            BookedByUserId = n % 4 == 0 ? null : desk[n % desk.Count], CreatedAt = start.AddDays(-Rng.Next(1, 8)),
                        };
                        appointments.Add(appointment);
                    }
                }
                // Today's last few visits are still in the queue.
                var stage = !isToday ? VisitStage.Done : (n % 4) switch { 0 => VisitStage.WaitingVitals, 1 => VisitStage.WaitingDoctor, 2 => VisitStage.WithDoctor, _ => VisitStage.Done };
                var visit = new Visit
                {
                    TenantId = tenant.Id, PatientId = patient.Id, ArrivedAt = arrived, Stage = stage, Urgency = wantAdmit ? Urgency.Urgent : Urgency.Routine,
                    DoctorUserId = stage == VisitStage.WaitingVitals ? null : doctor, AppointmentId = appointment?.Id, CheckedInByUserId = desk[n % desk.Count],
                    DoneAt = stage == VisitStage.Done ? arrived.AddMinutes(Rng.Next(50, 150)) : null, CreatedAt = arrived,
                };
                visits.Add(visit);
                var bill = NewBill(patient.Id, visit.Id, null, arrived);
                if (registered.Add(patient.Id)) AddLine(bill, Price("Registration (new patient)"), 1, arrived, desk[0]);
                if (stage == VisitStage.WaitingVitals) { Recalculate(bill); continue; }

                Vitals(patient.Id, visit.Id, null, nurse, arrived.AddMinutes(10), wantAdmit || cs.Code is "B50.9" or "A01.0");
                assignments.Add(new CareAssignment { TenantId = tenant.Id, PatientId = patient.Id, StaffUserId = nurse, Kind = CareAssignmentKind.TriageNurse, VisitId = visit.Id, CreatedAt = arrived.AddMinutes(10) });
                assignments.Add(new CareAssignment { TenantId = tenant.Id, PatientId = patient.Id, StaffUserId = doctor, Kind = CareAssignmentKind.VisitDoctor, VisitId = visit.Id, CreatedAt = arrived.AddMinutes(10) });
                if (stage == VisitStage.WaitingDoctor) { Recalculate(bill); continue; }

                var seen = arrived.AddMinutes(Rng.Next(25, 50));
                var signed = stage == VisitStage.Done;
                var consultation = new Consultation
                {
                    TenantId = tenant.Id, VisitId = visit.Id, PatientId = patient.Id, DoctorUserId = doctor, Complaint = P(cs.Complaint), History = P(cs.History),
                    Examination = P(cs.Examination), Plan = P(cs.Plan), Status = signed ? NoteStatus.Signed : NoteStatus.Draft, SignedAt = signed ? seen.AddMinutes(20) : null, CreatedAt = seen,
                };
                consultations.Add(consultation);
                diagnoses.Add(new Diagnosis { TenantId = tenant.Id, PatientId = patient.Id, ConsultationId = consultation.Id, Text = P(cs.Diagnosis), Code = cs.Code, Primary = true, CreatedAt = seen });
                AddLine(bill, Price(n % 4 == 3 ? "Follow-up consultation" : "General consultation"), 1, seen, doctor);
                if (!signed) { Recalculate(bill); continue; }

                if (wantAdmit)
                {
                    foreach (var t in cs.Tests) Test(patient.Id, doctor, consultation.Id, null, t, seen.AddMinutes(10), true, bill);
                    Recalculate(bill);
                    SettleVisitBill(bill, visit.DoneAt!.Value, n);
                    Admit(patient, consultation, cs, doctor, seen.AddMinutes(60), current);
                    if (current) currentMade++; else pastMade++;
                    continue;
                }
                if (cs.Rx.Length > 0 && n % 7 != 6)
                {
                    var rx = Prescribe(patient.Id, doctor, consultation.Id, null, cs.Rx, seen.AddMinutes(25));
                    foreach (var item in rx.Items) AddLine(bill, prices.First(p => p.Id == item.PriceItemId), item.Quantity ?? 1, seen.AddMinutes(25), doctor, item.Id.ToString());
                }
                foreach (var t in cs.Tests)
                    Test(patient.Id, doctor, consultation.Id, null, t, seen.AddMinutes(10), true, bill, amend: t == "Full blood count" && n % 2 == 0 && amended++ < 5);
                Recalculate(bill);
                SettleVisitBill(bill, visit.DoneAt!.Value, n);
            }
            // Beds being cleaned after a discharge this morning.
            foreach (var bed in beds.Where(b => b.Status == BedStatus.Free).Take(plan.Wards.Count > 1 ? 2 : 1)) bed.Status = BedStatus.Cleaning;
        }

        /// <summary>Most visit bills are paid at the desk on the day; some are part paid and some owed (the debtors list).</summary>
        private void SettleVisitBill(PatientBill bill, DateTimeOffset at, int n)
        {
            var share = PatientShare(bill);
            if (share == 0) return;
            var older = at < Now.AddDays(-7);
            if (n % 9 == 4 && older) return; // owed
            if (n % 9 == 7) { Pay(bill, share / 2 / 100 * 100, at.AddMinutes(5)); return; } // part paid
            Pay(bill, share, at.AddMinutes(5));
        }

        private Bed? FreeBed(WardKind preferred, DateTimeOffset from, DateTimeOffset? to)
        {
            bool Free(Bed b) => bedUse[b.Id].Busy.All(x => (x.To ?? DateTimeOffset.MaxValue) <= from || (to ?? DateTimeOffset.MaxValue) <= x.From);
            var wardIds = wards.Where(w => w.Kind == preferred).Select(w => w.Id).ToList();
            return beds.FirstOrDefault(b => wardIds.Contains(b.WardId) && Free(b)) ?? beds.FirstOrDefault(b => wards.First(w => w.Id == b.WardId).Kind != WardKind.Maternity && Free(b));
        }

        private void Admit(Patient patient, Consultation consultation, Case cs, Guid doctor, DateTimeOffset at, bool current)
        {
            var stayDays = Rng.Next(2, 6);
            var dischargedAt = current ? (DateTimeOffset?)null : DemoKit.At(CareCalendar.Today(at).AddDays(stayDays), Rng.Next(11, 15));
            if (dischargedAt > Now.AddHours(-2)) { dischargedAt = null; current = true; }
            var kind = patient.DateOfBirth > Today.AddYears(-13) ? WardKind.Paediatric : patient.Sex == PatientSex.Female ? WardKind.Female : WardKind.Male;
            if (kind != WardKind.Paediatric && plan.Patients > 100 && Rng.Next(6) == 0) kind = WardKind.Private;
            var bed = FreeBed(kind, at, dischargedAt);
            if (bed is null) return;
            var ward = wards.First(w => w.Id == bed.WardId);
            bedUse[bed.Id].Busy.Add((at, dischargedAt));
            if (current) { bed.Status = BedStatus.Occupied; openAdmission.Add(patient.Id); }

            var admission = new Admission
            {
                TenantId = tenant.Id, PatientId = patient.Id, AdmittingDoctorUserId = doctor, ConsultationId = consultation.Id, Reason = P(cs.Complaint),
                AdmittingDiagnosis = P(cs.Diagnosis), BedId = current ? bed.Id : bed.Id, AdmittedAt = at, CreatedAt = at,
            };
            admissions.Add(admission);
            diagnoses.Add(new Diagnosis { TenantId = tenant.Id, PatientId = patient.Id, AdmissionId = admission.Id, Text = P(cs.Diagnosis), Code = cs.Code, Primary = true, CreatedAt = at });
            bedMoves.Add(new BedMove { TenantId = tenant.Id, AdmissionId = admission.Id, ToBedId = bed.Id, At = at, ByUserId = ward.NurseUserIds[0], CreatedAt = at });
            assignments.Add(new CareAssignment { TenantId = tenant.Id, PatientId = patient.Id, StaffUserId = doctor, Kind = CareAssignmentKind.AdmittingDoctor, AdmissionId = admission.Id, CreatedAt = at });
            foreach (var nurse in ward.NurseUserIds)
                assignments.Add(new CareAssignment
                {
                    TenantId = tenant.Id, PatientId = patient.Id, StaffUserId = nurse, Kind = CareAssignmentKind.WardNurse, AdmissionId = admission.Id, WardId = ward.Id,
                    CreatedAt = at, EndedAt = dischargedAt,
                });

            var bill = NewBill(patient.Id, null, admission.Id, at);
            Pay(bill, ward.MinDepositMinor ?? 5_000_000, at.AddMinutes(30), deposit: true, method: PayMethod.Transfer);
            AddLine(bill, Price("IV cannulation"), 1, at.AddMinutes(40), ward.NurseUserIds[0]);
            var rx = Prescribe(patient.Id, doctor, null, admission.Id, cs.Rx, at.AddMinutes(45));
            foreach (var item in rx.Items) AddLine(bill, prices.First(p => p.Id == item.PriceItemId), item.Quantity ?? 1, at.AddMinutes(45), doctor, item.Id.ToString());

            // The medication chart: doses given (a few held or refused) up to now or discharge; later ones due (current) or not charted.
            var end = dischargedAt ?? Now;
            foreach (var item in rx.Items)
                foreach (var due in MedicationChart.Schedule(item, at.AddMinutes(45)))
                {
                    if (dischargedAt is not null && due > dischargedAt) break;
                    var past = due < Now.AddMinutes(-30);
                    var status = !past ? DoseStatus.Due : Rng.Next(20) switch { 0 => DoseStatus.Held, 1 => DoseStatus.Refused, _ => DoseStatus.Given };
                    var nurse = ward.NurseUserIds[Rng.Next(ward.NurseUserIds.Count)];
                    doses.Add(new MedicationDose
                    {
                        TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, PrescriptionId = rx.Id, PrescriptionItemId = item.Id, DueAt = due, Status = status,
                        RecordedByUserId = past ? nurse : null, RecordedAt = past ? due.AddMinutes(Rng.Next(0, 25)) : null,
                        Note = status == DoseStatus.Held ? "Held: patient nil by mouth" : status == DoseStatus.Refused ? "Patient declined, doctor informed" : null, CreatedAt = at.AddMinutes(45),
                    });
                }

            // Daily ward care: a round, two sets of vitals, a nursing note and the bed charge for each day of the stay.
            var firstDay = CareCalendar.Today(at);
            var lastDay = CareCalendar.Today(end);
            for (var d = firstDay; d <= lastDay; d = d.AddDays(1))
            {
                var morning = DemoKit.At(d, 9, 30);
                var nurse = ward.NurseUserIds[Rng.Next(ward.NurseUserIds.Count)];
                if (morning > at && morning < end)
                {
                    var draft = current && d == lastDay;
                    rounds.Add(new WardRound
                    {
                        TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, DoctorUserId = doctor,
                        Note = P(d == firstDay.AddDays(1) ? "Feels better. Afebrile overnight. Continue current treatment." : "Improving, tolerating orally. Plan discharge when stable."),
                        Status = draft ? NoteStatus.Draft : NoteStatus.Signed, SignedAt = draft ? null : morning.AddMinutes(20), CreatedAt = morning,
                    });
                }
                foreach (var hour in new[] { 8, 20 })
                {
                    var taken = DemoKit.At(d, hour);
                    if (taken > at && taken < end) Vitals(patient.Id, null, admission.Id, nurse, taken, d == firstDay);
                }
                var evening = DemoKit.At(d, 19);
                if (evening > at && evening < end)
                    nursingNotes.Add(new NursingNote
                    {
                        TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, AuthorUserId = nurse, At = evening, CreatedAt = evening,
                        Text = P(d == firstDay ? "Admitted to the ward, oriented to the environment. IV line patent. Vital signs monitored." : "Comfortable, slept well. Medications served as charted."),
                    });
                if (d == firstDay)
                {
                    fluids.Add(new FluidEntry { TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, Direction = FluidDirection.In, Kind = FluidKind.IV, Ml = 500, RecordedByUserId = nurse, At = at.AddHours(2), CreatedAt = at.AddHours(2) });
                    fluids.Add(new FluidEntry { TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, Direction = FluidDirection.Out, Kind = FluidKind.Urine, Ml = Rng.Next(200, 450), RecordedByUserId = nurse, At = at.AddHours(5), CreatedAt = at.AddHours(5) });
                }
                // Bed days are charged by the nightly job up to yesterday for a current stay, and through the discharge day otherwise.
                if (current ? d < Today : d <= lastDay)
                {
                    var bedPrice = prices.First(p => p.Id == ward.BedPriceItemId);
                    AddLine(bill, bedPrice, 1, DemoKit.At(d, 23, 50), ward.NurseUserIds[0], chargeDay: d,
                        description: $"{bedPrice.Name} ({d.ToString("d MMM yyyy", CultureInfo.InvariantCulture)})");
                }
            }

            if (cs.Code == "K40.9" && plan.Theatre) Operate(patient, admission, bill, at.AddDays(1), current);

            if (dischargedAt is { } out_)
            {
                admission.Status = AdmissionStatus.Discharged;
                admission.BedId = bed.Id;
                var ama = admissions.Count % 9 == 0;
                admission.DischargeType = ama ? DischargeType.AgainstAdvice : DischargeType.Home;
                if (ama) admission.AmaReason = P("Family wished to continue care at home for financial reasons.");
                admission.DischargedAt = out_;
                admission.DischargedByUserId = doctor;
                bill.FinalisedAt = out_;
                discharges.Add(new DischargeSummary
                {
                    TenantId = tenant.Id, AdmissionId = admission.Id, PatientId = patient.Id, DoctorUserId = doctor, Diagnoses = P($"{cs.Diagnosis} ({cs.Code})"),
                    Treatment = P(cs.Treatment ?? cs.Plan), Condition = P("Stable, afebrile, tolerating orally."),
                    TakeHome = P("Complete the oral medicines as prescribed. Drink plenty of fluids. Return at once if symptoms come back."),
                    FollowUp = CareCalendar.Today(out_).AddDays(7), Status = NoteStatus.Signed, SignedAt = out_.AddMinutes(-30), CreatedAt = out_.AddHours(-1),
                });
                var share = PatientShare(bill);
                // Most pay the balance at discharge; a few leave owing (they show on the debtors list).
                if (admissions.Count % 5 != 0) Pay(bill, share, out_.AddMinutes(-15));
                else Pay(bill, share / 3 / 100 * 100, out_.AddMinutes(-15));
            }
            Recalculate(bill);
        }

        private void Operate(Patient patient, Admission admission, PatientBill bill, DateTimeOffset day, bool current)
        {
            var surgeon = ByTitle("General surgeon");
            var anaesthetist = ByTitle("Anaesthetist");
            var scrub = ByTitle("Theatre nurse");
            var start = DemoKit.At(CareCalendar.Today(day), 10);
            var done = start.AddHours(2) < Now;
            var p = new TheatreProcedure
            {
                TenantId = tenant.Id, PatientId = patient.Id, RoomId = rooms[0].Id, ProcedureName = P("Right herniorrhaphy"), Start = start, End = start.AddMinutes(90),
                SurgeonUserId = surgeon, AnaesthetistUserId = anaesthetist, ScrubNurseUserId = scrub, AssistantUserIds = [Doctors[^1]], AdmissionId = admission.Id,
                PriceItemIds = [Price("Herniorrhaphy").Id, Price("Theatre fee").Id], Status = done ? ProcedureStatus.Done : ProcedureStatus.Booked,
                BookedByUserId = surgeon, BookedAt = admission.AdmittedAt.AddHours(2), CompletedAt = done ? start.AddMinutes(95) : null, CreatedAt = admission.AdmittedAt.AddHours(2),
            };
            procedures.Add(p);
            Team(p);
            if (!done) return;
            foreach (var (item, i) in TheatreChecklist.Items.Select((x, i) => (x, i)))
                ticks.Add(new TheatreChecklistTick { TenantId = tenant.Id, ProcedureId = p.Id, Item = item.Key, TickedBy = scrub, TickedAt = start.AddMinutes(-30 + i * 3), CreatedAt = start.AddMinutes(-30 + i * 3) });
            opNotes.Add(new OperationNote
            {
                TenantId = tenant.Id, ProcedureId = p.Id, PatientId = patient.Id, SurgeonUserId = surgeon, Findings = P("Indirect right inguinal hernia, sac with omentum, no strangulation."),
                ProcedureDone = P("Right herniotomy and mesh herniorrhaphy (Lichtenstein)."), Complications = P("None."), BloodLossMl = Rng.Next(50, 150),
                PostOpInstructions = P("Analgesia, early mobilisation, wound check in 48 hours."), Status = NoteStatus.Signed, WrittenBy = surgeon,
                WrittenAt = start.AddMinutes(100), SignedAt = start.AddMinutes(110), CreatedAt = start.AddMinutes(100),
            });
            p.BillId = bill.Id;
            foreach (var id in p.PriceItemIds) AddLine(bill, prices.First(x => x.Id == id), 1, p.CompletedAt!.Value, surgeon, p.Id.ToString());
        }

        private void Team(TheatreProcedure p)
        {
            foreach (var member in new[] { p.SurgeonUserId, p.AnaesthetistUserId!.Value, p.ScrubNurseUserId!.Value }.Concat(p.AssistantUserIds).Distinct())
                assignments.Add(new CareAssignment
                {
                    TenantId = tenant.Id, PatientId = p.PatientId, StaffUserId = member, Kind = CareAssignmentKind.TheatreTeam, ProcedureId = p.Id,
                    StartsAt = p.BookedAt, EndedAt = p.Status == ProcedureStatus.Cancelled ? p.CancelledAt : p.End.AddDays(30), CreatedAt = p.BookedAt,
                });
        }

        /// <summary>Booked and cancelled theatre cases besides those that came from admissions.</summary>
        private void TheatreList()
        {
            if (!plan.Theatre) return;
            var surgeon = ByTitle("General surgeon");
            var obstetrician = ByTitle("Obstetrician and gynaecologist");
            var cases = new[] { ("Excision of lipoma, left shoulder", 1, surgeon, 0), ("Elective caesarean section", 3, obstetrician, 1), ("Exploratory laparotomy", -6, surgeon, 0) };
            foreach (var (name, dayOffset, doctor, room) in cases)
            {
                var start = DemoKit.At(Today.AddDays(dayOffset), 11);
                var cancelled = dayOffset < 0;
                var p = new TheatreProcedure
                {
                    TenantId = tenant.Id, PatientId = patients[(dayOffset + 20) * 3 % patients.Count].Id, RoomId = rooms[room].Id, ProcedureName = P(name), Start = start,
                    End = start.AddMinutes(90), SurgeonUserId = doctor, AnaesthetistUserId = ByTitle("Anaesthetist"), ScrubNurseUserId = ByTitle("Theatre nurse"),
                    PriceItemIds = [Price("Theatre fee").Id], Status = cancelled ? ProcedureStatus.Cancelled : ProcedureStatus.Booked, BookedByUserId = doctor,
                    BookedAt = start.AddDays(-4), CancelReason = cancelled ? P("Patient unfit for anaesthesia; rescheduled after review.") : null,
                    CancelledAt = cancelled ? start.AddDays(-1) : null, CreatedAt = start.AddDays(-4),
                };
                procedures.Add(p);
                Team(p);
                if (!cancelled && dayOffset == 1)
                    foreach (var item in TheatreChecklist.Items.Where(i => i.Phase == "SignIn").Take(3))
                        ticks.Add(new TheatreChecklistTick { TenantId = tenant.Id, ProcedureId = p.Id, Item = item.Key, TickedBy = p.ScrubNurseUserId!.Value, TickedAt = Now.AddHours(-1), CreatedAt = Now.AddHours(-1) });
            }
        }

        // ---------- Maternity ----------

        private void Maternity()
        {
            var midwife = ByTitle("Midwife");
            var obstetrician = ByTitle("Obstetrician and gynaecologist");
            var mothers = patients.Where(p => p.Sex == PatientSex.Female && p.DateOfBirth < Today.AddYears(-20) && p.DateOfBirth > Today.AddYears(-40)
                && !openAdmission.Contains(p.Id)).Take(9).ToList();
            for (var i = 0; i < mothers.Count; i++)
            {
                var mother = mothers[i];
                var delivered = i == 0;
                var risk = i == 1;
                var edd = delivered ? Today.AddDays(-12) : Today.AddDays(20 + i * 22);
                var lmp = edd.AddDays(-280);
                var bookedOn = lmp.AddDays(84 + Rng.Next(0, 20));
                if (bookedOn > Today.AddDays(-3)) bookedOn = Today.AddDays(-3);
                var pregnancy = new Pregnancy
                {
                    TenantId = tenant.Id, PatientId = mother.Id, Lmp = lmp, Edd = edd, Gravida = 1 + i % 4, Parity = i % 4, BookedByUserId = midwife,
                    BookedAt = DemoKit.At(bookedOn, 10), Notes = P(risk ? "Previous pre-eclampsia. Low-dose aspirin advised." : "Booked for antenatal care. No complaints."),
                    CreatedAt = DemoKit.At(bookedOn, 10),
                };
                pregnancies.Add(pregnancy);
                var lastVisit = delivered ? edd.AddDays(-5) : Today.AddDays(-1 - i);
                var count = 0;
                for (var v = bookedOn; v <= lastVisit; v = v.AddDays(28))
                {
                    var gestation = v.DayNumber - lmp.DayNumber;
                    var isLast = v.AddDays(28) > lastVisit;
                    var high = risk && isLast;
                    var weeks = gestation / 7;
                    decimal? fundal = weeks >= 20 ? weeks + Rng.Next(-1, 2) : null;
                    int? fhr = weeks >= 12 ? Rng.Next(132, 152) : null;
                    var sys = high ? 152 : Rng.Next(104, 126);
                    var dia = high ? 102 : Rng.Next(64, 82);
                    var flags = MaternityRules.AntenatalFlags(gestation, fundal, fhr, sys, dia);
                    var at = DemoKit.At(v, 10, 30);
                    antenatal.Add(new AntenatalVisit
                    {
                        TenantId = tenant.Id, PregnancyId = pregnancy.Id, PatientId = mother.Id, VisitDate = v, GestationDays = gestation, FundalHeightCm = fundal,
                        FoetalHeartRate = fhr, Systolic = sys, Diastolic = dia, WeightKg = Math.Round(62m + weeks * 0.35m + i, 1),
                        Urinalysis = P(high ? "Protein ++" : "Protein negative, glucose negative"),
                        Notes = P(high ? "Headache and leg swelling. BP raised: doctor to review today." : "Well. Taking haematinics."), Flags = flags,
                        RecordedBy = midwife, RecordedAt = at, ReviewedBy = high ? null : obstetrician, ReviewedAt = high ? null : at.AddHours(2), CreatedAt = at,
                    });
                    count++;
                }
                if (delivered)
                {
                    var birth = DemoKit.At(edd.AddDays(2), 4, 40);
                    pregnancy.Status = PregnancyStatus.Delivered;
                    pregnancy.EndedAt = birth;
                    deliveries.Add(new DeliveryRecord
                    {
                        TenantId = tenant.Id, PregnancyId = pregnancy.Id, PatientId = mother.Id, DeliveredAt = birth, Mode = DeliveryMode.Vaginal,
                        Babies = [new DeliveryBaby { Sex = PatientSex.Female, WeightGrams = 3250, Apgar1 = 8, Apgar5 = 9, Outcome = BabyOutcome.LiveBirth }],
                        MotherCondition = P("Stable. Estimated blood loss 300 ml. Perineum intact."), Notes = P("Spontaneous vaginal delivery of a live female infant."),
                        RecordedBy = midwife, RecordedAt = birth.AddHours(1), CreatedAt = birth.AddHours(1),
                    });
                    foreach (var days in new[] { 1, 7 })
                    {
                        var checkDay = CareCalendar.Today(birth).AddDays(days);
                        if (checkDay > Today) continue;
                        postnatal.Add(new PostnatalCheck
                        {
                            TenantId = tenant.Id, PregnancyId = pregnancy.Id, PatientId = mother.Id, CheckDate = checkDay, Systolic = Rng.Next(108, 124), Diastolic = Rng.Next(66, 80),
                            TemperatureC = 36.8m, MotherNotes = P("Lochia normal, breastfeeding well."), BabyNotes = P("Feeding well, cord clean, weight gain satisfactory."),
                            RecordedBy = midwife, RecordedAt = DemoKit.At(checkDay, 11), CreatedAt = DemoKit.At(checkDay, 11),
                        });
                    }
                }
            }
        }

        // ---------- HMO claims ----------

        private void Claims()
        {
            var cashier = Role(ClinicalRole.None, MemberRole.Accountant);
            var thisMonth = new DateOnly(Today.Year, Today.Month, 1);
            // provider index, months back, final status
            var plans = new (int Provider, int Back, HmoClaimStatus Status)[]
            {
                (0, 3, HmoClaimStatus.Paid), (0, 2, HmoClaimStatus.PartPaid), (0, 1, HmoClaimStatus.Submitted),
                (1, 3, HmoClaimStatus.Paid), (1, 2, HmoClaimStatus.Rejected), (1, 1, HmoClaimStatus.Draft),
                (2, 2, HmoClaimStatus.Submitted), (2, 1, HmoClaimStatus.Draft),
            };
            var patientsById = patients.ToDictionary(p => p.Id);
            var consultationByVisit = consultations.ToDictionary(c => c.VisitId, c => c.Id);
            foreach (var (pi, back, status) in plans)
            {
                var provider = providers[pi];
                var month = thisMonth.AddMonths(-back);
                var start = new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), DemoKit.Lagos).ToUniversalTime();
                var end = new DateTimeOffset(month.AddMonths(1).ToDateTime(TimeOnly.MinValue), DemoKit.Lagos).ToUniversalTime();
                var monthBills = bills.Where(b => b.HmoProviderId == provider.Id && b.HmoMinor > 0 && b.CreatedAt >= start && b.CreatedAt < end).OrderBy(b => b.CreatedAt).ThenBy(b => b.Number).ToList();
                if (monthBills.Count == 0) continue;
                var created = end.AddDays(2) < Now ? end.AddDays(2) : Now.AddHours(-3);
                var claim = new HmoClaim { TenantId = tenant.Id, ProviderId = provider.Id, Month = month, CreatedByUserId = cashier, CreatedAt = created };
                claims.Add(claim);
                foreach (var bill in monthBills)
                {
                    var p = patientsById[bill.PatientId];
                    var cover = covers.First(c => c.PatientId == p.Id);
                    var services = lines.Where(l => l.BillId == bill.Id && l.HmoMinor > 0).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id)
                        .Select(l => new HmoClaimService { Description = l.Description, Quantity = l.Quantity, AmountMinor = l.AmountMinor, HmoMinor = l.HmoMinor }).ToList();
                    var consultationId = bill.VisitId is { } vid && consultationByVisit.TryGetValue(vid, out var cid) ? cid : (Guid?)null;
                    var codes = diagnoses.Where(d => (consultationId != null && d.ConsultationId == consultationId) || (bill.AdmissionId != null && d.AdmissionId == bill.AdmissionId))
                        .OrderByDescending(d => d.Primary).Select(d => d.Code).OfType<string>().Distinct().ToList();
                    claimLines.Add(new HmoClaimLine
                    {
                        TenantId = tenant.Id, ClaimId = claim.Id, BillId = bill.Id, PatientId = p.Id,
                        PatientName = string.Join(' ', new[] { p.FirstName, p.MiddleName, p.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))),
                        PatientNumber = p.Number, MemberNumber = cover.MemberNumber, Scheme = cover.Scheme, BillNumber = bill.Number,
                        ServiceDate = CareCalendar.Today(bill.CreatedAt), DiagnosisCodes = codes, Services = services, AmountMinor = services.Sum(s => s.HmoMinor), CreatedAt = created,
                    });
                    claim.TotalMinor += services.Sum(s => s.HmoMinor);
                    claim.Encounters++;
                }
                var at = created;
                void Move(HmoClaimStatus to, string? note, TimeSpan after)
                {
                    at = at + after < Now ? at + after : Now.AddMinutes(-30);
                    claimEvents.Add(new HmoClaimEvent { TenantId = tenant.Id, ClaimId = claim.Id, From = claim.Status, To = to, Note = note, ByUserId = cashier, At = at, CreatedAt = at });
                    claim.Status = to;
                }
                if (status == HmoClaimStatus.Draft) continue;
                Move(HmoClaimStatus.Submitted, "Sent to the HMO's claims desk.", TimeSpan.FromDays(1));
                claim.SubmittedAt = at;
                claim.Note = "Submitted by email with the claim PDF.";
                if (status is HmoClaimStatus.Paid or HmoClaimStatus.PartPaid)
                {
                    var paid = status == HmoClaimStatus.Paid ? claim.TotalMinor : claim.TotalMinor * 6 / 10;
                    at = at + TimeSpan.FromDays(18) < Now ? at + TimeSpan.FromDays(18) : Now.AddHours(-1);
                    hmoPayments.Add(new HmoPayment
                    {
                        TenantId = tenant.Id, ClaimId = claim.Id, ProviderId = provider.Id, AmountMinor = paid, ReceivedOn = CareCalendar.Today(at), Method = PayMethod.Transfer,
                        Reference = $"HMO-{Rng.Next(100000, 999999)}", RecordedByUserId = cashier, At = at, CreatedAt = at,
                    });
                    claim.PaidMinor = paid;
                    Move(status, status == HmoClaimStatus.Paid ? "Paid in full." : "Part payment received; balance under query.", TimeSpan.FromMinutes(5));
                    if (status == HmoClaimStatus.Paid) claim.ClosedAt = at;
                }
                else if (status == HmoClaimStatus.Rejected)
                {
                    Move(HmoClaimStatus.Rejected, "Rejected: pre-authorisation codes missing for two encounters.", TimeSpan.FromDays(10));
                    claim.ClosedAt = at;
                    claim.WrittenOffMinor = claim.TotalMinor;
                }
            }
        }

        // ---------- Pharmacy dispensing ----------

        /// <summary>Outpatient prescriptions on settled bills are dispensed first-expiry-first-out from the batches received by then.</summary>
        private void Dispense()
        {
            var pharmacists = staff.Where(s => s.Spec.Clinical == ClinicalRole.Pharmacist).Select(s => s.User.Id).DefaultIfEmpty(kit.Owner.Id).ToList();
            var drugByPrice = drugItems.ToDictionary(d => d.PriceItemId!.Value);
            var billByConsultation = consultations.Join(bills, c => c.VisitId, b => b.VisitId, (c, b) => (c.Id, b)).ToDictionary(x => x.Id, x => x.b);
            var dispensed = 0;
            foreach (var rx in prescriptions.Where(p => p.ConsultationId != null).OrderBy(p => p.CreatedAt))
            {
                var bill = billByConsultation[rx.ConsultationId!.Value];
                if (bill.Status is BillStatus.Unpaid or BillStatus.PartPaid && bill.HmoMinor == 0) continue;
                var at = rx.CreatedAt.AddMinutes(40);
                if (at > Now) continue;
                var d = new Dispensing { TenantId = tenant.Id, PrescriptionId = rx.Id, PatientId = rx.PatientId, DispensedBy = pharmacists[dispensed++ % pharmacists.Count], At = at, CreatedAt = at };
                var ok = true;
                var moves = new List<StockMovement>();
                foreach (var item in rx.Items)
                {
                    var drug = drugByPrice[item.PriceItemId!.Value];
                    var need = item.Quantity ?? 1;
                    var day = CareCalendar.Today(at);
                    foreach (var batch in batches.Where(b => b.DrugItemId == drug.Id && b.QuantityOnHand > 0 && b.ExpiresOn > day
                                 && receipts.First(r => r.Id == b.ReceiptId).CreatedAt <= at).OrderBy(b => b.ExpiresOn))
                    {
                        if (need == 0) break;
                        var take = Math.Min(need, batch.QuantityOnHand);
                        batch.QuantityOnHand -= take;
                        need -= take;
                        moves.Add(new StockMovement
                        {
                            TenantId = tenant.Id, DrugItemId = drug.Id, DrugBatchId = batch.Id, Kind = StockMovementKind.Dispense, Quantity = -take, BalanceAfter = batch.QuantityOnHand,
                            ByUserId = d.DispensedBy, At = at, DispensingId = d.Id, PrescriptionItemId = item.Id, CreatedAt = at,
                        });
                    }
                    if (need > 0) ok = false;
                }
                if (!ok) // out of stock: put it back and leave the prescription waiting at the pharmacy
                {
                    foreach (var m in moves) batches.First(b => b.Id == m.DrugBatchId).QuantityOnHand -= m.Quantity;
                    continue;
                }
                dispensings.Add(d);
                movements.AddRange(moves);
            }
        }

        // ---------- Saving ----------

        private async Task SaveAsync(AppDbContext db, CancellationToken ct)
        {
            await PortalLinksAsync(ct);
            var profile = await db.ClinicProfiles.FirstAsync(ct);
            profile.Address = plan.Address;
            profile.Phone = plan.Phone;
            profile.PatientPrefix = plan.Prefix;
            profile.NextPatientNumber = patients.Count + 1;
            profile.NextBillNumber = billNo + 1;
            profile.NextReceiptNumber = receiptNo + 1;
            profile.NextSampleNumber = sampleNo + 1;
            profile.MinDepositMinor = 5_000_000;
            profile.LowDepositThresholdMinor = 1_000_000;
            profile.RegistrationPriceItemId = Price("Registration (new patient)").Id;
            profile.ConsultationPriceItemId = Price("General consultation").Id;
            // The owner's staff profile (made at sign-up) gets the director's title.
            foreach (var own in await db.CareStaffProfiles.Where(s => s.UserId == kit.Owner.Id).ToListAsync(ct))
            {
                own.Title = "Medical director";
                own.ClinicalRole = ClinicalRole.Doctor;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            foreach (var p in prescriptions) p.Items = [];
            foreach (var t in labTests) t.Analytes = [];
            await DemoKit.BulkInsertAsync(db, memberships, ct);
            await DemoKit.BulkInsertAsync(db, profiles, ct);
            await DemoKit.BulkInsertAsync(db, prices, ct);
            await DemoKit.BulkInsertAsync(db, labTests, ct);
            await DemoKit.BulkInsertAsync(db, analytes, ct);
            await DemoKit.BulkInsertAsync(db, drugItems, ct);
            await DemoKit.BulkInsertAsync(db, receipts, ct);
            await DemoKit.BulkInsertAsync(db, batches, ct);
            await DemoKit.BulkInsertAsync(db, wards, ct);
            await DemoKit.BulkInsertAsync(db, beds, ct);
            await DemoKit.BulkInsertAsync(db, rooms, ct);
            await DemoKit.BulkInsertAsync(db, providers, ct);
            await DemoKit.BulkInsertAsync(db, schedules, ct);
            await DemoKit.BulkInsertAsync(db, patients, ct);
            await DemoKit.BulkInsertAsync(db, covers, ct);
            await DemoKit.BulkInsertAsync(db, links, ct);
            await DemoKit.BulkInsertAsync(db, appointments, ct);
            await DemoKit.BulkInsertAsync(db, visits, ct);
            await DemoKit.BulkInsertAsync(db, vitals, ct);
            await DemoKit.BulkInsertAsync(db, consultations, ct);
            await DemoKit.BulkInsertAsync(db, admissions, ct);
            await DemoKit.BulkInsertAsync(db, diagnoses, ct);
            await DemoKit.BulkInsertAsync(db, bedMoves, ct);
            await DemoKit.BulkInsertAsync(db, prescriptions, ct);
            await DemoKit.BulkInsertAsync(db, rxItems, ct);
            await DemoKit.BulkInsertAsync(db, tests, ct);
            await DemoKit.BulkInsertAsync(db, labValues, ct);
            await DemoKit.BulkInsertAsync(db, amendments, ct);
            await DemoKit.BulkInsertAsync(db, bills, ct);
            await DemoKit.BulkInsertAsync(db, lines, ct);
            await DemoKit.BulkInsertAsync(db, payments, ct);
            await DemoKit.BulkInsertAsync(db, assignments, ct);
            await DemoKit.BulkInsertAsync(db, rounds, ct);
            await DemoKit.BulkInsertAsync(db, nursingNotes, ct);
            await DemoKit.BulkInsertAsync(db, fluids, ct);
            await DemoKit.BulkInsertAsync(db, doses, ct);
            await DemoKit.BulkInsertAsync(db, discharges, ct);
            await DemoKit.BulkInsertAsync(db, dispensings, ct);
            await DemoKit.BulkInsertAsync(db, movements, ct);
            await DemoKit.BulkInsertAsync(db, claims, ct);
            await DemoKit.BulkInsertAsync(db, claimLines, ct);
            await DemoKit.BulkInsertAsync(db, claimEvents, ct);
            await DemoKit.BulkInsertAsync(db, hmoPayments, ct);
            await DemoKit.BulkInsertAsync(db, pregnancies, ct);
            await DemoKit.BulkInsertAsync(db, antenatal, ct);
            await DemoKit.BulkInsertAsync(db, deliveries, ct);
            await DemoKit.BulkInsertAsync(db, postnatal, ct);
            await DemoKit.BulkInsertAsync(db, procedures, ct);
            await DemoKit.BulkInsertAsync(db, ticks, ct);
            await DemoKit.BulkInsertAsync(db, opNotes, ct);
        }
    }
}
