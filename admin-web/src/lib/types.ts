/** DTOs from docs/PLATFORM_API.md (plus the admin sections of COURSES_API.md and PROPERTY_API.md). */

export type PlatformRole = "SuperAdmin" | "Moderator" | "Finance" | "Support";

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  errors?: Record<string, string[]>;
  code?: string;
}

export interface Paged<T> {
  items: T[];
  page: number;
  pageSize: number;
  total: number;
}

/** Paid SMS (GET /api/platform/sms). Money in kobo; the provider balance is in naira as the provider reports it. */
export interface SmsTotals {
  sent: number;
  failed: number;
  refused: number;
  expired: number;
  queued: number;
  pages: number;
  chargedMinor: number;
  signInCodes: number;
}

export interface SmsOverviewDto {
  enabled: boolean;
  provider: "Termii" | "Log" | string;
  senderId: string | null;
  channel: string | null;
  priceMinor: number;
  providerBalance: { amount: number; currency: string } | null;
  providerBalanceError: string | null;
  last30Days: SmsTotals;
  allTime: SmsTotals;
  /** Unspent credit across every business. */
  creditHeldMinor: number;
  topUpsLast30DaysMinor: number;
}

export interface SmsBusinessRow {
  tenantId: string;
  name: string;
  product: string;
  balanceMinor: number;
  enabledTypes: string[];
  sentLast30Days: number;
  lastTopUpAt: string | null;
}

export type SmsLedgerKind = "TopUp" | "Send" | "Refund" | "Adjustment";

export interface SmsLedgerRow {
  id: string;
  kind: SmsLedgerKind | string;
  /** Signed: credit in is positive. */
  amountMinor: number;
  balanceAfterMinor: number;
  note: string | null;
  createdAt: string;
}

export interface SmsAdjustRequest {
  amountMinor: number;
  reason: string;
}

export interface AdminUser {
  id: string;
  fullName: string;
  email: string;
  isPlatformAdmin: boolean;
  platformRole: PlatformRole | null;
}

/** GET /api/platform/me: the signed-in admin, checked against the server while the console is open. */
export interface PlatformMe {
  id: string;
  fullName: string;
  email: string;
  platformRole: PlatformRole;
  sessionExpiresAt: string | null;
  /** The admin signs in with an authenticator app (not an emailed code). */
  authenticatorEnabled: boolean;
  /** Every admin must use an authenticator app and this one hasn't set one up: the API refuses everything but set-up until they do. */
  mustSetUpAuthenticator: boolean;
}

/** POST /api/platform/auth/login: what the second step asks for. */
export interface PlatformChallenge {
  challengeId: string;
  /** "email": a code was emailed. "authenticator": the authenticator app's code (or a recovery code); nothing is emailed. */
  method: "email" | "authenticator";
}

/** GET /api/platform/account/authenticator */
export interface AuthenticatorStatus {
  enabled: boolean;
  enabledAt: string | null;
  recoveryCodesLeft: number;
  /** A super admin requires an authenticator app for every admin. */
  required: boolean;
}

/** POST /api/platform/account/authenticator/setup: shown once. */
export interface AuthenticatorSetup {
  secret: string;
  otpauthUri: string;
  /** The setup link as a QR code (SVG), drawn by the API. */
  qrSvg: string;
}

/** Shown once: only their hashes are kept. */
export interface RecoveryCodes {
  recoveryCodes: string[];
}

/** GET/PUT /api/platform/settings/admin-sign-in (super admin). */
export interface SignInSettings {
  requireAuthenticator: boolean;
  updatedAt: string | null;
  updatedByName: string | null;
}

export interface AuthResponse {
  accessToken: string;
  refreshToken: string;
  expiresAt: string;
  user: AdminUser;
  tenant: null;
}

// Overview and health

export interface JobRunDto {
  name: string;
  lastStartedAt: string | null;
  lastSucceededAt: string | null;
  lastError: string | null;
}

export interface OverviewDto {
  products: { product: string; businesses: number; newThisMonth: number; paying: number; suspended: number }[];
  /** The NGN figure. From the price each business paid, not list price. Money figures are null for roles other than Finance and Super admin. */
  mrrMinor: number | null;
  mrrByCurrency: { currency: string; monthlyMinor: number }[] | null;
  fees: { courseFeesMinor: number; shortLetCommissionMinor: number; boostsMinor: number; totalMinor: number } | null;
  queues: { listings: number; courses: number; verifications: number; reports: number; reviews: number; payouts: number; payoutsMinor: number | null };
  failedEmails24h: number;
  jobs: JobRunDto[];
}

export interface HealthDto {
  jobs: JobRunDto[];
  outbox: { pending: number; sent: number; failed: number };
  /** `recipient` is masked ("a…@example.com") for roles other than Support and Super admin. */
  failures: { id: string; templateKey: string; recipient: string; error: string | null; attempts: number; createdAt: string }[];
}

// Businesses

export type BusinessStatus = "Active" | "Suspended" | "Closed";

export interface BusinessRow {
  id: string;
  name: string;
  slug: string;
  product: string;
  status: BusinessStatus;
  planName: string | null;
  /** null for roles other than Support and Super admin. */
  ownerEmail: string | null;
  createdAt: string;
}

export interface AuditRowDto {
  id: string;
  tenantId: string | null;
  businessName: string | null;
  product: string | null;
  actorId: string | null;
  actorName: string | null;
  action: string;
  entityType: string | null;
  entityId: string | null;
  beforeJson: string | null;
  afterJson: string | null;
  ip: string | null;
  createdAt: string;
}

export interface BusinessDetailDto {
  id: string;
  name: string;
  slug: string;
  product: string;
  status: BusinessStatus;
  country: string;
  currency: string;
  createdAt: string;
  planName: string | null;
  subscription: {
    id: string;
    planCode: string;
    planName: string;
    priceMinor: number;
    status: string;
    currentPeriodStart: string | null;
    currentPeriodEnd: string | null;
    provider: string;
  } | null;
  usage: { key: string; label: string; used: number; limit: number }[];
  /** `email` is null for roles other than Support and Super admin. */
  members: { userId: string; name: string; email: string | null; role: string; status: string; lastLoginAt: string | null }[];
  webUrl: string | null;
  recentAudit: AuditRowDto[];
  payments: { id: string; amountMinor: number; currency: string; status: string; reference: string | null; createdAt: string }[];
  payouts: { id: string; amountMinor: number; status: string; reference: string | null; createdAt: string; paidAt: string | null }[];
}

export interface ViewAsResponse {
  token: string;
  expiresAt: string;
  product: string;
  webUrl: string;
  sessionId: string;
}

// Users

export interface UserRow {
  id: string;
  name: string;
  email: string;
  createdAt: string;
  lastLoginAt: string | null;
  businesses: number;
}

export interface UserDetailDto {
  id: string;
  name: string;
  email: string;
  phone: string | null;
  emailConfirmed: boolean;
  createdAt: string;
  lastLoginAt: string | null;
  lockedOut: boolean;
  lockoutEnd: string | null;
  adminRole: PlatformRole | null;
  memberships: { tenantId: string; name: string; product: string; role: string; status: string; businessStatus: string }[];
  activity: { courses: number; stays: number; enquiries: number; viewings: number; savedSearches: number };
}

// Money

export interface PaymentRow {
  id: string;
  kind: "Subscription" | "Course" | "Stay" | "Boost";
  product: string;
  businessId: string;
  businessName: string;
  /** What was charged (or asked for, while unpaid). */
  amountMinor: number;
  refundedMinor: number;
  /** The one "collected" rule for every source: money actually received, less refunds. */
  collectedMinor: number;
  currency: string;
  status: string;
  reference: string | null;
  createdAt: string;
  paidAt: string | null;
  /** Who took the payment: a plan payment's own provider; course sales, stays and boosts are always Paystack. */
  provider: "paystack" | "opay" | (string & {});
  /** The provider gave no clear answer to a refund; the re-check keeps asking it (Finance is emailed if it never confirms). */
  refundPending: boolean;
}

/** Feature flags (GET /api/platform/flags; Wave 4). */
export type FlagState = "Off" | "All" | "Percentage" | "Named";

export interface FeatureFlagDto {
  key: string;
  description: string;
  state: FlagState;
  /** 0-100, used when state is Percentage. */
  percentage: number;
  /** Used when state is Named. */
  businesses: { id: string; name: string; product: string }[];
  createdAt: string;
  updatedAt: string;
  updatedByName: string | null;
}

export interface SaveFeatureFlagRequest {
  key?: string;
  description: string;
  state: FlagState;
  percentage?: number;
  businessIds?: string[];
}

/** Feature switches (GET /api/platform/features): every feature of every app, with who has it. */
export type FeatureRuleMode = "Default" | "Off" | "On" | "Plans";
export type FeatureState = "On" | "Off" | "Upgrade";

export interface FeatureBusinessRef {
  id: string;
  name: string;
  product: string;
}

export interface FeatureUserRef {
  id: string;
  name: string;
  email: string;
}

export interface FeaturePlanRef {
  id: string;
  product: string;
  code: string;
  name: string;
}

export interface FeatureAdminDto {
  key: string;
  /** A product key, or "platform" for features of every app. */
  product: string;
  name: string;
  description: string;
  routes: string[];
  pages: string[];
  /** The on/off plan limit that includes it in a plan (Default rule). */
  gateKey: string | null;
  /** A numeric plan limit that still applies when it is on. */
  countKey: string | null;
  core: boolean;
  mode: FeatureRuleMode;
  plans: FeaturePlanRef[];
  businessesOn: FeatureBusinessRef[];
  businessesOff: FeatureBusinessRef[];
  usersOn: FeatureUserRef[];
  usersOff: FeatureUserRef[];
  note: string | null;
  updatedAt: string | null;
  updatedByName: string | null;
}

export interface SaveFeatureRuleRequest {
  mode: FeatureRuleMode;
  planIds: string[];
  businessesOn: string[];
  businessesOff: string[];
  usersOn: string[];
  usersOff: string[];
  note: string | null;
}

export interface EffectiveFeaturesDto {
  business: FeatureBusinessRef;
  user: FeatureUserRef | null;
  plan: FeaturePlanRef;
  members: { userId: string; name: string; email: string; role: string }[];
  features: { key: string; product: string; name: string; state: FeatureState; reason: string; explanation: string }[];
}

export type LimitKind = "Switch" | "Count" | "Number";

export interface LimitDef {
  key: string;
  label: string;
  kind: LimitKind;
  unit: string | null;
  description: string;
  allowsUnlimited: boolean;
}

/** GET /api/platform/features/catalogue: per product, every plan limit key and every feature. */
export interface CatalogueProductDto {
  product: string;
  limits: LimitDef[];
  features: { key: string; name: string; description: string; gateKey: string | null; countKey: string | null; core: boolean; mode: FeatureRuleMode }[];
}

/** POST /api/platform/payments/{id}/refund: what happened to the payment and the plan. */
export interface PlanRefundResult {
  paymentId: string;
  status: string;
  amountMinor: number;
  refundedMinor: number;
  currency: string;
  refundPending: boolean;
  /** failed: the refund went through but the plan change did not save; Finance was emailed to change the plan by hand. */
  planOutcome: "ended" | "shortened" | "unchanged" | "failed";
  planEndsAt: string | null;
}

/** Processing: Finance approved it and Paystack is sending it. Failed: the Paystack transfer failed or was reversed (money back to available). */
export type PayoutStatus = "Requested" | "Processing" | "Paid" | "Failed" | "Rejected";

export interface PayoutRow {
  id: string;
  amountMinor: number;
  status: PayoutStatus;
  bankName: string | null;
  accountNumber: string | null;
  accountName: string | null;
  reference: string | null;
  requestedAt: string;
  paidAt: string | null;
  note: string | null;
  product: string;
  businessName: string;
  currency: string;
  academyName?: string | null;
  /** The current Paystack transfer attempt's reference. */
  transferReference?: string | null;
  /** Paystack's word on the transfer: pending, otp, success, failed, reversed... */
  transferStatus?: string | null;
  failureReason?: string | null;
  transferAttempts?: number;
  /** The bank confirmed the account name (needed for an automatic transfer). */
  accountVerified?: boolean;
}

/** How payouts work right now (config switches on the API). */
export interface PayoutSettings {
  automaticTransfers: boolean;
  directSettlement: boolean;
  canVerify: boolean;
}

export interface PlanDto {
  id: string;
  product: string;
  code: string;
  name: string;
  priceMinor: number;
  currency: string;
  interval: string;
  limits: Record<string, number>;
  features: string[];
  isDefault: boolean;
  isHidden: boolean;
  sortOrder: number;
  /** Running paid subscriptions; comps are counted apart. */
  activeSubscribers: number;
  compSubscribers: number;
}

export interface SavePlanRequest {
  product: string;
  code: string;
  name: string;
  priceMinor: number;
  isHidden: boolean;
  sortOrder: number;
  limits: Record<string, number>;
  features: string[];
}

// Admins

export interface AdminRow {
  id: string;
  userId: string;
  name: string;
  email: string;
  role: PlatformRole;
  addedAt: string;
  addedByName: string | null;
  /** Signs in with an authenticator app. */
  authenticatorEnabled: boolean;
}

// Moderation: courses

export interface CourseReviewItem {
  courseId: string;
  title: string;
  academyName: string;
  submittedAt: string | null;
  lessonsCount: number;
  priceMinor: number;
  courseUrl: string | null;
}

export interface CategoryDto {
  id: string;
  name: string;
  slug: string;
  parentId: string | null;
}

// Moderation: property

export interface ModerationItemDto {
  listingId: string;
  title: string;
  status: string;
  note: string | null;
  agencyName: string;
  agencySlug: string;
  agencyVerified: boolean;
  hostCancellations: number;
  openReports: number;
  coverUrl: string | null;
  /** Every ready photo URL, in listing order. */
  photos: string[];
  /** The listing's public page; it only resolves once the listing is live. */
  publicUrl: string;
  priceMinor: number;
  pricePeriod: string;
  areaName: string | null;
  duplicates: { myPhotoUrl: string; theirPhotoUrl: string; theirListingId: string; theirListingTitle: string; theirAgency: string }[];
  submittedAt: string | null;
}

/** A developer project page waiting for a moderator (unverified agency) or hidden. */
export interface ProjectModerationItemDto {
  projectId: string;
  name: string;
  status: string;
  note: string | null;
  agencyName: string;
  agencySlug: string;
  agencyVerified: boolean;
  areaName: string;
  description: string;
  stage: string;
  houseTypeCount: number;
  fromPriceMinor: number | null;
  currency: string;
  brochureUrl: string | null;
  /** Every ready progress photo URL, in gallery order. */
  photos: string[];
  submittedAt: string;
  /** The project's public page; it only resolves once the project is live. */
  publicUrl: string;
}

export interface VerificationDocument {
  index: number;
  label: string;
  fileName: string;
  contentType: string;
}

export type VerificationStatus = "Pending" | "Approved" | "Rejected";

export interface AdminVerificationDto {
  id: string;
  tenantId: string;
  agencyName: string;
  agencySlug: string;
  kind: string;
  status: VerificationStatus;
  licenceNo: string | null;
  note: string | null;
  submittedByName: string;
  submittedByEmail: string;
  documents: VerificationDocument[];
  createdAt: string;
}

export interface ReportRow {
  id: string;
  listingId: string;
  listingTitle: string;
  listingStatus: string;
  agencyName: string;
  reason: string;
  details: string | null;
  status: string;
  createdAt: string;
}

export interface HiddenReviewRow {
  id: string;
  agentName: string;
  agentSlug: string;
  userName: string;
  rating: number;
  comment: string | null;
  reportCount: number;
  status: string;
  createdAt: string;
}

export type LocationKind = "State" | "City" | "Area";

export interface AdminLocationDto {
  id: string;
  parentId: string | null;
  kind: LocationKind;
  name: string;
  slug: string;
  lat: number | null;
  lng: number | null;
  position: number;
}

// Payment settings and bank transfers for plans

export type PlanProvider = "paystack" | "opay";

/** GET/PUT /api/platform/payment-settings. Provider keys stay in server config; `providers` says which are set. */
export interface PaymentSettingsDto {
  onlinePaymentsEnabled: boolean;
  planProvider: PlanProvider;
  bankName: string | null;
  bankAccountNumber: string | null;
  bankAccountName: string | null;
  providers: { paystack: boolean; opay: boolean };
  updatedAt: string | null;
  updatedByName: string | null;
}

export interface SavePaymentSettingsRequest {
  onlinePaymentsEnabled: boolean;
  planProvider: PlanProvider;
  bankName: string;
  bankAccountNumber: string;
  bankAccountName: string;
}

/** GET/PUT /api/platform/settings/bot-protection: Cloudflare Turnstile. The secret key is write-only and never returned. */
export interface BotProtectionSettingsDto {
  enabled: boolean;
  siteKey: string | null;
  secretConfigured: boolean;
  updatedAt: string | null;
  updatedByName: string | null;
}

/** `secretKey` null or empty keeps the stored secret. */
export interface SaveBotProtectionSettingsRequest {
  enabled: boolean;
  siteKey: string | null;
  secretKey: string | null;
}

export type TransferStatus = "Pending" | "Succeeded" | "Failed" | "Abandoned";

/** A business's "I've sent the transfer" for a plan (GET /api/platform/transfers). */
export interface TransferClaimRow {
  id: string;
  reference: string;
  status: TransferStatus;
  businessId: string;
  businessName: string;
  product: string;
  planCode: string;
  planName: string;
  amountMinor: number;
  currency: string;
  claimedByName: string | null;
  /** Masked unless the admin may see contact details. */
  claimedByEmail: string | null;
  createdAt: string;
  decidedAt: string | null;
  rejectReason: string | null;
}

/** One kind of error seen in production (GET /api/platform/errors): an API crash or a web app crash report, counted by kind. */
export interface ErrorEventDto {
  id: string;
  /** "api", or "web:{app}" for a browser crash. */
  source: string;
  /** The exception type, or "client" for a browser crash. */
  kind: string;
  message: string;
  path: string | null;
  stack: string | null;
  count: number;
  firstSeenAt: string;
  lastSeenAt: string;
  resolvedAt: string | null;
}

// ---------- Wave 4 (4d): PropertyLink partners, banner ads and guides ----------

export type PartnerCategory = "Mortgage" | "Movers" | "Interior";
export interface PartnerDto {
  id: string;
  name: string;
  categories: PartnerCategory[];
  contactEmail: string;
  website: string | null;
  description: string | null;
  active: boolean;
  leadCount: number;
  lastLeadAt: string | null;
  createdAt: string;
}

export type BannerStatus = "Pending" | "Expired" | "InReview" | "Approved" | "Rejected" | "Cancelled";
/** A banner booking in the moderation queue (GET /api/admin/property/banners). */
export interface AdminBannerDto {
  id: string;
  businessName: string;
  slotCode: string;
  slotName: string;
  width: number;
  height: number;
  cityName: string | null;
  startsOn: string;
  endsOn: string;
  weeks: number;
  imageUrl: string;
  linkUrl: string;
  altText: string;
  amountMinor: number;
  currency: string;
  status: BannerStatus;
  moderationNote: string | null;
  paidAt: string | null;
  refundMinor: number;
  refundPending: boolean;
  impressions: number;
  clicks: number;
  createdAt: string;
  /** Goes up with every change the agency makes; a decision sends the version reviewed. */
  creativeVersion: number;
}

export type ArticleStatus = "Draft" | "Published";
export interface ArticleSummaryDto {
  id: string;
  title: string;
  slug: string;
  status: ArticleStatus;
  tags: string[];
  publishedAt: string | null;
  updatedAt: string | null;
  createdAt: string;
}
export interface AdminArticleDto extends ArticleSummaryDto {
  summary: string;
  body: string;
  coverImageId: string | null;
  coverUrl: string | null;
  areaSlugs: string[];
  authorName: string;
  publicUrl: string;
}
export interface ArticleImageDto {
  id: string;
  status: "Processing" | "Ready" | "Failed";
  url: string | null;
  cardUrl: string | null;
  width: number;
  height: number;
  error: string | null;
}
export interface GuideListingCard {
  id: string;
  title: string;
  agencyName: string;
  priceMinor: number;
  currency: string;
  areaName: string;
  coverUrl: string | null;
}
export type GuideBlock =
  | { type: "html"; html: string }
  | { type: "listing"; listing: GuideListingCard }
  | { type: "area"; area: { name: string; slug: string }; listings: GuideListingCard[] };
