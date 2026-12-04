using Saas.Application.Billing;

namespace Saas.Application.Platform;

/// <summary>
/// One user-facing feature (a module or page group) of one app. <see cref="Routes"/> are API route templates (as mapped, e.g.
/// <c>/api/school/library</c>); a route is gated when its template is one of them or starts with one followed by "/". <see cref="Pages"/>
/// are the app pages the feature owns (the apps hide them when it is off).
/// <see cref="GateKey"/>: the on/off (0/1) plan limit that includes the feature in a plan; under the Default rule the plan's value
/// decides, and an explicit rule or override rewrites that limit for the business (so the services' existing plan checks follow it).
/// <see cref="CountKey"/>: a numeric plan limit that still applies when the feature is on (e.g. how many projects).
/// <see cref="Core"/>: the app is of little use without it; the console warns before turning it off.
/// </summary>
public sealed record FeatureDef(string Key, string Product, string Name, string Description, IReadOnlyList<string> Routes,
    IReadOnlyList<string> Pages, string? GateKey = null, string? CountKey = null, bool Core = false);

/// <summary>How a plan limit is edited: an on/off switch (0/1), a count (-1 = unlimited) or a plain number (days, MB, percent).</summary>
public enum LimitKind { Switch, Count, Number }

/// <summary>A plan limit key a product's plans use, with its label and unit for the plan editor.</summary>
public sealed record LimitDef(string Key, string Label, LimitKind Kind, string? Unit, string Description, bool AllowsUnlimited);

/// <summary>
/// Every switchable feature of every app, and every plan limit key of every product. The keys are stable: rules in the database,
/// plan feature membership (<see cref="MembershipKey"/>) and the apps' nav refer to them. Add a feature here when an app gains a module.
/// </summary>
public static class FeatureCatalogue
{
    /// <summary>The "product" of features every app has (text messages, push notifications).</summary>
    public const string Platform = "platform";
    /// <summary>A plan's membership of a feature without a <see cref="FeatureDef.GateKey"/> is the limit <c>feature:&lt;key&gt;</c>: 0 leaves it out, missing or 1 includes it.</summary>
    public const string MembershipPrefix = "feature:";

    public static string MembershipKey(string featureKey) => MembershipPrefix + featureKey;

    private const string O = Products.WhatsAppOrders, I = Products.Invoices, B = Products.Bookings, C = Products.Courses,
        P = Products.Property, S = Products.School, H = Products.Care;

    private static FeatureDef F(string key, string product, string name, string description, string[] routes, string[] pages,
        string? gate = null, string? count = null, bool core = false) => new(key, product, name, description, routes, pages, gate, count, core);

    public static readonly IReadOnlyList<FeatureDef> All =
    [
        // OrderLink
        F("orders.catalogue", O, "Products and categories", "The product catalogue: products, variants, images and categories.",
            ["/api/products", "/api/categories"], ["/dashboard/products", "/dashboard/categories"], count: LimitKeys.Products, core: true),
        F("orders.orders", O, "Orders", "The order list, order status and manual payment updates.",
            ["/api/orders"], ["/dashboard/orders"], core: true),
        F("orders.inventory", O, "Stock", "Stock tracking, \"Only N left\" on the store and low-stock alerts.",
            ["/api/inventory"], ["/dashboard/inventory"], gate: LimitKeys.Inventory),
        F("orders.delivery_zones", O, "Delivery zones", "Delivery areas and fees at checkout.",
            ["/api/delivery-zones"], ["/dashboard/delivery"], count: LimitKeys.DeliveryZones),
        F("orders.discount_codes", O, "Discount codes", "Codes customers enter at checkout.",
            ["/api/discount-codes"], ["/dashboard/discounts"], count: LimitKeys.DiscountCodes),
        F("orders.online_payments", O, "Online payments", "Customers pay orders online into the store's own Paystack.",
            ["/api/store/payments", "/api/orders/{id:guid}/payments/{reference}/verify"], ["/dashboard/payments"], gate: LimitKeys.OnlinePayments),
        F("orders.custom_domain", O, "Custom domain", "The store on the business's own domain.",
            ["/api/store/domain"], ["/dashboard/settings/domain"], gate: LimitKeys.CustomDomain),
        F("orders.staff_seats", O, "Team", "Inviting staff and admins to the store.",
            ["/api/team"], ["/dashboard/team"], count: LimitKeys.TeamSeats),
        F("orders.remove_branding", O, "Remove LinkSuite branding", "The store without the \"Powered by\" footer.",
            [], [], gate: LimitKeys.RemoveBranding),

        // InvoiceLink
        F("invoices.invoices", I, "Invoices", "Creating, sending and recording payments on invoices.",
            ["/api/invoices", "/api/invoice-dashboard"], ["/app/invoices"], count: LimitKeys.InvoicesPerMonth, core: true),
        F("invoices.clients", I, "Clients", "The client list.", ["/api/clients"], ["/app/clients"], core: true),
        F("invoices.items", I, "Saved items", "Saved products and services to add to invoices.", ["/api/items"], ["/app/items"]),
        F("invoices.quotes", I, "Quotes", "Quotes clients accept online and that become invoices.", ["/api/quotes"], ["/app/quotes"]),
        F("invoices.recurring", I, "Recurring invoices", "Invoices sent on a schedule.", ["/api/recurring"], ["/app/recurring"],
            gate: LimitKeys.Recurring),
        F("invoices.reminders", I, "Payment reminders", "Automatic reminders before and after the due date.", [], ["/app/settings"],
            gate: LimitKeys.Reminders),
        F("invoices.payment_links", I, "Payment links", "Clients pay invoices online into the business's Paystack.",
            ["/api/business/paystack"], ["/app/settings"], gate: LimitKeys.PaymentLinks),
        F("invoices.expenses", I, "Expenses", "Expenses with receipts.", ["/api/expenses"], ["/app/expenses"], gate: LimitKeys.Expenses),
        F("invoices.reports", I, "Reports", "Profit and loss reports and exports.", ["/api/reports"], ["/app/reports"], gate: LimitKeys.Reports),
        F("invoices.premium_templates", I, "Premium templates", "The premium invoice designs.", [], ["/app/settings"],
            gate: LimitKeys.PremiumTemplates),
        F("invoices.brand_images", I, "Logo, signature and stamp", "Brand images on documents.",
            ["/api/business/logo", "/api/business/signature", "/api/business/stamp"], ["/app/settings"], gate: LimitKeys.BrandImages),
        F("invoices.multi_currency", I, "Exchange rates", "Invoices in other currencies with live exchange rates.", ["/api/exchange-rates"], []),
        F("invoices.team", I, "Team", "Inviting staff, admins and accountants.", ["/api/team"], ["/app/team"], count: LimitKeys.TeamSeats),
        F("invoices.remove_branding", I, "Remove LinkSuite branding", "Documents without the \"Made with\" line.", [], [],
            gate: LimitKeys.RemoveBranding),

        // BookLink
        F("bookings.bookings", B, "Bookings and calendar", "The calendar, the booking list and taking bookings.",
            ["/api/bookings", "/api/calendar", "/api/availability", "/api/booking-dashboard"], ["/app/calendar", "/app/bookings"],
            count: LimitKeys.BookingsPerMonth, core: true),
        F("bookings.services", B, "Services", "The services customers book.", ["/api/services"], ["/app/services"], core: true),
        F("bookings.staff", B, "Staff", "Staff, their schedules and time off.", ["/api/staff"], ["/app/staff"], count: LimitKeys.StaffMembers),
        F("bookings.customers", B, "Customers", "The customer list.", ["/api/booking-customers"], ["/app/customers"]),
        F("bookings.reports", B, "Reports", "Booking and revenue reports.", ["/api/booking-reports"], ["/app/reports"]),
        F("bookings.deposits", B, "Deposits", "Customers pay a deposit online when they book.", ["/api/booking-business/paystack"], ["/app/settings"],
            gate: LimitKeys.Deposits),
        F("bookings.reminders", B, "Reminders", "Booking reminders to customers.", [], ["/app/settings"], gate: LimitKeys.BookingReminders),
        F("bookings.team", B, "Team", "Inviting staff and admins.", ["/api/team"], ["/app/team"], count: LimitKeys.TeamSeats),
        F("bookings.remove_branding", B, "Remove LinkSuite branding", "The booking page without the \"Powered by\" footer.", [], [],
            gate: LimitKeys.RemoveBranding),

        // LearnLink
        F("courses.courses", C, "Courses", "Building courses: sections, lessons, videos and resources.",
            ["/api/studio/courses", "/api/studio/sections", "/api/studio/lessons"], ["/studio/courses"], count: LimitKeys.Courses, core: true),
        F("courses.quizzes", C, "Quizzes", "Lesson quizzes.", ["/api/studio/lessons/{id:guid}/quiz"], []),
        F("courses.marketplace", C, "Marketplace", "Submitting courses to the LearnLink marketplace.",
            ["/api/studio/courses/{id:guid}/submit-to-marketplace"], []),
        F("courses.students", C, "Students", "The learner list and progress.", ["/api/studio/students"], ["/studio/students"]),
        F("courses.qa", C, "Questions and answers", "Learner questions on lessons.", ["/api/studio/questions"], ["/studio/questions"]),
        F("courses.reviews", C, "Reviews", "Course reviews.", ["/api/studio/reviews"], ["/studio/reviews"]),
        F("courses.coupons", C, "Coupons", "Discount coupons on courses.", ["/api/studio/coupons"], ["/studio/coupons"], gate: LimitKeys.Coupons),
        F("courses.certificates", C, "Certificates", "Completion certificates for learners.", [], [], gate: LimitKeys.Certificates),
        F("courses.earnings", C, "Earnings and payouts", "Course sales, payouts and refunds.",
            ["/api/studio/earnings", "/api/studio/payouts", "/api/studio/orders", "/api/academy/payout-account"], ["/studio/earnings"]),
        F("courses.team", C, "Team", "Inviting instructors and admins.", ["/api/team"], ["/studio/team"], count: LimitKeys.TeamSeats),
        F("courses.remove_branding", C, "Remove LinkSuite branding", "The academy without the \"Powered by\" footer.", [], [],
            gate: LimitKeys.RemoveBranding),

        // PropertyLink
        F("property.listings", P, "Listings", "Creating and publishing listings.", ["/api/property/listings"], ["/studio/listings"],
            count: LimitKeys.Listings, core: true),
        F("property.projects", P, "Projects", "Developer project pages.", ["/api/property/projects"], ["/studio/projects"], count: LimitKeys.Projects),
        F("property.enquiries", P, "Enquiries", "Enquiries from seekers.", ["/api/property/enquiries"], ["/studio/enquiries"]),
        F("property.viewings", P, "Viewings", "Inspection slots and booked viewings.", ["/api/property/inspection-slots", "/api/property/inspections"],
            ["/studio/viewings"]),
        F("property.short_lets", P, "Short-lets", "Short-let stays, availability and blocked dates.",
            ["/api/property/stays", "/api/property/listings/{id:guid}/blocks"], ["/studio/stays"]),
        F("property.boosts", P, "Boosts", "Paid boosts that put listings first.",
            ["/api/property/boost-options", "/api/property/boosts", "/api/property/listings/{id:guid}/boosts"], ["/studio/boosts"]),
        F("property.banners", P, "Banner ads", "Paid banner adverts on PropertyLink.",
            ["/api/property/banner-options", "/api/property/banner-slots", "/api/property/banner-images", "/api/property/banners"], ["/studio/banners"]),
        F("property.earnings", P, "Earnings and payouts", "Short-let earnings and payouts.",
            ["/api/property/earnings", "/api/property/payouts", "/api/property/payout-account"], ["/studio/earnings"]),
        F("property.stats", P, "Stats", "Views and lead stats.", ["/api/property/stats"], ["/studio/stats"], gate: LimitKeys.ListingStats),
        F("property.verification", P, "Verification", "The verified badge.", ["/api/property/verification"], ["/studio/verification"]),
        F("property.team", P, "Team", "Inviting agents and admins.", ["/api/team"], ["/studio/team"], count: LimitKeys.TeamSeats),

        // SchoolLink
        F("school.students", S, "Students", "Students, guardians, transfers and status.", ["/api/school/students", "/api/school/guardians"],
            ["/app/students"], count: LimitKeys.Students, core: true),
        F("school.imports", S, "Imports", "Spreadsheet imports of students, staff, scores and more.",
            ["/api/school/imports", "/api/school/students/import"], []),
        F("school.id_cards", S, "ID cards", "Printable student ID cards.", ["/api/school/students/id-cards.pdf"], []),
        F("school.promotion", S, "Next session", "Promoting students into the next session.", ["/api/school/promotion"], ["/app/promotion"]),
        F("school.attendance", S, "Attendance", "Daily class attendance.",
            ["/api/school/attendance", "/api/school/students/{id:guid}/attendance", "/api/parent/children/{studentId:guid}/attendance"], ["/app/attendance"]),
        F("school.subject_attendance", S, "Subject attendance", "Attendance per lesson period.",
            ["/api/school/subject-attendance", "/api/school/students/{id:guid}/subject-attendance", "/api/school/settings/subject-attendance",
                "/api/student/subject-attendance", "/api/parent/children/{studentId:guid}/subject-attendance"], ["/app/attendance/subjects"]),
        F("school.timetable", S, "Timetable", "Class timetables.", ["/api/school/timetable", "/api/student/timetable", "/api/parent/children/{studentId:guid}/timetable"], ["/app/timetable", "/student/timetable"]),
        F("school.exams", S, "Exam timetable", "Exam periods and sittings.",
            ["/api/school/exam-periods", "/api/school/exam-sittings", "/api/student/exam-timetable", "/api/parent/children/{studentId:guid}/exam-timetable"], ["/app/exams"]),
        F("school.results", S, "Scores and results", "Scores, results, broadsheets and comments.",
            ["/api/school/scores", "/api/school/results", "/api/school/comment-bank", "/api/student/results", "/api/parent/children/{studentId:guid}/results"], ["/app/scores", "/app/results"], core: true),
        F("school.report_cards", S, "Report cards", "Report card PDFs and bundles.", ["/api/school/report-cards", "/api/student/report-card", "/api/parent/children/{studentId:guid}/report-card"], []),
        F("school.traits", S, "Traits", "Affective and psychomotor ratings.", ["/api/school/students/{id:guid}/traits", "/api/school/traits"], []),
        F("school.developmental", S, "Developmental records", "Early-years developmental areas.",
            ["/api/school/students/{id:guid}/developmental", "/api/school/developmental"], []),
        F("school.homework", S, "Assignments", "Assignments set to classes.", ["/api/school/assignments", "/api/student/assignments", "/api/parent/children/{studentId:guid}/assignments"],
            ["/app/assignments", "/student/assignments"]),
        F("school.homework_submissions", S, "Homework submissions", "Students and parents hand in homework online; teachers mark it.",
            ["/api/school/assignments/{id:guid}/submissions", "/api/student/assignments/{id:guid}/submit", "/api/parent/children/{studentId:guid}/assignments/{id:guid}/submit"], []),
        F("school.lesson_plans", S, "Lesson plans", "Lesson plans and their review.", ["/api/school/lesson-plans", "/api/school/settings/lesson-plans"],
            ["/app/lesson-plans"]),
        F("school.cbt", S, "CBT", "Computer-based tests and the question bank.", ["/api/school/questions", "/api/school/cbt", "/api/student/cbt"],
            ["/app/questions", "/app/cbt", "/student/cbt"]),
        F("school.theory_cbt", S, "Theory CBT", "Written (theory) answers in CBT papers, marked by teachers.",
            ["/api/school/cbt/papers/{id:guid}/theory", "/api/school/cbt/theory-answers"], []),
        F("school.play", S, "Play", "Learning games: spelling, word search, teasers.",
            ["/api/school/play", "/api/school/classes/{id:guid}/play-scores", "/api/school/settings/play", "/api/student/play", "/api/class-device/play"],
            ["/app/play", "/student/play"]),
        F("school.class_devices", S, "Class devices", "Shared classroom devices with picture-code sign-in.",
            ["/api/school/classes/{id:guid}/device-sign-in", "/api/school/classes/{id:guid}/device-link", "/api/school/class-devices",
                "/api/school/students/{id:guid}/picture-code", "/api/class-device"], ["/app/class-devices"]),
        F("school.student_portal", S, "Student portal", "Student sign-in and the student app.", ["/api/school/students/{id:guid}/login", "/api/student/me", "/api/student/overview"],
            ["/student"]),
        F("school.fees", S, "Fees", "Fee items, invoices, payments, debtors and finance.",
            ["/api/school/fee-items", "/api/school/fee-structure", "/api/school/invoices", "/api/school/payments", "/api/school/debtors",
                "/api/school/debtors.csv", "/api/school/finance", "/api/school/settings/finance", "/api/parent/children/{studentId:guid}/invoices", "/api/parent/payments"], ["/app/fees"]),
        F("school.online_fees", S, "Online fee payments", "Parents pay fees online into the school's Paystack.", ["/api/school/settings/paystack"], [],
            gate: LimitKeys.OnlineFees),
        F("school.expenses", S, "Expenses", "School expenses with receipts.", ["/api/school/expenses"], ["/app/fees/expenses"]),
        F("school.library", S, "Library", "Books, copies, loans and fines.", ["/api/school/library", "/api/parent/children/{studentId:guid}/library"], ["/app/library"]),
        F("school.transport", S, "Transport", "Buses, routes and riders.", ["/api/school/transport", "/api/parent/children/{studentId:guid}/transport"], ["/app/transport"]),
        F("school.hostel", S, "Hostel", "Hostels, rooms, beds, boarders and exeats.",
            ["/api/school/hostels", "/api/school/hostel-rooms", "/api/school/hostel-beds", "/api/school/exeats", "/api/parent/children/{studentId:guid}/hostel", "/api/parent/children/{studentId:guid}/exeats"], ["/app/hostel"]),
        F("school.payroll", S, "Payroll", "Salaries, payroll runs and payslips.", ["/api/school/payroll", "/api/school/my-payslips"],
            ["/app/payroll", "/app/payslips"]),
        F("school.messages", S, "Messages", "Messages between staff and parents.", ["/api/school/threads", "/api/parent/children/{studentId:guid}/threads", "/api/parent/threads"], ["/app/messages"]),
        F("school.announcements", S, "Announcements", "Announcements to parents and students.",
            ["/api/school/announcements", "/api/student/announcements", "/api/parent/children/{studentId:guid}/announcements"], ["/app/announcements"]),
        F("school.parent_portal", S, "Parent app", "The parent app for the school's children, and inviting guardians to it.",
            ["/api/school/guardians/{id:guid}/invite", "/api/school/guardians/invite-all", "/api/parent"], []),
        F("school.branches", S, "Branches", "A group of schools with a combined dashboard.", ["/api/group"], ["/app/branches"],
            count: LimitKeys.Branches),
        F("school.remove_branding", S, "Remove LinkSuite branding", "Report cards and receipts without LinkSuite branding.", [], [],
            gate: LimitKeys.RemoveBranding),

        // CareLink
        F("care.patients", H, "Patients", "Patient records and registration.", ["/api/care/patients"], ["/app/patients"], core: true),
        F("care.visits", H, "Queue and consultations", "Check-in, triage, consultations, prescriptions and tests.",
            ["/api/care/visits", "/api/care/queue", "/api/care/consultations", "/api/care/prescriptions", "/api/care/tests"], ["/app/queue", "/app/visits"],
            core: true),
        F("care.appointments", H, "Appointments", "Doctors' schedules and appointments.", ["/api/care/appointments", "/api/care/doctors", "/api/care-portal/patients/{id:guid}/appointments", "/api/care-portal/patients/{id:guid}/doctors"],
            ["/app/appointments"]),
        F("care.lab", H, "Lab", "The lab test menu, worklist, samples and results.", ["/api/care/lab", "/api/care-portal/patients/{id:guid}/results"], ["/app/lab"]),
        F("care.pharmacy", H, "Pharmacy", "Pharmacy stock, receipts, counts and dispensing.", ["/api/care/pharmacy"], ["/app/pharmacy"]),
        F("care.hmo", H, "HMO", "HMO providers, cover and claims.",
            ["/api/care/hmo", "/api/care/patients/{id:guid}/hmo-cover", "/api/care/bills/{id:guid}/hmo"], ["/app/hmo"]),
        F("care.maternity", H, "Maternity", "Pregnancies, antenatal visits, delivery and postnatal checks.",
            ["/api/care/patients/{id:guid}/pregnancies", "/api/care/pregnancies", "/api/care/antenatal-visits", "/api/care-portal/patients/{id:guid}/antenatal"], ["/app/maternity"]),
        F("care.theatre", H, "Theatre", "Theatre rooms, the list, procedures and operation notes.",
            ["/api/care/theatre", "/api/care/patients/{id:guid}/procedures"], ["/app/theatre"]),
        F("care.telemedicine", H, "Telemedicine", "Video appointments.", ["/api/care/video", "/api/care/appointments/{id:guid}/video", "/api/care-portal/patients/{id:guid}/appointments/{appointmentId:guid}/video"], ["/app/video"]),
        F("care.inpatients", H, "Wards and inpatients", "Wards, beds, admissions, ward rounds, medication and discharge.",
            ["/api/care/wards", "/api/care/beds", "/api/care/bed-board", "/api/care/admissions", "/api/care/ward-rounds", "/api/care/doses"],
            ["/app/beds", "/app/admissions", "/app/wards", "/app/admit"], count: LimitKeys.Beds),
        F("care.billing", H, "Bills and payments", "Bills, payments and the price list.", ["/api/care/bills", "/api/care/payments", "/api/care/price-list", "/api/care-portal/patients/{id:guid}/bills", "/api/care-portal/patients/{id:guid}/receipts", "/api/care-portal/payments"],
            ["/app/bills", "/app/price-list"], core: true),
        F("care.online_payments", H, "Online payments", "Patients pay bills online into the clinic's Paystack.",
            ["/api/care/settings/paystack", "/api/care/payments/online"], [], gate: LimitKeys.OnlinePayments),
        F("care.reports", H, "Reports", "Takings, debtors, revenue and deposits reports.", ["/api/care/reports"], ["/app/reports"]),
        F("care.portal", H, "Patient portal", "The clinic's patient portal, inviting patients to it and their portal links.",
            ["/api/care/patients/{id:guid}/invites", "/api/care/patients/{id:guid}/portal-links", "/api/care-portal/patients", "/api/care-portal/payments"], []),
        F("care.imports", H, "Imports", "Spreadsheet imports of patients, staff and price lists.", ["/api/care/imports"], []),
        F("care.branches", H, "Branches", "A group of clinics with a combined dashboard.", ["/api/group"], ["/app/branches"], count: LimitKeys.Branches),
        F("care.remove_branding", H, "Remove LinkSuite branding", "Documents without LinkSuite branding.", [], [], gate: LimitKeys.RemoveBranding),

        // Every app
        F("platform.sms", Platform, "Text messages", "SMS credits, settings and the message log.", ["/api/sms"], ["/app/settings/sms"]),
        F("platform.push", Platform, "Push notifications", "Phone and browser push notifications.", ["/api/me/push"], []),
    ];

    public static readonly IReadOnlyDictionary<string, FeatureDef> ByKey = All.ToDictionary(f => f.Key, StringComparer.Ordinal);

    public static FeatureDef? Find(string? key) => key is not null && ByKey.TryGetValue(key.Trim().ToLowerInvariant(), out var f) ? f : null;

    /// <summary>The features a business of <paramref name="product"/> can have: its product's and the platform's.</summary>
    public static IEnumerable<FeatureDef> ForProduct(string product) => All.Where(f => f.Product == product || f.Product == Platform);

    /// <summary>The feature whose on/off plan limit is <paramref name="limitKey"/> in <paramref name="product"/>, if any.</summary>
    public static FeatureDef? ForGate(string product, string limitKey) =>
        All.FirstOrDefault(f => f.Product == product && f.GateKey == limitKey);

    /// <summary>Whether a mapped route template is one of <paramref name="feature"/>'s routes.</summary>
    public static bool Gates(FeatureDef feature, string template) => feature.Routes.Any(r => Matches(r, template));

    public static bool Matches(string route, string template)
    {
        var t = template.TrimEnd('/');
        var r = route.TrimEnd('/');
        return t.Equals(r, StringComparison.OrdinalIgnoreCase) || t.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The features whose routes cover a route template.</summary>
    public static IReadOnlyList<string> KeysForRoute(string template) => All.Where(f => Gates(f, template)).Select(f => f.Key).ToList();

    // Plan limits

    private static LimitDef Switch(string key, string label, string description) => new(key, label, LimitKind.Switch, null, description, false);
    private static LimitDef Count(string key, string label, string unit, string description) => new(key, label, LimitKind.Count, unit, description, true);

    private static readonly LimitDef RemoveBranding = Switch(LimitKeys.RemoveBranding, "Remove branding", "Hides the LinkSuite branding.");
    private static readonly LimitDef TeamSeats = Count(LimitKeys.TeamSeats, "Team seats", "members", "Members of the business, the owner included.");
    private static readonly LimitDef Branches = Count(LimitKeys.Branches, "Branches", "branches", "Branches in a group, the head office included; 0 = no groups.");

    /// <summary>Every limit key each product's plans use, in the order the plan editor shows them.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<LimitDef>> Limits = new Dictionary<string, IReadOnlyList<LimitDef>>
    {
        [O] =
        [
            Count(LimitKeys.Products, "Products", "products", "Products in the catalogue."),
            Count(LimitKeys.DeliveryZones, "Delivery zones", "zones", "Delivery areas with their own fee."),
            Count(LimitKeys.DiscountCodes, "Discount codes", "codes", "Codes at checkout; 0 = none."),
            Switch(LimitKeys.Inventory, "Stock tracking", "Stock levels, \"Only N left\" and low-stock alerts."),
            Switch(LimitKeys.OnlinePayments, "Online payments", "Orders paid online into the store's Paystack."),
            Switch(LimitKeys.CustomDomain, "Custom domain", "The store on its own domain."),
            RemoveBranding, TeamSeats,
        ],
        [I] =
        [
            Count(LimitKeys.InvoicesPerMonth, "Invoices a month", "invoices", "Invoices created each calendar month."),
            Switch(LimitKeys.PremiumTemplates, "Premium templates", "The premium invoice designs."),
            Switch(LimitKeys.BrandImages, "Logo, signature and stamp", "Brand images uploaded and printed on documents."),
            Switch(LimitKeys.Reminders, "Payment reminders", "Automatic reminders."),
            Switch(LimitKeys.Recurring, "Recurring invoices", "Invoices sent on a schedule."),
            Switch(LimitKeys.PaymentLinks, "Payment links", "Invoices paid online."),
            Switch(LimitKeys.Expenses, "Expenses", "Expense tracking."),
            Switch(LimitKeys.Reports, "Reports", "Profit and loss reports."),
            RemoveBranding, TeamSeats,
        ],
        [B] =
        [
            Count(LimitKeys.StaffMembers, "Staff members", "staff", "Staff who take bookings."),
            Count(LimitKeys.BookingsPerMonth, "Bookings a month", "bookings", "Bookings each calendar month."),
            Switch(LimitKeys.Deposits, "Deposits", "Online deposits when booking."),
            Switch(LimitKeys.BookingReminders, "Reminders", "Booking reminders."),
            RemoveBranding, TeamSeats,
        ],
        [C] =
        [
            Count(LimitKeys.Courses, "Courses", "courses", "Courses in the academy."),
            new(LimitKeys.VideoStorageMb, "Video storage", LimitKind.Number, "MB", "Video storage across all courses.", true),
            new(LimitKeys.AcademyFeePercent, "Fee on academy sales", LimitKind.Number, "%", "LinkSuite's share of each academy sale.", false),
            Switch(LimitKeys.Coupons, "Coupons", "Discount coupons."),
            Switch(LimitKeys.Certificates, "Certificates", "Completion certificates."),
            RemoveBranding, TeamSeats,
        ],
        [P] =
        [
            Count(LimitKeys.Listings, "Listings", "listings", "Listings live, in review or hidden."),
            new(LimitKeys.ListingExpiryDays, "Listing stays up", LimitKind.Number, "days", "Days a listing stays up before it needs renewing.", true),
            Switch(LimitKeys.ListingStats, "Views and lead stats", "Listing stats."),
            Count(LimitKeys.Projects, "Projects", "projects", "Developer project pages live, in review or hidden; 0 = none."),
            TeamSeats,
        ],
        [S] =
        [
            Count(LimitKeys.Students, "Active students", "students", "Active students."),
            TeamSeats, RemoveBranding,
            Switch(LimitKeys.OnlineFees, "Online fee payments", "Fees paid online."),
            Branches,
        ],
        [H] =
        [
            TeamSeats,
            Count(LimitKeys.Beds, "Active beds", "beds", "Beds in wards; 0 = no inpatients."),
            Switch(LimitKeys.OnlinePayments, "Online patient payments", "Bills paid online."),
            RemoveBranding, Branches,
        ],
    };

    public static IReadOnlyList<LimitDef> LimitsFor(string product) => Limits.TryGetValue(product, out var l) ? l : [];
}
