# API contract — Platform admin panel (admin-web)

Same API and conventions as the products: camelCase JSON, string enums, money in minor units (kobo), ProblemDetails
(`detail` is a sentence to show; `errors` keyed by camelCase field), dates ISO 8601. Admin web app: `admin-web`,
`http://localhost:4300` (`App:ProductWebUrls.admin`).

## Roles

`PlatformRole`: `SuperAdmin`, `Moderator`, `Finance`, `Support`. SuperAdmin can do everything. Every route below lists the roles
that can use it; others get **403** whose `detail` names the role needed, e.g. "You need the Finance role for this." or "You need the
Super admin role for this." (`code: "forbidden"`). Business routes say the same, e.g. "You need the Owner or Admin role for this."
Roles are read from the database on every
request, so a role change applies at once. A removed admin's sessions end, so their next request gets 401.

Customers' contact details (emails, phone numbers, and searching by them) are for Support and SuperAdmin only. Moderator and Finance
see names and roles; where an address identifies a row (health page) they see it masked as `a…@example.com`.

## Sign-in (no token needed; rate limited)

| Method | Path | Body | Returns |
|---|---|---|---|
| POST | `/api/platform/auth/login` | `{ email, password }` | `{ challengeId, method }`. `method: "email"`: a 6-digit code was emailed (template "admin.code"). `method: "authenticator"`: the admin has an authenticator app set up, nothing is emailed; answer with the app's code or a recovery code. Any failure (wrong password, not an admin, locked) is **400** with the same `detail`. Too many emailed codes: 400 "Too many codes requested…" |
| POST | `/api/platform/auth/verify` | `{ challengeId, code }` | `AuthResponse { accessToken, refreshToken: "", expiresAt, user: { id, fullName, email, isPlatformAdmin, platformRole }, tenant: null }`. Wrong/expired code: 400; 5 wrong tries burn the challenge; 20 wrong codes in 24 hours stop code sign-in for the address (emailed and authenticator codes count together). An emailed challenge is refused once the admin has set up an authenticator app. |
| POST | `/api/platform/auth/logout` (admin token) | | 204. Ends this session on the server; the token gets 401 from then on. |

**Lockout.** The console keeps its own count of failed sign-ins, separate from the customer apps' lockout: 5 wrong passwords lock
console sign-in for 10 minutes (still the same 400). Failed customer sign-ins with an admin's email don't lock them out of the
console, and failed console sign-ins don't lock their customer account. A successful sign-in resets the count.

The token lasts **8 hours** and cannot be refreshed: when it expires (or any call returns 401), show the sign-in screen.
Customer-app tokens are refused on `/api/platform/*` (403), even for admins. In development the code is printed in the API console log.
"Forgot password?" on the sign-in screen uses the shared password routes with `product: "admin"` (see [Passwords](#passwords-every-product-and-the-console)).

### Sessions

Admin-panel tokens and support-view tokens are backed by a server-side session (table `auth_sessions`, keyed by the token's `jti`).
Every request with one of these tokens checks that its session is still open. Once it has ended, the request gets **401** with
`detail` "Your session has ended. Sign in again." and `code: "session_ended"`, even though the token hasn't expired.

A session ends when:
- the admin signs out (`POST /api/platform/auth/logout`);
- support ends a view (`POST /api/support-view/end` or `POST /api/platform/view-as/{sessionId}/end`);
- support uses "Sign out everywhere" on the user, or the user resets or changes their password (all of that user's admin-panel sessions);
- a super admin removes the admin (all of their admin-panel sessions);
- it reaches its expiry (8 hours for the console, 30 minutes for a support view).

Customer-app access tokens are not session-backed: they keep working for up to 15 minutes after sign-out everywhere or a password
reset. Their refresh tokens are revoked at once.

### Current admin
`GET /api/platform/me` (any role) → `{ id, fullName, email, platformRole, sessionExpiresAt, authenticatorEnabled, mustSetUpAuthenticator }`.
The role is read from the database, so call this on load and every few minutes and rebuild the menus from it. 403 once the admin has
been removed. `mustSetUpAuthenticator`: see below.

### Authenticator app (two-step sign-in)

Any admin can sign in with a code from an authenticator app (Google Authenticator, Microsoft Authenticator, 1Password…) instead of an
emailed one. RFC 6238: SHA-1, 6 digits, 30-second steps; a code one step either side of now is accepted, and each step's code works
once (the last used step is stored). The secret is stored encrypted (`ISecretProtector`), is returned only by `setup`, and never goes
into the audit log or a log line. Recovery codes are stored as keyed hashes.

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/account/authenticator` | | `{ enabled, enabledAt, recoveryCodesLeft, required }` |
| POST | `/api/platform/account/authenticator/setup` | | `{ secret, otpauthUri, qrSvg }` (shown once; issuer "LinkSuite Admin", account = the admin's email; the QR code is an SVG drawn by the API). Starting again before confirming replaces the secret. 409 when already on. |
| POST | `/api/platform/account/authenticator/confirm` | `{ code }` | `{ recoveryCodes: string[10] }` (shown once, like `abcde-23456`). 400 on `code` when wrong. Audited `admin.totp_enabled`. |
| POST | `/api/platform/account/authenticator/recovery-codes` | `{ code }` | new `{ recoveryCodes }`; the old ones stop working. Needs the app's current code (not a recovery code). Audited `admin.totp_recovery_regenerated`. |
| POST | `/api/platform/account/authenticator/disable` | `{ code }` | 204. Needs the app's current code. 409 while every admin must have one. Audited `admin.totp_disabled`. |
| GET | `/api/platform/settings/admin-sign-in` (SuperAdmin) | | `{ requireAuthenticator, updatedAt, updatedByName }` |
| PUT | `/api/platform/settings/admin-sign-in` (SuperAdmin) | `{ requireAuthenticator }` | the same shape. Switching on is 409 unless the super admin has their own app set up. Audited `admin.require_totp`. |
| POST | `/api/platform/admins/{id}/reset-authenticator` (SuperAdmin) | | 204. Removes another admin's app and recovery codes (a lost phone); they are emailed (template "admin.totp_reset") and sign in with an emailed code again. 400 for your own (turn it off instead), 404 unknown admin, 409 when they have none, or (while required) when no other super admin would still have one. Audited `admin.totp_reset`. |

The code-checking routes (`confirm`, `recovery-codes`, `disable`) are also held to the one-time-code rate limit per IP. A recovery
code used at sign-in is spent and audited as `admin.totp_recovery_used`.

**Requiring it.** While `requireAuthenticator` is on, an admin without an app still signs in (password and emailed code), but every
admin route answers **403** `code: "authenticator_required"` except `/api/platform/me` (`mustSetUpAuthenticator: true`), the
`/api/platform/account/authenticator` routes and sign-out. The console shows only set-up until it's done.

## Passwords (every product and the console)

No token needed, except for `change`. Rate limited like sign-in.

| Method | Path | Body | Returns |
|---|---|---|---|
| POST | `/api/auth/password/forgot` | `{ email, product? }` | 204 whether or not the account exists. Emails a reset link (template "password.reset") when it does. 400 on `email` "Enter your email address." when it's missing. |
| POST | `/api/auth/password/reset` | `{ email, token, newPassword }` | 204. 400 on `email` when missing; 400 on `token` "This reset link is invalid or has expired. Ask for a new one." (also when missing); 400 on `newPassword` "Enter a new password." when missing, or when it breaks the password rules (10 characters minimum, not a common password). |
| POST | `/api/auth/password/change` (any signed-in token) | `{ currentPassword, newPassword, refreshToken? }` | 204. 400 on `currentPassword` "Enter your current password." when missing, or "Your current password is wrong."; 400 on `newPassword` as above. |

- **Link.** `{web}/reset-password#email=…&token=…`. The token is in the URL fragment, so it never reaches a server or its logs. The
  reset page reads both values from `location.hash` and posts them to `/reset`.
- **Which app.** `product` is a product key or `"admin"` (the console). Without it, the link goes to the app of the user's first
  business; a user with no business (a learner or seeker) gets the default web app.
- **Limits.** The token is valid for 10 minutes and works once. At most 3 reset emails per address per hour; extra requests still return
  204 and send nothing.
- **Reset.** Sets the password, clears any lockout, revokes every refresh token, ends every admin-panel session, writes audit
  `user.password_reset` and emails "your password was changed" (template "password.changed").
- **Change.** Same effects (audit `user.password_change`), except that the refresh token sent in the body is kept, so the app that
  made the change stays signed in. Admin-panel sessions all end, including the current one if the change was made from the console.
- **A reset confirms the email** (final fix pass B). The link proves the mailbox, so a never-confirmed account becomes confirmed
  (`EmailConfirmedAt` = now). Every earlier refresh token is revoked as above, the security stamp is rotated, and the patient portal
  refuses access tokens issued before the confirmation. A later code sign-in keeps the reset password.

## Sign-up confirmation (every product; final fix pass B)

Every password sign-up, business or customer, is confirmed with the 6-digit emailed code before the account can be used. The code is the
same one the code sign-in uses (template "otp", 10 minutes, 5 tries, at most 3 codes per address per 10 minutes).

| Method | Path | Body | Returns |
|---|---|---|---|
| POST | `/api/auth/signup` | as before | **`{ confirmationRequired: true, email }`** and emails a code; no tokens. The business is created now. A **confirmed** account adding a product with its password still gets `AuthResponse` straight away. |
| POST | `/api/auth/signup/confirm` | `{ email, code, password, product? }` | `AuthResponse` for the business of `product`. Rate limited as `otp`. |
| POST | `/api/auth/{learner\|parent\|patient\|seeker}/signup` | `{ fullName, email, password }` | **`{ confirmationRequired: true, email }`** and emails a code; no tokens. |
| POST | `/api/auth/{learner\|parent\|patient\|seeker}/signup/confirm` | `{ email, code, password }` | `AuthResponse` (tenant null). Rate limited as `otp`. |
| POST | `/api/auth/otp/request` | `{ email }` | 204. "Send a new code" on the code step uses this. |

- **Before the code.** A new sign-up's account has no password. Password login (`/api/auth/login` and every customer `/login`) answers
  **403** `code: "email_unconfirmed"`, "Confirm your email first. Enter the 6-digit code we emailed you, or ask for a new one.". The
  login page then asks for a code (`/otp/request`) and posts it to the matching `/signup/confirm` with the password the user typed.
- **Confirm.** `password` is checked against the password rules before the code is used (400 on `password`; the code still works). A
  wrong or expired code is 400 "That code is wrong or has expired. Request a new one.". On a never-confirmed account the code proves the
  mailbox: the account's password becomes this `password`, the email is confirmed (`EmailConfirmedAt`), the security stamp is rotated and
  every refresh token is revoked. On a confirmed account the password is never changed; the code just signs in.
- **A second sign-up on an unconfirmed address** (someone else's, or the same person's retry) gets the same answer and a new code goes to
  the mailbox. Nobody can use the account without that code, and whoever enters it sets the password. A business sign-up adds its business
  to the account unless the account already has one for that product. On an account from before codes at sign-up (it has a password) it
  adds one only when the password matches. Customer sign-up on a **confirmed** address: 400 on `email` "You already have an account with
  this email. Log in instead.".
- **Confirmed passwords are kept.** A code sign-in (`/api/auth/otp/verify`, `/api/auth/{parent|patient}/otp/verify`) never removes the
  password of a confirmed account.
- **Accounts from before this change** that were never confirmed (they have a password) keep password login. Their first code sign-in
  still takes the account over (Task 15 R1/R3): the password is removed, the stamp rotated, and every refresh token revoked. A reset, a
  `/signup/confirm` or a team invite confirms them instead, keeping the password set there.
- **Team invites.** `POST /api/auth/invites/{token}/accept` confirms the email (the link was emailed). A confirmed account proves its
  password as before. An address with an unconfirmed account takes the invitee's `password` and `fullName`, and its earlier sessions
  end. `GET /api/public/invites/{token}` reports `hasAccount: false` for an unfinished sign-up, so the page asks for a name and password.

## Everything else (`Authorization: Bearer <admin token>`)

### Overview (any role)
`GET /api/platform/overview` →
```ts
{ products: [{ product, businesses, newThisMonth, paying, suspended }],   // product keys: whatsapp-orders, invoices, bookings, courses, property, school, care
  mrrMinor,                                                                 // NGN monthly recurring revenue (the reporting currency)
  mrrByCurrency: [{ currency, monthlyMinor }],                              // every currency, sorted by code
  fees: { courseFeesMinor, shortLetCommissionMinor, boostsMinor, totalMinor },   // this calendar month
  queues: { listings, courses, verifications, reports, reviews, payouts, payoutsMinor },
  failedEmails24h, jobs: JobRunDto[] }
```
MRR counts active, paid (not comped) subscriptions at the price frozen on each subscription when it was paid, not today's list price
(yearly plans count as price / 12). Currencies are never added together. Comps are left out of MRR and of `paying`.

### Health (any role)
`GET /api/platform/health` → `{ jobs: [{ name, lastStartedAt, lastSucceededAt, lastError }], outbox: { pending, sent, failed },
failures: [{ id, templateKey, recipient, error, attempts, createdAt }] }` (latest 50 failed emails). Job names: email, invoices, bookings,
property, photos, videos, school, care (CareLink: reminders, bed-day charges, missed doses, no-shows, payment rechecks, every minute). A job is healthy when `lastSucceededAt` is recent (email/photos/videos: minutes; others: within 20 minutes).
`recipient` is the full address for Support and SuperAdmin only; other roles get it masked (`ada@example.com` → `a…@example.com`).

### Businesses (Support, Finance; actions as noted)
| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/businesses?q=&product=&status=Active\|Suspended\|Closed&plan=&page=&pageSize=` | | `Paged<{ id, name, slug, product, status, planName, ownerEmail, createdAt }>`; `q` matches name, slug and owner name, plus owner email and phone for Support and SuperAdmin; `plan` is a plan code ("free" includes no subscription). `ownerEmail` is null for other roles. |
| GET | `/api/platform/businesses/{id}` | | `BusinessDetailDto` |
| POST | `/api/platform/businesses/{id}/suspend` (Support) | `{ reason }` (10-300 chars) | 204; 409 if already suspended (or closed). See [Suspension](#suspension). |
| POST | `/api/platform/businesses/{id}/reactivate` (Support) | `{ reason }` | 204; 409 if already active (or closed) |
| POST | `/api/platform/businesses/{id}/view-as` (Support) | `{ reason }` | `{ token, expiresAt, product, webUrl, sessionId }` — open `webUrl` in a new tab (it is the product app's `/support#token=…`). Read only, 30 minutes at most. |
| POST | `/api/platform/view-as/{sessionId}/end` (Support) | | 204. Ends that support view early; its token gets 401 from the next request. 204 also when it had already ended. |
| POST | `/api/platform/businesses/{id}/comp` (Finance) | `{ planCode, until, reason }` | 204; gives the plan free until `until` (must be future) |

```ts
BusinessDetailDto { id, name, slug, product, status, country, currency, createdAt, planName,
  subscription: { id, planCode, planName, priceMinor, status, currentPeriodStart, currentPeriodEnd, provider /* paystack | comp */ } | null,
  usage: [{ key, label, used, limit /* -1 unlimited */ }],
  members: [{ userId, name, email /* null unless Support or SuperAdmin */, role, status, lastLoginAt }],
  webUrl, recentAudit: AuditRowDto[] /* 20 */,
  payments: [{ id, amountMinor, currency, status, reference, createdAt }], payouts: [{ id, amountMinor, status, reference, createdAt, paidAt }] }
```
`subscription.priceMinor` is the plan's current list price. `usage` limits come from the subscription's snapshot (see [Plans](#plans)).

### Suspension

- **Status check.** Every request with a business token reads the business's status from the database (no cache), so every
  server refuses a suspended or closed business at once: **403** "This business is suspended. Contact support." (`code: "suspended"`).
  Support-view tokens are exempt, so support can look at a suspended business.
- **Sign-in.** Suspending changes the status and revokes the business's refresh tokens in one database transaction. Sign-in to a
  suspended business is refused with the same 403 message.
- **Team.** Invitations can't be created (the token is refused as above) or accepted (403, same message). The invite preview still loads.
- **Public pages** of every product are hidden (404).
- **Bookings.** A staff member's calendar feed (`/api/public/staff-calendar/{feedToken}.ics`) returns 404. A customer can still open
  their manage-booking page, but cancel, reschedule and deposit payment return **409** "{Business} is currently unavailable. Contact them directly."
- **Other products.** Storefront orders and invoice/quote payments are refused because their public pages are hidden. Learners keep
  access to courses they bought.
- **SchoolLink.** Staff are blocked like every other business (403 "This business is suspended. Contact support."). The school's
  public sign-in page is hidden (404). Parent and student portal routes that reach that school return **403** "This school's portal is unavailable."
  Reminders, broadcasts and stranded-payment checks skip suspended schools.
- **CareLink.** Staff are blocked like every other business. Patient portal routes that reach that clinic return **403** "This clinic's
  portal is unavailable." (after the link check, so an unlinked patient is still 404); the clinic drops out of the portal's patient
  list, and a portal invite for it can't be previewed or accepted (403). The care job (reminders, no-shows, missed doses, bed charges,
  low deposits, stranded payments) skips suspended clinics. A Paystack webhook for a suspended clinic is still applied (the money was taken).
- The owner is emailed the reason when the business is suspended or reactivated.

### Users (Support)
| Method | Path | Returns |
|---|---|---|
| GET | `/api/platform/users?q=` (≥ 2 chars; email, name or phone) | `[{ id, name, email, createdAt, lastLoginAt, businesses }]` (max 50) |
| GET | `/api/platform/users/{id}` | `{ id, name, email, phone, emailConfirmed, createdAt, lastLoginAt, lockedOut, lockoutEnd, adminRole, memberships: [{ tenantId, name, product, role, status, businessStatus }], activity: { courses, stays, enquiries, viewings, savedSearches } }` |
| POST | `/api/platform/users/{id}/unlock` | 204 |
| POST | `/api/platform/users/{id}/send-login-code` | 204 — emails a one-time sign-in code |
| POST | `/api/platform/users/{id}/send-password-reset` | 204 — emails a password reset link to the app of the user's first business (default web app if none); same rules as `/api/auth/password/forgot`, including the 3-per-hour limit |
| POST | `/api/platform/users/{id}/sign-out-everywhere` | 204 — revokes every refresh token and ends every admin-panel session of the user |

Users routes are Support only, so they show emails and phones and search by them.

### Customer content (Support; Wave 4)

Support (and super admins) fix a business's public content when the business asks. Every save needs `reason` (10 to 300 characters;
400 `reason` otherwise), is audited with the before and after (`content.listing_edit`, `content.store_edit`, `content.product_edit`,
the reason in the after), and the owner is emailed `content.edited_by_support` (what changed, the admin's name, the reason, a link);
OrderLink owners also get it in the app. Prices, stock, options and payments are never part of these requests (extra fields are ignored).
Parts left out of a request don't change; a save that changes nothing records and sends nothing. Admin console: business page, Edit content.

| Method | Path | Body | Response |
|---|---|---|---|
| GET | `/api/platform/content/businesses/{id}/listings` | | `[{ id, title, status, photos }]` of a PropertyLink business (404 for another product) |
| GET | `/api/platform/content/listings/{id}` | | `{ id, tenantId, businessName, title, description, status, photos: [{ id, thumbUrl, position, hidden, status }] }` |
| PUT | `/api/platform/content/listings/{id}` | `{ title?, description?, photoOrder?, hiddenPhotoIds?, reason }` | The listing as above. `title` 1–120, `description` up to 5,000; `photoOrder` lists every photo once (400 otherwise); `hiddenPhotoIds` is the full set of photos kept off the public listing (search cards, the listing page, stay covers); the agency's studio still shows them, marked `hidden`. |
| GET | `/api/platform/content/stores/{tenantId}` | | `{ tenantId, businessName, name, description, logoUrl, coverUrl, products: [{ id, name, description, images: [{ id, url, position }] }] }` of an OrderLink business |
| PUT | `/api/platform/content/stores/{tenantId}` | `{ name?, description?, removeLogo?, removeCover?, reason }` | The store as above. `name` 1–80, `description` up to 500 (blank clears). |
| PUT | `/api/platform/content/products/{id}` | `{ name?, description?, imageOrder?, reason }` | `{ id, name, description, images }`. `imageOrder` lists the images to keep, in order; one left out is removed from the product. |

### Money (Finance)
| Method | Path | Returns |
|---|---|---|
| GET | `/api/platform/payments?product=&status=&from=&to=&page=&pageSize=` | `Paged<{ id, kind: Subscription\|Course\|Stay\|Boost, product, businessId, businessName, amountMinor, refundedMinor, collectedMinor, currency, status, reference, createdAt, paidAt, provider: paystack\|opay\|transfer, refundPending }>` |
| GET | `/api/platform/payments.csv?product=&status=&from=&to=` | CSV file (fetch with the token, save as a blob) |
| POST | `/api/platform/payments/{id}/refund` `{ amountMinor?, reason, plan: end\|prorate, note? }` | `{ paymentId, status, amountMinor, refundedMinor, currency, refundPending, planOutcome: ended\|shortened\|unchanged\|failed, planEndsAt }` (Wave 4 plan refunds, below) |

Payments come from one SQL `UNION ALL` of four sources: course orders (amount > 0), paid stays, paid boosts and subscription payments
(every status). Filters, newest-first ordering, the total count and paging all run in the database, so the list and the CSV are
complete; there is no per-source cap. `pageSize` is 1-100 (default 50); `status` matches case-insensitively; `from`/`to` filter on
`createdAt`. The CSV has columns `date,kind,product,business,amount,refunded,collected,currency,status,reference` and covers the whole filtered range.
Every text cell is quoted, and a cell starting with `=`, `+`, `-`, `@`, tab or carriage return gets a leading `'`, so a spreadsheet
opens it as text rather than running it as a formula. `provider` is the provider that took the payment (`paystack`, `opay`, or `transfer` for a plan bank transfer an admin confirms), for
plan payments, course sales, stays and boosts alike (rows from before Wave 3 are `paystack`). A subscription payment's `status` can also be `Abandoned` (never confirmed within 24 hours).

#### Plan refunds (Finance; Wave 4)

A `Subscription` row with status `Succeeded` can be refunded **once**, in full (`amountMinor` omitted) or in part (1 kobo up to the
payment), with a `reason` of 10-300 characters (emailed to the owner). Paystack and OPay payments go back through the provider that
took them (Paystack's refund API, OPay's refund API with refund reference `{reference}_rf`, `_rf2`... per attempt). A **bank-transfer**
payment (`provider: transfer`) calls no provider: Finance sends the money back from the company account and records it with a `note`
of 10-300 characters (how and when; 400 `note` without it).

- **Once only.** The payment is claimed with a conditional update (`Succeeded` → `Refunded`, attempt counted) before the provider is
  called, so a double click or two admins refund once (the other gets 409). 409 too for a payment that isn't `Succeeded`; 404 for an
  unknown id or a payment that isn't a plan payment.
- **Money safety.** A definite refusal from the provider (or a provider not set up on this server) answers 503 and puts the payment back
  to `Succeeded` (nothing else changes; a retry is a new attempt). No clear answer (timeout, 5xx) keeps it `Refunded` with
  `refundPending: true`: the sales re-check (`SalesPaymentJobs`) asks the provider about the refund every 10 minutes until it confirms,
  and emails Finance `refund.unconfirmed` (kind "Plan payment") once if it reports the refund failed or hasn't confirmed it within a day.
  A refund is never reported as done without the provider taking it.
- **The plan.** `plan: end` ends the paid subscription this payment bought now (`Cancelled`, the business is on the free plan).
  `plan: prorate` keeps it until its end, shortened by the refunded share of one billing interval (a third of a monthly payment refunded
  takes a third of a month off the end); a period that would end in the past ends now. When this payment paid the current period, the
  subscription's price snapshot becomes what was kept (payment less refund), so MRR counts it. `unchanged` when that plan had already
  ended or changed. The "plan ends soon" emails follow the new date.
- **"Plan ends soon" emails** (`plan.ending`, 7 days and 1 day before) are about paid time only: a period counts as paid by its price
  snapshot (what was paid), not the plan's price today, and a comp never does. A comp (dated or open-ended) running on past the paid end
  no longer hides the reminder; the email names it as the plan the business falls back to.
- **Plan step failed.** If the plan change (or saving it) fails after the provider took the refund, the refund still stands: the answer is
  200 with `planOutcome: "failed"` (not a 500), the plan is left as it was, `plan.refund` is still audited (outcome `failed`), the owner
  isn't emailed, and Finance (and super admins) get `plan.refund_plan_failed` with the business, payment reference, provider, amount and
  the plan change that was meant, to make by hand.
- **Records.** The payment keeps `refundedMinor`, `refundedAt`, `refundedByUserId`, `refundReason`, `refundNote`; the payments list shows
  `refundedMinor` and `collectedMinor` = amount − refunded (a partial refund still collects the rest). Audit `plan.refund` (before/after:
  status, period end, amount, reason, note, plan choice, pending). The business's owner gets `plan.refunded` (amount, reason, and whether
  the plan ended or its new end date).

#### Payment provider (Paystack or OPay): plans, course sales, stays and boosts

Config: `Billing:PlanProvider` (`paystack` by default, or `opay`; env `BILLING_PROVIDER`), and `Opay:MerchantId`, `Opay:PublicKey`,
`Opay:SecretKey`, `Opay:BaseUrl` (sandbox `https://sandboxapi.opaycheckout.com` by default; live `https://api.opaycheckout.com`,
**required in production**; env `OPAY_MERCHANT_ID`, `OPAY_PUBLIC_KEY`, `OPAY_SECRET_KEY`, `OPAY_BASE_URL`). In Production a sandbox (or
empty) `Opay:BaseUrl` counts as not configured, with a startup warning, unless `Opay:AllowSandboxInProduction` is true. An unknown
`Billing:PlanProvider` stops the api at startup. To switch plans to OPay: set BILLING_PROVIDER=opay and the OPAY_* values, then restart
the api. The provider picked in Payment settings (below) overrides `Billing:PlanProvider`, and applies to every platform payment:
plan checkouts, LearnLink course sales, PropertyLink short-let stays, listing boosts and banner ads. Only new checkouts move: each payment records
the provider that took it, and its return check, callbacks, re-check and refunds always go to that provider, so Paystack payments
taken before a switch keep working.

OPay refunds (stay cancellations, late-payment refunds, course refunds) use OPay's international refund API: `POST {Opay:BaseUrl}/api/v1/international/payment/refund/create`
with `MerchantId` and `Authorization: Bearer {HMAC-SHA512 hex of the body, Opay:SecretKey}`, body `{ amount: { currency, total }, country: "NG",
originalReference, reference }` with the fields in alphabetical order (as the status call). OPay is asked for the payment first, so the
refund uses its currency and never exceeds what was paid. The refund's own reference is `{reference}_rf` for the first attempt, so a
retry after a timeout can't refund twice; a genuine retry after OPay definitely refused or failed a refund is a new attempt with
`{reference}_rf{n}` (the attempt count is kept on the order or stay). OPay's `20000` (duplicate reference) is **not** success: the refund's
status is asked (`POST /api/v1/international/payment/refund/query` `{ country, reference }`, signed the same way): INITIAL, PENDING or
SUCCESS counts as refunded, FAIL as refused, anything else as no clear answer. `orderStatus` INITIAL, PENDING or SUCCESS is accepted;
FAIL, `50003`, `02006` (original payment not found) or any other code is a refusal: 503 and the stay or order stays as it was.

**Refunds without a clear answer.** Only a definite refusal from the provider (Paystack 4xx / `status: false`, OPay FAIL or an error
code, provider not set up) puts the order or stay back. A timeout, 5xx or network error may have refunded the money, so the cancellation
stands (access removed, earning reversed) and the record is marked refund pending (`refundPendingSince`; course refund answers 202,
a guest cancel answers with `refundPending: true`). The sales re-check (every minute with `Jobs:BillingEnabled`) asks the provider about
each pending refund about every 10 minutes (Paystack: `GET /transaction/verify` then `GET /refund?transaction={id}`; OPay: the refund
query): refunded clears the flag; if the provider says the refund failed, or it still can't tell after 24 hours, Finance is emailed
once (`refund.unconfirmed`) to send it by hand.

**Refunds of directly settled sales.** A sale Paystack split to a seller's subaccount was settled to the seller already, so a refund
comes out of the platform's balance. The seller can't refund it (tutor refund, host cancellation: 409 "This sale was paid to you
directly by Paystack. Ask LinkSuite support to refund it."). Refunds the platform makes (Finance's refund below, guest cancellations,
payments that landed after the guest cancelled or after the hold ran out) post a **clawback**: a negative earning (`CourseClawback` /
`StayClawback`, ledger state `Clawback`, available at once) for the seller's settled share less what they keep, so it comes off the
seller's next payouts, and Finance is emailed the amount to recover (`payout.clawback`).

| Method | Path | Auth | Notes |
|---|---|---|---|
| POST | `/api/admin/course-orders/{id}/refund` | Finance | refunds a `Paid` course order in full through the provider that took it (any age), removes access, reverses the earning, claws back a settled share. 204, 202 when the refund is pending, 409 when not `Paid`, 503 when the provider refuses. |
| POST | `/api/admin/stays/{id}/refund` | Finance | cancels a `Confirmed` stay with a full refund (`cancelledBy: Platform`), same rules. 204 / 202 / 409 / 503. |

| Method | Path | Notes |
|---|---|---|
| POST | `/api/billing/checkout` `{ planCode }` | unchanged: `{ authorizationUrl }` (Paystack, or OPay's cashier URL). 503 with a clear sentence when the chosen provider isn't configured; `GET /api/billing` then has `paymentsEnabled: false`. |
| POST | `/api/billing/verify` `{ reference }` | signed-in, own business's payment only (404 otherwise). Asks the provider that took the payment and confirms on SUCCESS with a matching amount and currency. → `{ status: Paid\|Pending\|Failed, plan }`. Rate limited per user. |
| POST | `/api/webhooks/opay` | anonymous, webhook rate limit. Reads only the reference, then asks the provider that took that payment for the status; the body's status and signature are never trusted. Routed by reference: `crs_` course order, `stay_` stay, `bst_` boost, anything else a plan payment. Each record is asked about at most every 30 seconds. 200 (unknown references are logged); a body over 64 KB is 413. |

A plan activates only after the provider confirms the payment (callback, return check, or the background re-check, which asks about
each Pending plan payment about every 10 minutes and marks it `Abandoned` after 24 hours; a later confirmation still applies). A
mismatched amount or currency marks the payment `Failed` and leaves the plan alone; only the call that marks it Failed emails the
payer ("plan.payment_mismatch") and Finance ("payments.mismatch"). A plan payment's `paidAt` is when LinkSuite confirmed it (the
moment it was claimed as Succeeded), not the provider's own payment time, so a late callback or re-check can put it hours after the
customer paid. This is the same rule as CareLink's `paidAt`; CareLink also keeps Paystack's time as `providerPaidAt`, which plan
payments don't store yet. Reconcile against the provider's report by `reference`. Confirmation is applied once: in a transaction under
a per-business lock, the payment is claimed with a conditional update, and only the call that claimed it changes the subscription. The
callback and the return check ask the provider about one payment at most every 30 seconds (otherwise they answer from what is stored).
The re-check only looks at plan payments created in the last 48 hours. OPay answering `50003` (try again) or an authentication or
merchant error (`02000`, `02002`, `02007`, logged as an error) keeps the payment Pending. `Opay:AllowLocalFixture` (Development only, set in
appsettings.Development.json) answers OPay in-process for localhost click-throughs.

#### Payment settings and bank transfer for plans

The online payment switch, the plan provider and the company bank account live in one database row (`platform_payment_settings`),
edited in the admin console (Money → Payment settings). The migration created it with online payment **off**, no provider (so
`Billing:PlanProvider` from config applies until an admin picks one) and the account OPay, 9067382888, Brosync Technologies. Provider
keys stay in server config and never appear in the database or the console. Every payment path reads the row through one cache
(10 seconds per API process; a save on a process clears its copy at once).

While online payment is **off**: new plan checkouts answer 503 ("pay by bank transfer instead"), course purchases, short-let bookings and
boost purchases answer 503 exactly as when the chosen provider has no keys (nothing reaches the gateway), and `GET /api/billing` has
`paymentsEnabled: false`. Webhooks, return checks, the plan and sales re-checks and refunds of payments already taken work whatever the switch says.
Each business's own Paystack key for its own customers is not affected.

| Method | Path | Auth | Notes |
|---|---|---|---|
| GET | `/api/billing` | signed-in member | adds `bankTransfer: { bankName, accountNumber, accountName, reference } \| null` (only while online payment is off and all three details are set; `reference` is what the business writes in the transfer note, the same until it makes a claim) and `pendingTransfer: { reference, planCode, planName, amountMinor, currency, createdAt } \| null`. |
| POST | `/api/billing/transfer` `{ planCode, reference }` | business owner (as checkout); rate limited to 5 per business per hour (`RateLimits:TransferClaimsPerHour`) | "I've sent the transfer": a Pending plan payment with `provider: transfer`, the plan's own amount and the `LS-XXXXXX` reference shown in `bankTransfer.reference` (an HMAC of the business and its claim count, keyed with `Billing:TransferReferenceKey`, else derived from `Jwt:SigningKey`, so it can't be guessed). `reference` is the one the page showed: a different one is 409 "Refresh the page; the reference changed". One per business: a new claim marks the pending one `Abandoned`. 409 while online payment is on or the bank details are missing; 400 for a free plan; 404 for an unknown or hidden plan. Emails every active super and finance admin (`plan.transfer_claimed`), at most once per business per hour (later claims are only listed in the console). → `pendingTransfer`. |
| DELETE | `/api/billing/transfer` | business owner | withdraws the pending claim (`Abandoned`). 204, also when nothing is pending. |
| GET | `/api/platform/payment-settings` | Finance | `{ onlinePaymentsEnabled, planProvider, bankName, bankAccountNumber, bankAccountName, providers: { paystack, opay }, updatedAt, updatedByName }`; `providers` says whose keys are set on this server. |
| PUT | `/api/platform/payment-settings` | **SuperAdmin** | body `{ onlinePaymentsEnabled, planProvider, bankName, bankAccountNumber, bankAccountName }` → as GET. 400 when: the account number isn't 10 digits; a name is empty or too long (bank 60, account name 100; trimmed); the provider isn't `paystack` or `opay`; online payment is on with a provider whose keys aren't set. Audit `payment_settings.update` with before and after. Takes effect at once. |
| GET | `/api/platform/transfers?status=Pending\|Succeeded\|Failed\|Abandoned` | Finance | pending first, then newest, up to 200: `[{ id, reference, status, businessId, businessName, product, planCode, planName, amountMinor, currency, claimedByName, claimedByEmail, createdAt, decidedAt, rejectReason }]` (`claimedByEmail` masked unless the admin may see contact details). |
| POST | `/api/platform/transfers/{id}/confirm` (optional body `{ anyway: true, note }`) | Finance | runs the same confirm path as a provider payment (per-business lock, conditional claim, stored amount): the plan starts or extends as a paid period with `provider: transfer`, the payment is `Succeeded`. Without `anyway`, a claim that is no longer Pending is left alone and reported as it is. With `anyway` and a note of 10-300 characters, a withdrawn (`Abandoned`) or rejected (`Failed`) claim is confirmed too, for money that arrived after all (audit `transfer.confirm_anyway` with the note and the earlier status). Audit `transfer.confirm`; the business gets `plan.transfer_confirmed` (the claimant while still an active member, else the owner). → the row. |
| POST | `/api/platform/transfers/{id}/reject` `{ reason }` | Finance | reason 10-300 characters. Pending → `Failed`, plan unchanged. Audit `transfer.reject`; the business gets `plan.transfer_rejected` with the reason. → the row. |

`POST /api/billing/verify` and the background re-check never ask a provider about a `transfer` payment (verify answers from what is
stored), and a provider webhook naming a transfer reference is ignored: only an admin confirms a transfer.

| Method | Path | Returns |
|---|---|---|
| GET | `/api/admin/payouts?status=Requested\|Processing\|Paid\|Failed\|Rejected` | shared payout queue (courses + property): `[PayoutDto & { product, businessName, currency, bankName, accountNumber, accountName, amountMinor, status, reference, requestedAt, paidAt, note, transferReference, transferStatus, failureReason, transferAttempts, accountVerified }]` |
| POST | `/api/admin/payouts/{id}/paid` `{ reference }` · `/reject` `{ note }` | `PayoutDto` (paid: `Requested` only; reject: `Requested` or `Failed`; 409 while `Processing`) |
| GET | `/api/admin/payouts/settings` | `{ automaticTransfers, directSettlement, canVerify }` (config switches `Payouts:AutomaticTransfers`, `Payouts:PaystackSubaccounts`; `canVerify` = the platform Paystack key is set) |
| POST | `/api/admin/payouts/{id}/send` | `PayoutDto`: Finance's approval sends a Paystack Transfer (409 when automatic transfers are off, when already `Processing`, or when the account was never checked with the bank). Also the retry for a `Failed` payout |

**Automatic payouts (Paystack Transfers).** With `Payouts:AutomaticTransfers` on, `send` flips a `Requested` payout to `Processing`
with one conditional update (two approvals send one transfer) and calls `POST /transfer` with `source: balance`, the business's
transfer recipient and reference `po_{payoutId}` (`po_{payoutId}_{n}` for retry `n`). Paystack's answer, its `transfer.success` /
`transfer.failed` / `transfer.reversed` webhooks (on `/api/webhooks/paystack`, HMAC-SHA512 signed with the platform key; the amount
must match) and the re-check job (`GET /transfer/verify/{reference}` for transfers in flight over `Payouts:RecheckAfter`, default
10 minutes) all apply the outcome to the current attempt only, once: success → `Paid` (reference = transfer reference, the business
is emailed); failed/reversed (a reversal can follow a success) → `Failed`, the amount is available again, Finance is emailed
(`payout.transfer_failed`). A refused `POST /transfer` (e.g. insufficient balance) is checked with verify first: it fails the payout
with Paystack's message only when Paystack has no transfer with that reference (a duplicate-reference refusal of a re-send finds the
transfer and follows it). No answer (5xx, timeout) keeps it `Processing`; the re-check sends it again **with the same reference** only
when verify answers HTTP 404 or "transfer not found" (any other 400 or `status: false` concludes nothing), and only while automatic
transfers are on. The re-check runs whatever the switch says, so payouts still in flight when it is turned off are settled; each payout
is checked in its own scope, and one failing doesn't stop the rest. A `transfer.success` (webhook or re-check) for a payout's current
reference after it was marked `Failed` or `Rejected` moves it to `Paid` (the amount is held again) and emails Finance
(`payout.transfer_late_success`) to check whether the business was paid twice; a success for an earlier attempt's reference also emails Finance.
Status `otp` (transfer OTP still on) keeps it `Processing`, notes why and emails Finance (`payout.transfer_otp`). Retrying a `Failed`
payout needs the business's available balance to still cover it (409 otherwise: reject it instead). `Processing` counts against the
business's available balance like `Requested`.

**Direct settlement (Paystack subaccounts).** With `Payouts:PaystackSubaccounts` on, a seller can create a subaccount (see
`COURSES_API.md` / `PROPERTY_API.md`). A course sale or stay paid with Paystack is then initialised with `subaccount`,
`transaction_charge` (the platform fee of that sale, in kobo) and `bearer: account`; the split is stored per payment reference, and
the earning is recorded with that fee and `settledByProvider`, ledger state `Settled`, outside pending/available/paid-out. Refunds of
such sales are Finance's (see "Refunds of directly settled sales" above): the seller's share is clawed back from their next payouts.
| GET | `/api/platform/plans` | `[{ id, product, code, name, priceMinor, currency, interval, limits, features, isDefault, isHidden, sortOrder, activeSubscribers }]` |
| POST | `/api/platform/plans` | `{ product, code, name, priceMinor, isHidden, sortOrder, limits, features }` → plan |
| PUT | `/api/platform/plans/{id}` | same body (product and code can't change) → plan. Edits apply to new subscriptions and renewals only (see below); the default free plan can't be hidden. |

### Plans

- **Snapshots.** When a subscription is paid (first payment or renewal) or comped, the plan's price, currency, limits and features
  are copied onto it. The business gets that snapshot until the period ends, so a plan edit (price, limits or features) reaches a
  paying business only at its next renewal, which takes the plan as it is then. Active subscriptions that existed before snapshots
  were backfilled from their plan's list values at the time of the migration (not the amount actually paid).
- **Comps** are snapshotted at the list price, used only to rank them against paid periods. When several subscriptions run at once,
  the business gets the one with the highest snapshot price.
- **Hidden plans** aren't offered at checkout. A business that has (or had) a paid subscription to a hidden plan can still check out
  that plan to renew it; anyone else gets 404. A comp doesn't count.

- **Every limit key and feature, in one place.** The plan editor reads `GET /api/platform/features/catalogue` (see "Feature switches"):
  each product's limit keys with labels and units (switches as checkboxes; `-1` = unlimited where allowed) and each catalogue feature's
  membership (its plan switch, or `feature:<key>` = 0 in `limits` to leave it out; `PUT /api/platform/plans/{id}` accepts those only
  for a feature of the plan's product or `platform`, with 0 or 1, and refuses values below -1).
- **Apply to current subscribers** (Finance): `POST /api/platform/plans/{id}/apply-to-subscribers { reason }` (10-300 characters) copies
  the plan's current limits (feature membership included) and feature lines onto every running subscription to it, comps included, now
  rather than at their next payment. Only limits and feature lines are copied: the subscription's own `priceMinor` and `currency` are
never changed (an older subscription without its own price keeps none). Answers `{ updated }`. Audit `plan.apply_to_subscribers` with the
  count, the copied limits and features and the reason.

Limit keys per product are listed in `docs/API.md`, `INVOICES_API.md`, `BOOKINGS_API.md`, `COURSES_API.md`, `PROPERTY_API.md`,
`SCHOOL_API.md`; `-1` = unlimited, 0/1 = feature off/on. School usage on a business is students and staff seats. School fee
payments go to the school's own Paystack account and are not platform payments; school **subscription** payments appear in
`GET /api/platform/payments` like the other products.

CareLink limit keys are in `CARE_API.md`: `team_seats`, `beds` (active beds), `online_payments` (0/1, patient bill payments online)
and `remove_branding`. Plans: Free (₦0: 3 staff, 0 beds, no online payments), Clinic (₦25,000 a month: 15 staff, 20 beds, online
payments) and Hospital (₦75,000 a month: 60 staff, 150 beds, online payments, no branding). Care usage on a business is staff seats,
active beds and patients (every registered patient, unlimited). Patient bill payments go to the clinic's own Paystack account and are
not platform payments. The console's business detail never shows clinical facts.

### Pay as you go (SchoolLink, CareLink; Finance)

A hidden plan `payg` per product (pricing `PerPerson`): SchoolLink charges per student and staff login for a term (the school's
current term, or 4 months when there is none or it ends within 14 days); CareLink per staff login and patient (a monthly allowance)
for a month. It copies the top plan's features and limits (Premium, Hospital); the paid places replace the counted limits
(`students`, `team_seats` = staff places + 1 for the owner, `patients`). It ships **off**: admin turns it on.

- `GET /api/platform/payg/{product}` → `{ product, enabled, units, unitPrices, minimumMinor, planId, rates[], businesses[] }`.
  `rates[]`: `{ tenantId, businessName, unitPrices, minimumMinor, note, setByName, at }`. `businesses[]` (periods running now):
  `{ tenantId, name, periodEnd, paid, used { students, staff, patientsSeen }, patientsOver, overageOwedMinor, lastPaidAt, complimentary }`.
  404 for a product without pay as you go.
- `PUT /api/platform/payg/{product}` `{ enabled, unitPrices, minimumMinor }`: every unit of the product priced above zero, nothing
  else; minimum 0 or more (kobo). Off hides the plan from new buyers; running periods carry on and can still be topped up. New prices
  apply from each business's next payment (a period keeps the prices it was paid at). Audit `payg.settings`.
- `PUT /api/platform/payg/{product}/rates/{tenantId}` `{ unitPrices, minimumMinor, note? }`: a special rate for one business of that
  product (400 for another product's business). It may name only some units; the rest keep the product price. One per business and
  product. Audit `payg.rate_set`. `DELETE` the same path → 204, audit `payg.rate_removed`.
- **Comps:** `POST /api/platform/businesses/{id}/comp` takes `places { students?, staff?, patients? }`, required for `planCode: "payg"`
  (at least one above zero; 400 `places` otherwise). Staff places exclude the owner.
- **MRR** counts a pay-as-you-go period's price plus the top-ups paid on it, spread over the period's length in months. Periods paid
  ahead (not started yet) aren't counted, for any plan.
- **Payments:** purpose `subscription`, with metadata `payg` = `start` | `topup`, `places.<unit>`, `unit.<unit>` (price in kobo),
  `periodStart`, `periodEnd` (ISO, UTC), `overageSubs` (CareLink months whose overage the payment settles), `subscriptionId` (top-up).

### Moderation (Moderator) — existing routes
- Courses (`docs/COURSES_API.md`, admin section): `GET /api/admin/course-reviews`, `POST /api/admin/course-reviews/{id}` `{ approve, note }`,
  `GET/POST/PUT /api/admin/categories[/{id}]`.
- Property (`docs/PROPERTY_API.md`, platform admin section): `/api/admin/property/moderation`, `/listings/{id}/decision`, `/verifications`
  (+ `/documents/{index}` as a blob), `/verifications/{id}/decision`, `/reports`, `/reports/{id}/decision`, `/reviews`, `/reviews/{id}/decision`,
  `/locations`. Each moderation item includes `photos` (a URL per photo, full size where there is one) and `publicUrl` (the listing's public page).
- Property, wave 4 (4d) (`docs/PROPERTY_API.md`, "Wave 4 (4d): partner leads"): `GET/POST /api/admin/property/partners`,
  `PUT /api/admin/property/partners/{id}`. Every change is audited (`partner.create`, `partner.update`). Console page `/property/partners`.
  Banner ads ("Wave 4 (4d): banner ads"): `GET /api/admin/property/banners?status=`, `POST /api/admin/property/banners/{id}/decision`
  `{ approve, note? }`; rejecting refunds the agency in full through the provider that took the payment. Audited (`banner.approve`,
  `banner.reject`). Console page `/property/banners`. `ban_` references join the sales re-check and the OPay callback routing.
  Guides ("Wave 4 (4d): guides"): `GET/POST /api/admin/property/articles`, `POST .../articles/preview`, `GET/PUT/DELETE .../articles/{id}`,
  `POST .../articles/{id}/publish|unpublish`, `POST .../article-images` (multipart), `GET .../article-images/{id}`. Every change is
  audited (`article.*`). Console pages `/property/guides` and `/property/guides/{id}` (editor with preview).
- `GET /api/admin/overview` (courses figures) is available to any admin.

### Audit log (SuperAdmin, Support)
`GET /api/platform/audit?tenantId=&actorId=&entityType=&action=&product=&from=&to=&page=&pageSize=` → `Paged<AuditRowDto>`;
`action` matches by prefix (e.g. `business.`, `support.`, `admin.`, `plan.`, `user.`). `product` keeps rows of that product's
businesses (rows with no business are left out).
```ts
AuditRowDto { id, tenantId, businessName, product /* null when the row has no business */, actorId, actorName, action, entityType,
  entityId, beforeJson, afterJson /* JSON strings or null */, ip, createdAt }
```
Admin actions: `admin.login`, `admin.add`, `admin.role`, `admin.remove`, `business.suspend`, `business.reactivate`, `business.comp`, `content.listing_edit`, `content.store_edit`, `content.product_edit`,
`support.view_as.start`, `plan.create`, `plan.update`, `plan.refund`, `flag.create`, `flag.update`, `flag.delete`, `user.unlock`, `user.send_login_code`, `user.send_password_reset`,
`user.sign_out_everywhere`, `admin.grant_cli` (the [recovery command](#recovery); no actor). Users' own actions: `user.password_reset`, `user.password_change`. Customer data changes are also logged
(`added`/`modified`/`deleted` on audited entities). Ending a session (sign-out, end view) is not audited; a support view's end time
is on the session and shows in Account activity.

### Errors (SuperAdmin, Support)
Crashes in production, one row per kind of error (same source, type, message and route once ids and numbers are taken out), with a
count. The API records every unhandled exception; the web apps' error pages report browser crashes.
- `GET /api/platform/errors?status=` → `ErrorEventDto[]` (newest first, at most 200). `status`: empty = open, `resolved`, `all`.
- `POST /api/platform/errors/{id}/resolve` → `ErrorEventDto`. Audited as `error.resolve`. An error that happens again is open again.
- `POST /api/client-errors` (anonymous, 10 a minute per IP, body at most 32 KB or 413) `{ app, message, path?, stack?, digest? }`
  → 204; 400 for an unknown `app` (`hub`, `orders`, `invoices`, `bookings`, `courses`, `property`, `school`, `care`, `admin`) or an
  empty message. The query string of `path` is never stored. One IP may add 5 new kinds per app an hour and each app 200 a day;
  past that, reports only count against errors already listed. A browser report never reopens an error marked fixed.
- API errors are stored under the route template (`GET /api/care/patients/{id:guid}`), never the real path.
```ts
ErrorEventDto { id, source /* "api" or "web:{app}" */, kind /* exception type, or "client" */, message, path, stack, count,
  firstSeenAt, lastSeenAt, resolvedAt }
```
A new API error emails active super and support admins once (template `platform.error_new`, at most 10 an hour per server; with no
such admin, `Platform:AdminEmails`). Browser reports never email. Wave 2: an API error marked fixed that happens again is reopened
and emails like a new one ("Error back on LinkSuite", same template with payload `reopened: "true"`, inside the same hourly cap);
the reopen is a conditional update, so two servers seeing it at once send one email.

Secrets are taken out before an error is stored or emailed (message, path and stack): `Bearer …` tokens, `sk_live_`/`sk_test_`/
`rk_…` keys, and the values of `password=`, `pwd=`, `secret=`, `client_secret=`, `token=`, `access_token=`, `api_key=`, `key=`,
`signature=` (query strings, connection strings, form bodies) and of the same names as JSON string fields. Each becomes `[redacted]`.
Other values (`page=2`, `Username=app`) stay.

### Feature flags (SuperAdmin edits, Support reads; Wave 4)
A flag turns a feature on without a deploy. `state`: `Off`; `All` (every business); `Percentage` (`percentage` 0-100 of businesses:
a business is in when the first four bytes of SHA-256(`"{key}:{tenantId}"`) mod 100 are below it, so the same businesses stay in as
the percentage rises, and each flag picks its own share); `Named` (`businessIds`, 1-500 existing businesses). An unknown flag is off.

| Method | Path | Role | Returns |
|---|---|---|---|
| GET | `/api/platform/flags` | Support | `FeatureFlagDto[]` by key |
| POST | `/api/platform/flags` `{ key, description, state, percentage?, businessIds? }` | SuperAdmin | `FeatureFlagDto`. `key`: 2-60 of `a-z 0-9 . -`, starting with a letter or digit, never changes (409 when taken). `description` 1-300. 400 for a percentage outside 0-100 or a Named flag with no or unknown businesses. Audit `flag.create`. |
| PUT | `/api/platform/flags/{key}` `{ description, state, percentage?, businessIds? }` | SuperAdmin | `FeatureFlagDto`; 404 unknown key. The path `{key}` is trimmed and lowercased as create stores it (here and on DELETE). Audit `flag.update` with before and after. |
| DELETE | `/api/platform/flags/{key}` | SuperAdmin | 204; 404 unknown key. Audit `flag.delete` with what it was. Code still checking it reads it as off. |
| GET | `/api/me/flags` | any signed-in user (a support view too) | `{ flags: string[] }`: only the keys **on** for the current business, sorted; empty without a business. |

```ts
FeatureFlagDto { key, description, state: "Off" | "All" | "Percentage" | "Named", percentage, businesses: [{ id, name, product }],
  createdAt, updatedAt, updatedByName }
```

In the API, features check `IFeatureFlags.IsEnabledAsync(key, tenantId)` (or `EnabledForAsync(tenantId)`). Every flag is cached per
server for 30 seconds; a save drops this server's cache at once, so another server sees it within 30 seconds. In the product apps
(`web`, `invoice-web`, `booking-web`, `course-web`, `property-web`, `school-web`, `care-web`), `src/lib/flags.ts` has
`useFlags()` → `{ has(key), loaded }`; every flag reads as off while loading, on an error or signed out. Nothing is wired to a flag
yet. **Demo flag:** `demo` ships in the migration, off; turn it on (for everyone, or name your own test business) and
`GET /api/me/flags` lists `demo`, and `useFlags().has(DEMO_FLAG)` is true in the apps, which shows the whole path works. No feature reads it.

### Feature switches (SuperAdmin edits, Support reads)

Flags (above) are for rolling out new code. **Feature switches** cover every user-facing feature of every app that already exists:
the catalogue in code (`FeatureCatalogue`, `api/src/Saas.Application/Platform/FeatureCatalogue.cs`) lists each module or page group of
each app with a stable key (`orders.inventory`, `invoices.recurring`, `bookings.deposits`, `courses.marketplace`, `property.short_lets`,
`school.library`, `school.theory_cbt`, `care.maternity`, `platform.sms`, ...), its product (`platform` = every app), name, description,
the API routes and app pages it gates, and optionally a **plan switch** (an on/off plan limit such as `inventory`) and a **plan limit**
(a numeric limit that still applies, such as `projects`). 105 features: OrderLink 9, InvoiceLink 14, BookLink 9, LearnLink 11,
PropertyLink 11, SchoolLink 32, CareLink 17, every app 2.

**The rule per feature** (no row = Default with no overrides):

| Mode | Who has it |
|---|---|
| `Default` | Follows the plans, as before: the plan switch (`inventory` = 0 means not included) and the plan's feature membership (`feature:<key>` = 0 in the plan's limits means left out; missing means included). |
| `Off` / `On` | Everyone off / on. |
| `Plans` | On only for businesses whose current plan is one of `planIds` (plans of the feature's product; any product's for a platform feature). |

Plus four override lists: businesses forced on, businesses forced off, users forced on, users forced off (up to 500 each; a business
must be of the feature's product; a user override applies in every business the user works in, and to a student account in its
school). **Precedence: user override > business override > the mode.** An id can't be in both lists of a pair. **User overrides are
for features without a plan switch only** (route gating and the apps' navigation): a feature with a plan switch (`gateKey`) rewrites a
limit that belongs to the whole business, so `PUT` refuses `usersOn`/`usersOff` for it (400 on the field: force it per business
instead), and the business's effective limits come from the business override and the mode only, never from who is calling.

**Enforcement.** One middleware (`FeatureGateMiddleware`, after authorization) decides the features gating each route: those of the
catalogue whose routes cover the route template, plus any `.RequireFeature("key")` on the endpoint or its group. It uses the token's
business (a student token: the student's school) and user, and only features of that business's product or `platform`:

- turned off by an admin (Off, a business or user forced off) → **403** `{ code: "feature_off", feature, detail }`;
- left out by the plan (Default with `feature:<key>` = 0, or `Plans` mode and not on a chosen plan) → **402** `{ code: "plan_limit", feature }`;
- a feature with a plan switch left on Default isn't refused here: the services check the switch themselves as they always have (402).

An explicit decision (a mode other than Default, or a business override) also rewrites the plan switch for that business in
`PlanService.GetCurrentPlanAsync` (decided with no user, the same for every caller), so the services' existing checks (`HasFeatureAsync`),
background jobs (reminders), public pages (storefront payments, booking deposits) and the custom-domain jobs (checks, release, the host
list and serving, for `orders.custom_domain`) follow it, and `GET /api/billing` shows the plan as the business has it. **Numeric limits are
never rewritten**: a feature on by rule is still limited by `team_seats`, `projects`, `beds`, ... (a limit of 0 still means none).
**Portals without a business in the token** follow the switches too, decided for the school or clinic each request is for. Their access
services find it first (`ParentAccess.RequireChildAsync`: the child's school; `PatientPortalAccess.RequirePatientAsync`: the patient's
clinic; `ClassDeviceService`: the device's school, also when registering a device), after the link and suspension checks (so an unlinked
id is still 404), then `PortalFeatureGate` applies the route's catalogue features plus the portal's own feature, with the same 403/402
answers:
- parent app (`/api/parent/...`): `school.parent_portal` ("Parent app": off closes every child route of that school; the children list
  and the parent's own profile stay), plus e.g. `school.results`, `school.attendance`, `school.timetable`, `school.exams`, `school.fees`,
  `school.homework`, `school.homework_submissions`, `school.messages`, `school.announcements`, `school.library`, `school.transport`,
  `school.hostel` on their child routes. The parent's own user overrides apply.
- patient portal (`/api/care-portal/patients/{id}/...`, `/api/care-portal/payments/...`): `care.portal` (off closes the clinic's portal;
  the patient list stays), plus `care.appointments`, `care.billing`, `care.lab` (results), `care.maternity` (antenatal),
  `care.telemedicine` (video join). The portal account's user overrides apply.
- class device (`/api/class-device/...`, no account): `school.class_devices`, plus `school.play` on the Play routes; `/me` answers
  `playEnabled: false` while Play is off for the school. No user overrides (a device has no user).
Public pages aren't gated; features with a plan switch follow it through the services. Rules and plans are cached per server for 30
seconds; a save drops this server's cache at once.

| Method | Path | Role | Notes |
|---|---|---|---|
| GET | `/api/platform/features` | Support | `FeatureAdminDto[]`, catalogue order. |
| GET | `/api/platform/features/{key}` | Support | `FeatureAdminDto`; 404 unknown key. The key is trimmed and lowercased (also on PUT). |
| PUT | `/api/platform/features/{key}` `{ mode, planIds?, businessesOn?, businessesOff?, usersOn?, usersOff?, note? }` | SuperAdmin | `FeatureAdminDto`. The lists replace the current ones. 400: no mode, `Plans` without plans or with another product's plan, an unknown or other-product business, an unknown user, an id in both lists of a pair, a note over 300. Default with no overrides and no note deletes the row. Audit `feature.update` (entity `FeatureRule`) with before and after. |
| GET | `/api/platform/features/effective?businessId&userId` | Support | `EffectiveFeaturesDto`: every feature of the business's product (and `platform`), decided for the business and, when given, the user, with the reason. `userId` alone works for a user in exactly one business. |
| GET | `/api/platform/features/catalogue` | Support, Finance | `CatalogueProductDto[]`: per product, every plan limit key (label, kind, unit, whether -1 = unlimited) and every feature with its current mode. The plan editor reads it. |
| GET | `/api/me/features` | any signed-in user (support view, student account too) | `{ product, on: string[], off: string[], upgrade: string[] }` for the current business (a student: its school); all empty without one. A parent or portal account passes `?business={tenantId}` (the child's school or the patient's clinic it is looking at): answered with its own overrides when the account is linked to that business (a guardian of a child there, an active patient link, or a student of it), else all empty. The parent app and the patient portal hide switched-off pages with it. |

```ts
FeatureAdminDto { key, product, name, description, routes: string[], pages: string[], gateKey: string | null, countKey: string | null,
  core: boolean, mode: "Default" | "Off" | "On" | "Plans", plans: [{ id, product, code, name }], businessesOn: [{ id, name, product }],
  businessesOff: [...], usersOn: [{ id, name, email }], usersOff: [...], note, updatedAt, updatedByName }
EffectiveFeaturesDto { business: { id, name, product }, user: { id, name, email } | null, plan: { id, product, code, name },
  members: [{ userId, name, email, role }], features: [{ key, product, name, state: "On" | "Off" | "Upgrade", reason, explanation }] }
// reason: user_on | user_off | business_on | business_off | rule_on | rule_off | plan_listed | plan_not_listed | plan_includes | plan_excludes
CatalogueProductDto { product, limits: [{ key, label, kind: "Switch" | "Count" | "Number", unit, description, allowsUnlimited }],
  features: [{ key, name, description, gateKey, countKey, core, mode }] }
```

**In the apps** (`web`, `invoice-web`, `booking-web`, `course-web`, `property-web`, `school-web` staff and student apps, `care-web`),
`src/lib/features.tsx` has `useFeatures()` → `{ isOff(key), isUpgrade(key), loaded }`, `featureFor(path)` (the app's page groups and
their feature keys) and `FeatureOffNotice`. The shells hide the nav items of features that are off and show the notice instead of
their pages. While loading or on an error nothing is hidden (the API refuses anyway). `upgrade` features stay visible with the pages'
own upgrade prompts. Add a page group to `FEATURE_PAGES` when an app gains one, and the feature to the catalogue.

**Console:** "Features" lists every feature by app with its rule and overrides; a super admin edits them in a side panel (business and
user search); "Why is a feature on or off?" picks a business and, optionally, one of its people and shows each feature's state and reason.

### SMS (Finance; Wave 4)
The admin console's SMS page. All four routes: Finance or SuperAdmin.
- `GET /api/platform/sms` → `{ enabled, provider /* "Termii" | "Log" */, senderId, channel, priceMinor, providerBalance: { amount /* naira */,
  currency } | null, providerBalanceError, last30Days: SmsTotals, allTime: SmsTotals, creditHeldMinor, topUpsLast30DaysMinor }` where
  `SmsTotals = { sent, failed, refused, expired, queued, pages, chargedMinor, signInCodes }`. The balance is Termii's wallet
  (`GET /api/get-balance`); when Termii can't be asked, `providerBalance` is null and the error says why.
- `GET /api/platform/sms/businesses?q=&page=` → `Paged<{ tenantId, name, product, balanceMinor, enabledTypes, sentLast30Days, lastTopUpAt }>`
  (businesses that have opened their SMS page; 50 a page, most credit first).
- `GET /api/platform/sms/businesses/{id}/ledger` → the last 100 credit movements, newest first (see `SmsLedgerDto` below).
- `POST /api/platform/sms/businesses/{id}/adjust { amountMinor /* signed, non-zero, up to ₦1,000,000 either way */, reason /* 10–300 */ }`
  → the new `SmsLedgerDto` (kind `Adjustment`, naming the admin). 409 `sms_credit_negative` when it would take the credit below zero.
  Audited as `sms.credit_adjusted` (before and after balance, amount, reason), in the same transaction as the ledger row.

### Paid SMS in the product apps (`/api/sms`, Wave 4)

One provider (Termii) for every product. A business buys prepaid credit in naira and switches on, per kind, the texts its product
offers: OrderLink `OrderUpdate` (order confirmed, paid, delivered or cancelled, from the orders page), BookLink and CareLink
`AppointmentReminder` (with the existing reminders; CareLink's text is the clinic and the time only), SchoolLink `AbsenceAlert`
(with the absence email, to the primary guardian's phone). Texts go **in addition to** the email or WhatsApp link the product already
makes; that is the fallback when a business has no credit or the switch is off. Sign-in codes by SMS are paid by the platform.

Rules:
- A text is queued with the business change (same SaveChanges) and sent by the `sms` job (every 15 s, one instance by advisory lock;
  each text claimed Queued → Sending). It is **charged when first sent**: one SQL update `balance - cost` only where the balance stays
  ≥ 0 (a check constraint backs it), so concurrent sends never overdraw; none left → status `Refused` ("No SMS credit left."). A
  first check at queue time skips texts the business plainly can't pay for.
- Price: `Sms:PriceMinor` per page. Pages: GSM-7 160 characters for one page, 153 a page after; any other character makes it UCS-2,
  70 then 67 (an emoji counts 2). Typographic quotes, dashes and the ellipsis are swapped for plain ones first; a link is added only
  when the whole text still fits one page; nothing is longer than 3 pages.
- Quiet hours: business texts are not sent 21:00–07:00 Lagos; they wait for 07:00. Sign-in codes go at any hour.
- Failures retry after 1, 5, 15 and 60 minutes; a 4xx from Termii (except 429) or a fifth failure ends it as `Failed` and the charge is
  given back (ledger `Refund`). A text not sent before its expiry (24 h; a booking reminder: the appointment's start; a code: 10 min)
  becomes `Expired` and costs nothing.
- Below `Sms:LowBalancePages` pages of credit the owners get one email (`sms.low_balance`); it re-arms when credit is added.

Routes (signed in; Owner and Admin; buying is Owner only):
| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/sms` | | `SmsOverviewDto` |
| PUT | `/api/sms/settings` | `{ enabledTypes: SmsType[] }` (the rest switched off; 400 for a kind this product doesn't offer) | `SmsOverviewDto` |
| GET | `/api/sms/messages?page=` | | `Paged<SmsMessageDto>` (50 a page) |
| POST | `/api/sms/purchases` | `{ amountMinor }` (`Sms:MinTopUpMinor`–`MaxTopUpMinor`, default ₦1,000–₦500,000) | `{ purchaseId, authorizationUrl, amountMinor }`; 503 while SMS or online payment is off |
| POST | `/api/sms/purchases/verify` | `{ reference }` | `{ id, reference, amountMinor, status: "Pending" \| "Paid", createdAt, paidAt }` |
| POST | `/api/auth/otp/sms` | `{ email, product? }` (anonymous, OTP rate limit) | 204 always |

```ts
SmsOverviewDto { enabled, balanceMinor, currency, priceMinor, textsLeft, lowBalance, minTopUpMinor, maxTopUpMinor,
  types: { type: SmsType, label, enabled }[], recent: SmsMessageDto[] /* last 30 */, ledger: SmsLedgerDto[] /* last 30 */ }
SmsType = "AppointmentReminder" | "AbsenceAlert" | "OrderUpdate"   // "SignInCode" is platform-only
SmsMessageDto { id, type, to, text, pages, costMinor, chargedMinor, status: "Queued"|"Sending"|"Sent"|"Failed"|"Refused"|"Expired",
  error, createdAt, sentAt }
SmsLedgerDto { id, kind: "TopUp"|"Send"|"Refund"|"Adjustment", amountMinor /* signed */, balanceAfterMinor, note, createdAt }
```
Buying credit works like a boost: reference `sms_…`, paid to the platform through the provider in Payment settings, returning to the
app's SMS page (`/dashboard/settings/sms` in OrderLink, `/app/settings/sms` elsewhere) with `?reference=`. It is confirmed by that
return check, the Paystack webhook, the OPay callback or the background re-check; the Pending → Paid flip and the credit are one
transaction, so it is added once. A wrong amount adds nothing and emails Finance (`payments.mismatch`, kind "SMS credit").
Bank transfer isn't offered for SMS credit (online only; Finance can add credit by hand for a business that paid another way).

"SMS me the code" (`/api/auth/otp/sms`): a new 6-digit sign-in code (verified at the same routes as the emailed ones) texted to the
account's phone, when SMS is on, and only when that phone was confirmed with a texted code (`PhoneNumberConfirmed`) and the email is
confirmed; an unconfirmed phone never gets codes. The route only queues the request and answers 204 at once: the lookup and the text
happen in the background, so neither the answer nor its timing says whether the account or a phone exists. It shares the
3-codes-per-10-minutes limit and allows 2 texts per account an hour, both claimed under a per-account advisory lock (requests at once on
several servers can't share one count). Each code records its channel (`otp_codes.channel`: Email or Sms): a texted code signs in but
proves the phone, not the mailbox, so it never confirms the email, never finishes a sign-up and never takes over a legacy unconfirmed
account (only an emailed code does). Phone confirmation codes (SMS type `PhoneCode`, platform-paid) are sent by the parent profile
(`PUT /api/parent/profile/phone`, see SCHOOL_API.md).

Queued business texts are checked again when due: if the business is no longer active or has switched that kind of text off since, the
text is Refused ("This kind of text was switched off, or the business isn't active.") and never charged.

### Email campaigns (SuperAdmin; Wave 4)
Announcements from the platform to the people who run businesses. Admin console page: Growth → Email campaigns.

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/campaigns` | | the newest 200 `CampaignDto` |
| POST | `/api/platform/campaigns` | `SaveCampaignRequest` | `CampaignDto` (Draft); 400 per field |
| POST | `/api/platform/campaigns/audience` | `{ products, planCodes, activeWithinDays, allMembers }` | `{ count }`: people the audience reaches right now |
| GET | `/api/platform/campaigns/{id}` | | `CampaignDto` |
| PUT | `/api/platform/campaigns/{id}` | `SaveCampaignRequest` | `CampaignDto`; 409 once it is sending, sent or cancelled. The write is conditional (still Draft or Scheduled), so an edit racing the start of sending gets 409 and changes nothing |
| POST | `/api/platform/campaigns/{id}/test` | | 204: the campaign as it stands, subject prefixed "[Test] ", to the signed-in admin only (not counted against the cap) |
| POST | `/api/platform/campaigns/{id}/send` | `{ scheduledFor? }` | `CampaignDto`. No time (or a past one) starts now: Sending; 400 `audience` "No one matches this audience." A future time (within 90 days) schedules it: Scheduled. 409 unless Draft or Scheduled. |
| POST | `/api/platform/campaigns/{id}/cancel` | | `CampaignDto` (Cancelled): queued emails still go, everyone still waiting is dropped; 409 once Sent or Cancelled |

`SaveCampaignRequest = { subject /* 1–150 */, body /* 1–10,000, plain text + simple markdown */, products /* [] = all */, planCodes /* [] = any; "free" also matches no subscription */, activeWithinDays /* null or 1–365: signed in since */, allMembers /* every active team member, not only owners; needs a product */ }`.
`CampaignDto = SaveCampaignRequest + { id, status /* Draft | Scheduled | Sending | Sent | Cancelled */, scheduledFor, startedAt, completedAt, createdAt, createdByName, stats: { recipients, waiting, queued, sent, failed, skipped, cancelled, unsubscribed } }`.

- **Audience**: active owners (or all active members) of businesses that are Active (suspended and closed businesses are left out), of the
  chosen products and current plans (the billing current-plan rule), with an email and no marketing opt-out. Each person once, however
  many of their businesses match. The recipients are fixed when sending starts (send now, or the scheduled time).
- **Sending**: a job (every minute, one instance) moves waiting recipients into the email outbox (the normal sender, retries and all)
  within `Campaigns:DailyCap` per UTC day (default 200, counted across every campaign, so leave room in the provider's plan for sign-in and
  business email) and `Campaigns:HourlyCap` per clock hour (default: the daily cap / 24, rounded up). Anyone who opted out since the recipients were
  fixed is skipped and doesn't use up the cap. When the business a recipient was fixed with is no longer active, their other businesses
  are checked against the campaign's rules again (product, plan, role, active business and membership; not the sign-in window): the
  email goes through the first that still matches (and names its product), and only someone with none left is skipped. A campaign is Sent when no one is waiting.
- **Email**: template `campaign`; the body's markdown (`#`/`##` headings, `**bold**`, `_italics_`, `[text](https://…)`, `- ` bullets) is
  rendered HTML-encoded into the branded layout, named after the person's product (OrderLink, SchoolLink…), with a footer link to
  unsubscribe; the same URL goes in the `List-Unsubscribe` header with `List-Unsubscribe-Post: List-Unsubscribe=One-Click`.
- **Unsubscribe** (no sign-in): `GET /api/email/unsubscribe?token=` changes **nothing** (mail scanners prefetch links): it answers a
  confirmation page with an **Unsubscribe** button (400 page for a bad token). The button POSTs the same URL with form field
  `confirm=page` and gets the "You're unsubscribed" page (400 page for a bad token). `POST /api/email/unsubscribe?token=` without that
  field (mail clients' RFC 8058 one-click, body `List-Unsubscribe=One-Click`) answers 204 or 400. Both senders (Brevo and SMTP) put
  `List-Unsubscribe: <url>` and `List-Unsubscribe-Post: List-Unsubscribe=One-Click` on every campaign email. The token is `{userId}.{campaignId}.{HMAC}` keyed
  with the server secret, so it can't be forged or moved to another person or campaign. It sets `users.marketing_opt_out_at` (campaigns
  only: sign-in, account, billing and business emails are transactional and still go) and counts on the campaign's `unsubscribed`.
- Audited: `campaign.create`, `campaign.update`, `campaign.test`, `campaign.schedule`, `campaign.send`, `campaign.cancel`.

### Report builder (Finance; Wave 4)
Admin console page: Growth → Reports.

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/reports` | | `{ measures: [{ key, label, money }], saved: [{ id, name, definition, createdAt, createdByName }] }` |
| POST | `/api/platform/reports/run` | `ReportDefinition` | `{ definition /* normalised */, measures, rows: [{ period /* "2026-11-03" or "2026-11" */, start, product /* null unless byProduct */, values: { [measure]: number } }], totals }` |
| POST | `/api/platform/reports/run.csv` | `ReportDefinition` | `text/csv`: `period,product,<measure keys>`; amounts in naira (`1234.56`), text cells quoted and formula-safe (the shared `Csv.Cell`) |
| POST | `/api/platform/reports` | `{ name /* 1–80 */, definition }` | the saved report; audited `report.save` |
| DELETE | `/api/platform/reports/{id}` | | 204; audited `report.delete` |

`ReportDefinition = { measures: string[] /* ≥ 1 of the fixed keys */, products: string[] /* [] = all */, period: "day" | "week" | "month", from: "YYYY-MM-DD", to: "YYYY-MM-DD" /* inclusive, UTC days */, byProduct: boolean }`.
Ranges are bounded: day up to 92 days, week up to 371, month up to 1,096 (400 on `to` otherwise). Weeks start on Monday; the first and
last periods are cut to the range. Every measure is a fixed, parameterised query (only the dates are parameters; products filter the grouped
rows), read with no tracking over date indexes (`tenants`, `payments`, `course_orders`, `stays`, `boosts` by `created_at`; `sms_purchases`
by `paid_at`). Measures (amounts NGN only, in kobo):

- `signups`: businesses created in the period (any status).
- `active_businesses`: businesses that existed at the end of the period and are Active today (no status history is kept, so a business
  suspended now drops out of past periods too). Its total is the level at the end of the range, not a sum.
- `payments_count`, `payments_amount`, `refunds`, `plan_revenue`: the Payments page's sources and rule (course sales, stays, boosts, plan
  payments), dated by when the payment was made: count of payments that received money; collected less refunds; refunded; plan
  payments collected. A plan payment refunded in part counts what was kept (amount − `refundedMinor`) as collected and plan revenue,
  and only `refundedMinor` as refunded, matching the Payments page row.
- `sms_credit_sold`: paid SMS credit purchases, dated by when they were paid.

### Demo data (SuperAdmin)

Demo businesses are made on the server by `dotnet Saas.Api.dll demo seed` (see "Recovery" below for how server commands run, and
`docs/deploy-vps-handoff.md`). Each is a tenant with `isDemo = true` and a `demoKey` (`school:main`, `school:branch`, `care:main`,
`care:branch`), owned by the given owner (`--owner` must be the email of an existing account: an unknown address is refused and no account is made;
the demo logins are plus-addresses of that account's own address), on the product's top plan as a comp that never ends (`provider = comp`, no end date).

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/demo` | | `{ businesses: [{ id, name, slug, product, demoKey, createdAt, seededAt, members }], demoAccounts, products, lastSeed, lastRemoval }`; `seededAt` null = a run was cut short (the next seed replaces it). `lastSeed`/`lastRemoval`: `{ at, by, summary }` from the audit log (`by` "server command" for the CLI). |
| POST | `/api/platform/demo/remove` | `{ confirm: "REMOVE", product? }` | `{ businesses, rows, accounts, accountsKept }`; 400 on `confirm` unless it is exactly `REMOVE`. Deletes every demo business (or one product's) with every row whose `tenant_id` is theirs (all tables, found from the model), the branch groups they head, and the accounts the seeder made (`users.is_demo`) that no real business row or admin role points at. The platform audit log (`audit_logs`) is kept, the demo businesses' rows included (a clinic's own record-access log goes with it). Files the demo businesses stored (`stored_files` keys and their rows' storage key columns: logos, signatures, photos, attachments, results, product images, ...) are deleted from storage after the database commit, best effort (a failure is logged). **409** `demo_in_use`, nothing removed, when a branch group headed by a demo business has a real (non-demo) branch, or when a real business's row points at a demo row through a cascading foreign key (the message names them); detach or delete those first. Audited as `demo.remove`. |

What a demo business is left out of (all server-side):
- Overview (business counts, paying, MRR, course fees, short-let commission and boosts), Plans (subscriber and comp counts), Payments and its CSV, the report builder (every measure).
- Email campaigns (audience and counts), the SMS businesses list; SMS credit adjust and buy answer 409 `demo_business`; it never queues texts.
- Plan checkout and bank-transfer claims answer 409 `demo_business`; plan-ending reminders skip it.
- Partner leads are never made from a demo business's listing.
- Email: the dispatcher marks its outbox rows `Suppressed` (error "Not sent: demo business.") except sign-in and account codes
  (`otp`, `email.change_code`, `email.changed`, `password.reset`, `password.changed`, `admin.code`); any address on a `.invalid` domain
  (bulk demo people use `@demo.linksuite.invalid`) is always `Suppressed`. In-app notifications are still made. `Suppressed` is a new
  outbox status (not counted as failed on Health or the overview).
- Errors are still recorded and alerted: a crash on demo data is a real bug.

### Bot protection (SuperAdmin; Cloudflare Turnstile)

A Cloudflare Turnstile check on the public forms, off until a super admin saves both keys and switches it on. The secret key is entered
here only (never in code or env), stored encrypted with the platform's data-protection key, and never returned by any API.

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/settings/bot-protection` | | `{ enabled, siteKey, secretConfigured, updatedAt, updatedByName }` |
| PUT | `/api/platform/settings/bot-protection` | `{ enabled, siteKey, secretKey }` | the same shape. `secretKey` null or empty keeps the stored secret. 400 on `siteKey` / `secretKey` when switching on without one (or a key with spaces, or over 200 characters). Audited as `bot_protection.update` (before/after: `enabled`, `siteKey`, `secretConfigured`, `secretReplaced`; never the secret). A save takes effect at once on the saving server, within 30 seconds elsewhere. |
| GET | `/api/public/bot-protection` (no token) | | `{ enabled, siteKey }` (`siteKey` null while off); `Cache-Control: public, max-age=300`. The web apps render the widget only when `enabled`. |

**Protected routes.** While on, these read the token from header `X-Turnstile-Token` (or a `turnstileToken` field in the JSON body) and
verify it with `https://challenges.cloudflare.com/turnstile/v0/siteverify` (secret, response, remoteip = the client IP). The token must
pass and its `hostname` must be one of LinkSuite's hosts (`App:PublicHosts`, each covering its subdomains; default: the hosts of the
web app URLs). Otherwise **400** `{ code: "bot_check_failed", detail: "Please complete the check and try again." }`; the client resets
the widget and the person tries again. A token is single-use; nothing is cached.
- Always: `POST /api/auth/signup`, `/api/auth/{learner,parent,patient,seeker}/signup`, `/api/auth/otp/request`,
  `/api/auth/password/forgot`, `/api/public/book/{slug}/bookings`, `/api/public/bookings/{token}/review`,
  `/api/listings/{id}/report`, `/api/listings/{id}/enquiries`, `/api/projects/{id}/enquiries`, `/api/school-demo-requests`.
- OrderLink orders, `POST /api/public/stores/{slug}/orders`: always, except when the request's `Origin` is that store's own live custom
  domain (a widget registered for LinkSuite's hosts can't run there); the public-write rate limit still applies.
- Logins, `POST /api/auth/login`, `/api/auth/{learner,parent,patient,seeker}/login`, `/api/school/{slug}/student-login`: only after a
  failed attempt (wrong password, unknown account, locked out) for the same email (student: school + admission number) or from the
  same IP in the last 15 minutes (kept in memory per server). A failed login's 400 then carries `botCheckRequired: true`, and the
  login form renders the widget.
- **Fail open.** When siteverify can't be reached (3-second timeout, network error, 5xx), the request is allowed and the API logs a
  warning ("Turnstile siteverify could not be reached"), so an outage at Cloudflare never locks anyone out.

**Setting it up.** Cloudflare dashboard → Turnstile → Add widget → hostname `linksuite.brosync.ng` (covers the subdomains) → widget
mode Managed → create; copy the Site Key and the Secret Key → admin console → Bot protection → paste both → switch on → Save.

### Admins (SuperAdmin)
| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/platform/admins` | | `[{ id, userId, name, email, role, addedAt, addedByName }]` |
| POST | `/api/platform/admins` | `{ email, role }` | admin; 400 on `email` "Enter the email of the account to add." when it's missing; 404 if no account with that email (they sign up first, as a seeker/learner or any product); 409 if already an admin. Emails them. |
| PUT | `/api/platform/admins/{id}` | `{ role }` | admin; 409 when demoting the last SuperAdmin |
| DELETE | `/api/platform/admins/{id}` | | 204; 409 for the last SuperAdmin. Ends all of the admin's console sessions. |

Role changes and removals run in a transaction that first takes a Postgres advisory lock (`pg_advisory_xact_lock`), then loads,
checks and saves. Two super admins demoting or removing each other at the same moment therefore run one after the other, and the
second gets 409 "There must always be at least one super admin…".

### Recovery

If nobody can get into the console (every super admin lost, or a config admin removed), someone with access to the server runs:

```
dotnet Saas.Api.dll admin grant <email> <SuperAdmin|Moderator|Finance|Support>
```

It makes that account an active admin with the role (restoring a removed one) and exits instead of starting the API. The account must
already exist (sign up first); the command never creates logins. Exit codes: 0 granted, 1 no account with that email, 2 bad command
(prints the usage). Audited as `admin.grant_cli`. The admin then signs in to the console as usual, with their password and an emailed code.

If an admin has lost their phone and their recovery codes and no other super admin can reset it in the console:

```
dotnet Saas.Api.dll admin reset-totp <email>
```

It removes that account's authenticator app and recovery codes (exit 0; also 0 with a note when there was none), 1 when no account uses
the email, 2 for a bad command. Audited as `admin.totp_reset_cli`. The admin then signs in with their password and an emailed code, and
sets up a new app on the Security page (straight away if every admin must have one). On the VPS:
`docker compose -f docker-compose.vps.yml exec -T api dotnet Saas.Api.dll admin reset-totp <email>`.

## In-app notifications (`/api/me/notifications`)

Shared with every product; SchoolLink is the first to write them. Any signed-in token (staff, parent, student, seeker, learner)
reads its own rows. A business token (including support view) is scoped to that business; a customer token (`tenant` null) sees
every row for that user. Support view can list them but must not mark them read (writes are refused as usual).

| Method | Path | Returns |
|---|---|---|
| GET | `/api/me/notifications?unread=&page=` | `Paged<{ id, product, kind, title, body, link, tenantId, createdAt, readAt }>` newest first, 20 a page |
| GET | `/api/me/notifications/unread-count` | `{ count }` (capped at 99; the UI shows 9+) |
| POST | `/api/me/notifications/{id}/read` | 204. 404 for someone else's row |
| POST | `/api/me/notifications/read-all` | 204 |

`link` is an app path (`/app/messages/…`, `/parent/fees`, `/student/results`). Read notifications older than 90 days and unread
older than 180 days are deleted by the school job. Full SchoolLink routes: `docs/SCHOOL_API.md`.

**CareLink.** Clinic staff use this feed as it is (`care.patient_waiting`, `care.critical_vital`, `care.missed_dose`,
`care.low_deposit`, `care.emergency_access`, payment alerts, import results, portal links). Patient portal accounts do **not**: a
customer token here sees every product's and every clinic's rows, so care-web's portal reads the per-patient feed
`GET /api/care-portal/patients/{id}/notifications` (this account, this clinic, this patient) and marks items read one by one with
`POST /api/me/notifications/{id}/read` (never `read-all`, which would also mark other clinics' and products' rows). Patient notice links
are `/portal/...?patient={id}`. No notice carries a diagnosis, a result or a drug name. Full routes: `docs/CARE_API.md`.

## Push notifications (`/api/me/push`, Wave 4 PWA)

Every product's web app is installable (manifest, icons, a service worker with an offline page) and can turn on Web Push for the
signed-in user on that browser. Any signed-in token may use these routes; support view can read but not subscribe.

| Method | Path | Returns |
|---|---|---|
| GET | `/api/me/push` | `{ enabled, publicKey, subscriptions: [{ id, product, endpoint, createdAt, lastSentAt }] }`. `enabled` false (and `publicKey` null) when the server has no VAPID keys |
| POST | `/api/me/push/subscriptions` | Body `{ product, endpoint, keys: { p256dh, auth } }` (`PushSubscription.toJSON()` plus the product code). Upserts by endpoint: a browser belongs to whoever subscribed it last. 400 with field errors (`product`, `endpoint`, `keys.p256dh`, `keys.auth`); 503 when push is not set up; 403 for support view |
| POST | `/api/me/push/subscriptions/remove` | Body `{ endpoint }`. 204; 404 when it is not this user's |

- `product` is a product code (`whatsapp-orders`, `invoices`, `bookings`, `courses`, `property`, `school`, `care`). A push goes to the
  user's subscriptions for the notification's product only, so a SchoolLink notification never pops up from the CareLink app.
- `endpoint` must be `https` on a browser push service (FCM, Mozilla, Apple, Windows), default port: the API calls it, so any other
  host is refused. At most 10 browsers per user (the oldest is dropped). The apps remove the browser's subscription on sign-out.
- What is pushed: every in-app notification (`InAppNotifications.Add` queues it next to the feed row) and OrderLink's new orders
  (to the store owners, link `/dashboard/orders/{id}`). Rows go into the `web_push_messages` outbox in the event's transaction; the push
  dispatcher sends them every 5 seconds (job name `push`), skips users with no subscription for the product, drops messages older
  than 6 hours, deletes subscriptions the push service says are gone (404/410) or that failed 10 times in a row, retries a message
  5 times, and purges outbox rows after 3 days.
- **CareLink** pushes carry the notice title and the fixed body "Open CareLink to see the details." (no clinical detail on a lock
  screen, and none stored in the outbox).
- Payload (what `sw.js` shows): `{ title, body, link, tag }`; tapping opens `link` (an app path) in the app.

## Support view in the product apps

Every product web app (OrderLink 3700, InvoiceLink 3800, BookLink 3900, LearnLink 4000, PropertyLink 4100, SchoolLink 4200, CareLink 4400) has a `/support` page:
1. Read `token` from `location.hash` (`#token=…`), then remove the hash with `history.replaceState`.
2. Store the session in **sessionStorage** only (this tab), as a session whose `tenant` comes from `GET /api/me` with that token; no
   refresh token. Redirect to the app's dashboard.
3. While the token has claim `ro=1`, show a fixed banner on every signed-in page: "Viewing as support (read only). Ends at 14:32." with
   an "End view" button that calls `POST /api/support-view/end` with the token (204), then clears the session and closes the tab.
   Hide or disable sign-out, business switching and billing actions.
4. Bank account numbers are masked as `••••1234` in a support view (property payout account, course academy payout account, and
   the payouts list). The console's Finance payout queue shows them in full.
5. Any write returns 403 "Support view is read only." — show it as a normal error toast; nothing else to handle.
   `POST /api/support-view/end` is the only write a support-view token may make (403 with any other token).
6. When the view ends (401: expired, or ended from the banner or the console), show "Support view ended" instead of the login form.
7. CareLink: a support view never has clinical access. Clinical reads return 403 "Only doctors and nurses can see clinical notes.", the
   patient access log and patients' portal invites and links return 403, and the patient portal (`/portal`) refuses the support token.

Customers see support views of their business: `GET /api/account/activity` (any member) →
`[{ sessionId, adminName, reason, startedAt, endsAt, endedAt }]` (last 90 days). `endsAt` is when the view would have expired;
`endedAt` is when it was ended early, or null. Each product app's settings page shows it as "Account activity".
