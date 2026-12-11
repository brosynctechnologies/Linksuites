using Saas.Domain.Property;
using Saas.Domain.Payouts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Saas.Domain.Bookings;
using Saas.Domain.Core;
using Saas.Domain.Courses;
using Saas.Domain.Invoices;
using Saas.Domain.Orders;
using Saas.Domain.School;

namespace Saas.Application.Common;

/// <summary>
/// The tenant the current request acts for. Set from the JWT for signed-in users,
/// or from the store slug on public storefront requests.
/// </summary>
public interface ITenantContext
{
    Guid? TenantId { get; }
    void SetTenant(Guid tenantId);
}

public interface ICurrentUser
{
    Guid? UserId { get; }
    MemberRole? Role { get; }
    string? IpAddress { get; }
    /// <summary>True on support's read-only view-as tokens: hide lasting secrets such as calendar feed links.</summary>
    bool IsSupportView => false;
    /// <summary>When the caller's access token was issued (its <c>iat</c> claim, whole seconds); null outside a request.</summary>
    DateTimeOffset? TokenIssuedAt => null;
}

public interface IAppDbContext
{
    DbSet<Tenant> Tenants { get; }
    DbSet<AppUser> Users { get; }
    DbSet<Membership> Memberships { get; }
    DbSet<BranchGroup> BranchGroups { get; }
    DbSet<BranchGroupMember> BranchGroupMembers { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Plan> Plans { get; }
    DbSet<Subscription> Subscriptions { get; }
    DbSet<PaygRate> PaygRates { get; }
    DbSet<Payment> Payments { get; }
    DbSet<PlatformPaymentSettings> PlatformPaymentSettings { get; }
    DbSet<PlatformBotProtectionSettings> PlatformBotProtectionSettings { get; }
    DbSet<FeatureFlag> FeatureFlags { get; }
    DbSet<FeatureRule> FeatureRules { get; }
    DbSet<ErrorEvent> ErrorEvents { get; }
    DbSet<StoredFile> Files { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<UserNotification> UserNotifications { get; }
    DbSet<WebPushSubscription> WebPushSubscriptions { get; }
    DbSet<WebPushMessage> WebPushMessages { get; }
    DbSet<SmsAccount> SmsAccounts { get; }
    DbSet<SmsLedgerEntry> SmsLedger { get; }
    DbSet<SmsMessage> SmsMessages { get; }
    DbSet<SmsPurchase> SmsPurchases { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<PlatformAdmin> PlatformAdmins { get; }
    DbSet<AdminAuthenticator> AdminAuthenticators { get; }
    DbSet<AdminRecoveryCode> AdminRecoveryCodes { get; }
    DbSet<PlatformSignInSettings> PlatformSignInSettings { get; }
    DbSet<JobRun> JobRuns { get; }
    DbSet<AuthSession> AuthSessions { get; }
    DbSet<EmailCampaign> EmailCampaigns { get; }
    DbSet<EmailCampaignRecipient> EmailCampaignRecipients { get; }
    DbSet<SavedReport> SavedReports { get; }

    DbSet<Store> Stores { get; }
    DbSet<Category> Categories { get; }
    DbSet<Product> Products { get; }
    DbSet<ProductImage> ProductImages { get; }
    DbSet<ProductVariant> ProductVariants { get; }
    DbSet<DeliveryZone> DeliveryZones { get; }
    DbSet<DiscountCode> DiscountCodes { get; }
    DbSet<Customer> Customers { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderStatusHistory> OrderStatusHistory { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<StockAdjustment> StockAdjustments { get; }
    DbSet<OrderPayment> OrderPayments { get; }

    DbSet<BusinessSettings> BusinessSettings { get; }
    DbSet<Client> Clients { get; }
    DbSet<CatalogItem> CatalogItems { get; }
    DbSet<TaxRate> TaxRates { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<InvoiceItem> InvoiceItems { get; }
    DbSet<InvoicePayment> InvoicePayments { get; }
    DbSet<InvoiceEvent> InvoiceEvents { get; }
    DbSet<Quote> Quotes { get; }
    DbSet<RecurringSchedule> RecurringSchedules { get; }
    DbSet<Expense> Expenses { get; }
    DbSet<Invitation> Invitations { get; }
    DbSet<ExchangeRate> ExchangeRates { get; }

    DbSet<BookingBusiness> BookingBusinesses { get; }
    DbSet<BusinessHours> BusinessHours { get; }
    DbSet<BookableService> BookableServices { get; }
    DbSet<StaffMember> StaffMembers { get; }
    DbSet<TimeOff> TimeOffs { get; }
    DbSet<BookingCustomer> BookingCustomers { get; }
    DbSet<Booking> Bookings { get; }
    DbSet<BookingPayment> BookingPayments { get; }
    DbSet<BookingCheckout> BookingCheckouts { get; }
    DbSet<BookingStatusHistory> BookingStatusHistory { get; }
    DbSet<BookingReminder> BookingReminders { get; }

    DbSet<Academy> Academies { get; }
    DbSet<CourseCategory> CourseCategories { get; }
    DbSet<Course> Courses { get; }
    DbSet<CourseSection> CourseSections { get; }
    DbSet<Lesson> Lessons { get; }
    DbSet<Video> Videos { get; }
    DbSet<LessonResource> LessonResources { get; }
    DbSet<QuizAttempt> QuizAttempts { get; }
    DbSet<Enrollment> Enrollments { get; }
    DbSet<LessonProgress> LessonProgress { get; }
    DbSet<LessonNote> LessonNotes { get; }
    DbSet<LessonQuestion> LessonQuestions { get; }
    DbSet<LessonAnswer> LessonAnswers { get; }
    DbSet<CourseReview> CourseReviews { get; }
    DbSet<CourseCoupon> CourseCoupons { get; }
    DbSet<CourseOrder> CourseOrders { get; }
    DbSet<Earning> Earnings { get; }
    DbSet<PaymentSplit> PaymentSplits { get; }
    DbSet<Payout> Payouts { get; }
    DbSet<PaystackTransferEvent> PaystackTransferEvents { get; }
    DbSet<Certificate> Certificates { get; }

    // SchoolLink
    DbSet<SchoolProfile> SchoolProfiles { get; }
    DbSet<StaffProfile> StaffProfiles { get; }
    DbSet<AcademicSession> AcademicSessions { get; }
    DbSet<Term> Terms { get; }
    DbSet<Level> Levels { get; }
    DbSet<SchoolClass> SchoolClasses { get; }
    DbSet<Subject> Subjects { get; }
    DbSet<ClassSubject> ClassSubjects { get; }
    DbSet<AssessmentComponent> AssessmentComponents { get; }
    DbSet<GradingBand> GradingBands { get; }
    DbSet<Student> Students { get; }
    DbSet<Enrolment> Enrolments { get; }
    DbSet<Guardian> Guardians { get; }
    DbSet<StudentGuardian> StudentGuardians { get; }
    DbSet<GuardianInvite> GuardianInvites { get; }
    DbSet<ImportBatch> ImportBatches { get; }
    DbSet<AttendanceRegister> AttendanceRegisters { get; }
    DbSet<AttendanceMark> AttendanceMarks { get; }
    DbSet<AbsenceAlert> AbsenceAlerts { get; }
    DbSet<Score> Scores { get; }
    DbSet<Assignment> Assignments { get; }
    DbSet<AssignmentSubmission> AssignmentSubmissions { get; }
    DbSet<LessonPlan> LessonPlans { get; }
    DbSet<ExamPeriod> ExamPeriods { get; }
    DbSet<ExamSitting> ExamSittings { get; }
    DbSet<BankQuestion> BankQuestions { get; }
    DbSet<CbtPaper> CbtPapers { get; }
    DbSet<CbtPaperPick> CbtPaperPicks { get; }
    DbSet<CbtAttempt> CbtAttempts { get; }
    DbSet<CbtAttemptItem> CbtAttemptItems { get; }
    DbSet<WordList> WordLists { get; }
    DbSet<BrainTeaser> BrainTeasers { get; }
    DbSet<PupilSignInCode> PupilSignInCodes { get; }
    DbSet<ClassDeviceLink> ClassDeviceLinks { get; }
    DbSet<ClassDevice> ClassDevices { get; }
    DbSet<PupilSession> PupilSessions { get; }
    DbSet<PlayRound> PlayRounds { get; }
    DbSet<TermResultLock> TermResultLocks { get; }
    DbSet<SubjectResult> SubjectResults { get; }
    DbSet<CommentBankEntry> CommentBankEntries { get; }
    DbSet<TraitCriterion> TraitCriteria { get; }
    DbSet<TraitRating> TraitRatings { get; }
    DbSet<DevelopmentalArea> DevelopmentalAreas { get; }
    DbSet<DevelopmentalScale> DevelopmentalScales { get; }
    DbSet<DevelopmentalRating> DevelopmentalRatings { get; }
    DbSet<TermResult> TermResults { get; }
    DbSet<ResultsNotice> ResultsNotices { get; }
    DbSet<ReportCardBundle> ReportCardBundles { get; }
    DbSet<FeeItem> FeeItems { get; }
    DbSet<FeeStructureLine> FeeStructureLines { get; }
    DbSet<StudentInvoice> StudentInvoices { get; }
    DbSet<InvoiceLine> InvoiceLines { get; }
    DbSet<Instalment> Instalments { get; }
    DbSet<FeePayment> FeePayments { get; }
    DbSet<FeeReminder> FeeReminders { get; }
    DbSet<SchoolExpense> SchoolExpenses { get; }
    DbSet<Announcement> Announcements { get; }
    DbSet<AnnouncementDelivery> AnnouncementDeliveries { get; }
    DbSet<MessageThread> MessageThreads { get; }
    DbSet<Message> Messages { get; }
    DbSet<TimetableSlot> TimetableSlots { get; }
    DbSet<SubjectRegister> SubjectRegisters { get; }
    DbSet<SubjectAttendanceMark> SubjectAttendanceMarks { get; }
    DbSet<LibraryBook> LibraryBooks { get; }
    DbSet<LibraryCopy> LibraryCopies { get; }
    DbSet<LibraryLoan> LibraryLoans { get; }
    DbSet<SchoolBus> SchoolBuses { get; }
    DbSet<TransportRoute> TransportRoutes { get; }
    DbSet<TransportStop> TransportStops { get; }
    DbSet<TransportAssignment> TransportAssignments { get; }
    DbSet<Hostel> Hostels { get; }
    DbSet<HostelRoom> HostelRooms { get; }
    DbSet<HostelBed> HostelBeds { get; }
    DbSet<BedAllocation> BedAllocations { get; }
    DbSet<ExeatRequest> ExeatRequests { get; }
    DbSet<StaffSalary> StaffSalaries { get; }
    DbSet<PayrollRun> PayrollRuns { get; }
    DbSet<Payslip> Payslips { get; }

    // Property Listing Website
    DbSet<Location> Locations { get; }
    DbSet<PropertyType> PropertyTypes { get; }
    DbSet<Amenity> Amenities { get; }
    DbSet<SavedListing> SavedListings { get; }
    DbSet<SavedSearch> SavedSearches { get; }
    DbSet<AgencyProfile> AgencyProfiles { get; }
    DbSet<AgentProfile> AgentProfiles { get; }
    DbSet<Listing> Listings { get; }
    DbSet<ListingCost> ListingCosts { get; }
    DbSet<ListingAmenity> ListingAmenities { get; }
    DbSet<ListingMedia> ListingMedia { get; }
    DbSet<Enquiry> Enquiries { get; }
    DbSet<InspectionSlot> InspectionSlots { get; }
    DbSet<Inspection> Inspections { get; }
    DbSet<ListingStatDay> ListingStats { get; }
    DbSet<VerificationRequest> VerificationRequests { get; }
    DbSet<ListingReport> ListingReports { get; }
    DbSet<AgentReview> AgentReviews { get; }
    DbSet<Boost> Boosts { get; }
    DbSet<StayBlock> StayBlocks { get; }
    DbSet<Stay> Stays { get; }
    DbSet<DevelopmentProject> DevelopmentProjects { get; }
    DbSet<ProjectMedia> ProjectMedia { get; }
    DbSet<Partner> Partners { get; }
    DbSet<PartnerConsent> PartnerConsents { get; }
    DbSet<PartnerLead> PartnerLeads { get; }
    DbSet<BannerImage> BannerImages { get; }
    DbSet<BannerBooking> BannerBookings { get; }
    DbSet<BannerStatDay> BannerStats { get; }
    DbSet<Article> Articles { get; }
    DbSet<ArticleImage> ArticleImages { get; }

    // CareLink
    DbSet<Saas.Domain.Care.ClinicProfile> ClinicProfiles { get; }
    DbSet<Saas.Domain.Care.CareStaffProfile> CareStaffProfiles { get; }
    DbSet<Saas.Domain.Care.PriceItem> PriceItems { get; }
    DbSet<Saas.Domain.Care.Patient> Patients { get; }
    DbSet<Saas.Domain.Care.PatientBill> PatientBills { get; }
    DbSet<Saas.Domain.Care.BillLine> BillLines { get; }
    DbSet<Saas.Domain.Care.CareAssignment> CareAssignments { get; }
    DbSet<Saas.Domain.Care.RecordAccess> RecordAccesses { get; }
    DbSet<Saas.Domain.Care.DoctorSchedule> DoctorSchedules { get; }
    DbSet<Saas.Domain.Care.Appointment> Appointments { get; }
    DbSet<Saas.Domain.Care.Visit> Visits { get; }
    DbSet<Saas.Domain.Care.VitalSigns> VitalSigns { get; }
    DbSet<Saas.Domain.Care.Consultation> Consultations { get; }
    DbSet<Saas.Domain.Care.Diagnosis> Diagnoses { get; }
    DbSet<Saas.Domain.Care.Addendum> Addenda { get; }
    DbSet<Saas.Domain.Care.Prescription> Prescriptions { get; }
    DbSet<Saas.Domain.Care.PrescriptionItem> PrescriptionItems { get; }
    DbSet<Saas.Domain.Care.TestRequest> TestRequests { get; }
    DbSet<Saas.Domain.Care.TestResultAmendment> TestResultAmendments { get; }
    DbSet<Saas.Domain.Care.Ward> Wards { get; }
    DbSet<Saas.Domain.Care.Bed> Beds { get; }
    DbSet<Saas.Domain.Care.Admission> Admissions { get; }
    DbSet<Saas.Domain.Care.BedMove> BedMoves { get; }
    DbSet<Saas.Domain.Care.CarePayment> CarePayments { get; }
    DbSet<Saas.Domain.Care.BillAdjustment> BillAdjustments { get; }
    DbSet<Saas.Domain.Care.TheatreRoom> TheatreRooms { get; }
    DbSet<Saas.Domain.Care.TheatreProcedure> TheatreProcedures { get; }
    DbSet<Saas.Domain.Care.TheatreChecklistTick> TheatreChecklistTicks { get; }
    DbSet<Saas.Domain.Care.OperationNote> OperationNotes { get; }
    DbSet<Saas.Domain.Care.NursingNote> NursingNotes { get; }
    DbSet<Saas.Domain.Care.FluidEntry> FluidEntries { get; }
    DbSet<Saas.Domain.Care.WardRound> WardRounds { get; }
    DbSet<Saas.Domain.Care.MedicationDose> MedicationDoses { get; }
    DbSet<Saas.Domain.Care.DischargeSummary> DischargeSummaries { get; }
    DbSet<Saas.Domain.Care.PatientLink> PatientLinks { get; }
    DbSet<Saas.Domain.Care.PatientInvite> PatientInvites { get; }
    DbSet<Saas.Domain.Care.LabTest> LabTests { get; }
    DbSet<Saas.Domain.Care.LabAnalyte> LabAnalytes { get; }
    DbSet<Saas.Domain.Care.LabResultValue> LabResultValues { get; }
    DbSet<Saas.Domain.Care.DrugItem> DrugItems { get; }
    DbSet<Saas.Domain.Care.DrugBatch> DrugBatches { get; }
    DbSet<Saas.Domain.Care.StockReceipt> StockReceipts { get; }
    DbSet<Saas.Domain.Care.StockMovement> StockMovements { get; }
    DbSet<Saas.Domain.Care.Dispensing> Dispensings { get; }
    DbSet<Saas.Domain.Care.HmoProvider> HmoProviders { get; }
    DbSet<Saas.Domain.Care.PatientHmoCover> PatientHmoCovers { get; }
    DbSet<Saas.Domain.Care.HmoClaim> HmoClaims { get; }
    DbSet<Saas.Domain.Care.HmoClaimLine> HmoClaimLines { get; }
    DbSet<Saas.Domain.Care.HmoClaimEvent> HmoClaimEvents { get; }
    DbSet<Saas.Domain.Care.HmoPayment> HmoPayments { get; }
    DbSet<Saas.Domain.Care.Pregnancy> Pregnancies { get; }
    DbSet<Saas.Domain.Care.AntenatalVisit> AntenatalVisits { get; }
    DbSet<Saas.Domain.Care.DeliveryRecord> DeliveryRecords { get; }
    DbSet<Saas.Domain.Care.PostnatalCheck> PostnatalChecks { get; }

    DatabaseFacade Database { get; }
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }
    /// <summary>The entity's change-tracking entry (for example to reload a tracked row that may be stale).</summary>
    Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>A composable query over raw SQL (cross-tenant; no query filters apply). Columns map to snake_case property names.</summary>
    IQueryable<T> SqlQuery<T>(FormattableString sql);

    /// <summary>Takes a Postgres transaction-scoped advisory lock; call inside a transaction. Released at commit or rollback.</summary>
    Task LockAsync(long key, CancellationToken ct);

    /// <summary>Takes a shared transaction-scoped advisory lock: many holders at once, but an exclusive <see cref="LockAsync"/> on the same key waits for them (and they wait for it).</summary>
    Task LockSharedAsync(long key, CancellationToken ct);

    /// <summary>Atomically adds one to a listing's daily counter: views, whats_app_clicks, call_clicks or enquiries.</summary>
    Task AddListingStatAsync(Guid tenantId, Guid listingId, DateOnly day, string column, CancellationToken ct = default);
    /// <summary>Adds one to a banner's impressions or clicks for the day (an upsert; counts only, nothing about the visitor).</summary>
    Task AddBannerStatAsync(Guid tenantId, Guid bookingId, DateOnly day, bool click, CancellationToken ct = default);

    /// <summary>Atomically reserves the store's next order number.</summary>
    Task<long> NextOrderNumberAsync(Guid storeId, CancellationToken ct = default);

    /// <summary>Atomically reserves the current tenant's next invoice, quote or receipt number.</summary>
    Task<long> NextDocumentNumberAsync(DocumentCounter counter, CancellationToken ct = default);
}

public sealed record Paged<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public enum DocumentCounter { Invoice, Quote, Receipt, SchoolInvoice, SchoolReceipt, CarePatient, CareBill, CareReceipt, CareSample }

/// <summary>A keyed (HMAC) hash with a server secret, for values like IP addresses that must not be reversible by guessing.</summary>
public interface IKeyedHash
{
    string Hash(string purpose, string value);
}

/// <summary>Recognises database errors the application handles, without depending on the database driver. Looks through every wrapping layer.</summary>
public interface IDbErrors
{
    /// <summary>True when an exclusion constraint rejected the change (e.g. two bookings overlapping for one staff member).</summary>
    bool IsExclusionViolation(Exception ex);
    /// <summary>True when a unique index rejected the change (e.g. two viewings booked for one agent at one time).</summary>
    bool IsUniqueViolation(Exception ex);
    /// <summary>True when one of the named unique indexes (database names, e.g. <c>ix_patients_tenant_id_nin</c>) rejected the change.</summary>
    bool IsUniqueViolationOf(Exception ex, params string[] indexNames);
    /// <summary>True when the database broke a deadlock between simultaneous writes; one of them lost a race.</summary>
    bool IsConcurrencyConflict(Exception ex);
}

public interface IFileStorage
{
    /// <summary>Saves the stream and returns its public URL.</summary>
    Task<string> SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
    /// <summary>Opens a stored file for reading, or returns null when it is missing.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default);
    /// <summary>A short-lived direct URL (cloud storage), or null when files must be streamed through the API.</summary>
    string? TemporaryUrl(string key, TimeSpan lifetime);
}

/// <summary>Public URLs. Each product has its own web app; <c>WebBaseUrl</c> is the WhatsApp Order System's.</summary>
public sealed record AppUrls(string WebBaseUrl, string ApiBaseUrl, IReadOnlyDictionary<string, string>? ProductWebUrls = null)
{
    public string Web(string product) =>
        (ProductWebUrls is not null && ProductWebUrls.TryGetValue(product, out var url) ? url : WebBaseUrl).TrimEnd('/');

    public string StoreUrl(string slug) => $"{WebBaseUrl.TrimEnd('/')}/{slug}";
    /// <summary>The public order page: by the order's unguessable token (security pass), never its short code.</summary>
    public string OrderUrl(string publicToken) => $"{WebBaseUrl.TrimEnd('/')}/o/{publicToken}";
}

/// <summary>Encrypts secrets stored in the database, such as a business's own payment key.</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}
