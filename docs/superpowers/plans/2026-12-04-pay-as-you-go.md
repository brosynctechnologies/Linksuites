# Pay as you go (SchoolLink, CareLink) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Schools and clinics can prepay per person (students/staff per term; staff plus a patient allowance per month) and top up places, with prices and rules set from the admin console.

**Architecture:** Pay as you go is one hidden-until-enabled `payg` plan per product with `Pricing = PerPerson` and per-unit prices. A purchase is an ordinary `Payment` (Purpose `payg` or `payg_topup`, places in Metadata) confirmed by the existing claim-once confirmation in `BillingService`; confirming creates or raises a `Subscription` whose `Limits` snapshot holds the paid places, so the existing limit checks (`EnsureCanAddAsync`) enforce them. A small `PaygService` quotes prices and periods; `HeadcountService` counts people.

**Tech Stack:** ASP.NET Core 10, EF Core + PostgreSQL (snake_case), xUnit integration tests (`api/tests/Saas.IntegrationTests`), Next.js 16 (school-web, care-web, admin-web; `cacheComponents` on).

**Spec:** `docs/superpowers/specs/2026-12-04-pay-as-you-go-design.md`

## Global Constraints

- Seeded prices (minor units, NGN): SchoolLink `students` 500_00, `staff` 2_000_00 per term; CareLink `staff` 2_000_00, `patients` 100_00 per month; minimum 10_000_00 per period for both.
- Period total = `max(sum(places x unit price) + overage, minimum)`; every amount computed on the server.
- SchoolLink period: payment time to the current term's `EndDate` 23:59:59 Africa/Lagos; no current term, or one ending within 14 days, gives 4 months. CareLink: one calendar month.
- Places bought never fewer than the current count; top-up price = extra x the running period's snapshot unit price, full price, period end unchanged.
- CareLink patients are never refused; overage = max(0, patients seen in an ended pay-as-you-go month - allowance) x that month's patient price, added to the next pay-as-you-go payment.
- Staff places use the existing `LimitKeys.TeamSeats`; students `LimitKeys.Students`; new `LimitKeys.Patients = "patients"` (allowance, never enforced).
- Demo businesses: 409 `demo_business` on every pay-as-you-go checkout and top-up.
- No route segment configs in Next.js (`export const revalidate` etc. break `cacheComponents`). Don't run `next build`; check with `npx next typegen`, `npx tsc --noEmit`, `npx eslint .`.
- Write C# containing "\n" only with the Edit/Write tools. Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

- A payment started at old prices and confirmed after admin changed prices: confirmation must use the amount and places frozen in the payment's Metadata, never recompute. (Test in Task 4.)
- Renewing while a period still runs (early renewal): the new period starts at the running period's end, not now, so paid time is never lost. (Test in Task 4.)
- A student restored from "left" or "withdrawn" back to active, and a staff role change into a staff role, count against places like an add. (Test in Task 5.)
- A school whose current term ended yesterday but no new term is marked current: the quote must use 4 months, not a period in the past. (Test in Task 3.)
- A branch of a multi-branch group: its places are its own; the head office's pay-as-you-go subscription never raises a branch's limits. (Test in Task 5.)

---

### Task 1: Data model, migration and seeded plans

**Files:**
- Modify: `api/src/Saas.Domain/Core/Billing.cs` (Plan, Subscription; new `PlanPricing` enum, new `PaygRate` entity)
- Modify: `api/src/Saas.Application/Billing/PlanService.cs` (`LimitKeys.Patients`)
- Modify: `api/src/Saas.Infrastructure/Persistence/Support.cs` (seed `payg` plans), the AppDbContext `DbSet<PaygRate>` and `IAppDbContext`
- Create: migration `PayAsYouGo` (`dotnet ef migrations add PayAsYouGo --project src/Saas.Infrastructure --startup-project src/Saas.Api`)
- Test: `api/tests/Saas.IntegrationTests/PaygModelTests.cs`

**Interfaces:**
- Produces: `enum PlanPricing { Fixed, PerPerson }`; `Plan.Pricing`, `Plan.UnitPrices : Dictionary<string,long>`, `Plan.MinimumMinor : long`; `Subscription.UnitPrices : Dictionary<string,long>?`, `Subscription.OverageSettledAt : DateTimeOffset?`; `class PaygRate : Entity { Guid TenantId; string Product; Dictionary<string,long> UnitPrices; long MinimumMinor; string? Note; Guid SetByUserId; }` (one row per tenant+product, unique); `PaygUnits` static class with `Students = LimitKeys.Students`, `Staff = LimitKeys.TeamSeats`, `Patients = LimitKeys.Patients`.

- [ ] **Step 1: Write the failing test** `Payg_plans_are_seeded_hidden_with_the_spec_prices`: for `Products.School` the plan with Code `payg` exists, `Pricing == PerPerson`, `IsHidden`, `UnitPrices == { students: 50_000, team_seats: 200_000 }`, `MinimumMinor == 1_000_000`, `PriceMinor == 0`, `Interval == Term`, Features equal the top school plan's; for `Products.Care`: `{ team_seats: 200_000, patients: 10_000 }`, `Interval == Month`. Second test `Existing_plans_are_fixed`: every non-payg plan has `Pricing == Fixed`.
- [ ] **Step 2:** Run `dotnet test --project tests/Saas.IntegrationTests -- --filter-class "*PaygModelTests"`. Expected: FAIL (does not compile: `Pricing` missing).
- [ ] **Step 3:** Add the fields, enum, entity (jsonb for dictionaries, as `Limits` is), DbSet, unique index `(tenant_id, product)` on `payg_rates`; seed the two plans in `Support.cs` the way the existing plans are seeded (idempotent: insert when missing, never overwrite admin edits); add the migration. Default `Pricing` column value `Fixed`.
- [ ] **Step 4:** Run the test class, then `dotnet ef migrations has-pending-model-changes ...`. Expected: PASS; "No changes have been made to the model".
- [ ] **Step 5:** Commit `Pay as you go: plan pricing kind, unit prices, special rates table, seeded hidden plans`.

### Task 2: Headcount

**Files:**
- Create: `api/src/Saas.Application/Billing/HeadcountService.cs`
- Test: `api/tests/Saas.IntegrationTests/HeadcountTests.cs`

**Interfaces:**
- Produces: `sealed record Headcount(int Students, int Staff, int PatientsSeen)`; `HeadcountService.CountAsync(Guid tenantId, string product, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) -> Task<Headcount>` (ignores query filters; tenant explicit).

- [ ] **Step 1: Failing tests:** `School_counts_active_students_and_staff_without_the_owner` (3 active, 1 withdrawn, 1 graduated students; owner + 2 staff memberships, 1 suspended membership -> `Students 3, Staff 2`); `Care_counts_staff_and_distinct_patients_seen_in_the_window` (patient A two visits, patient B a checked-in appointment, patient C an admission, patient D a visit before `from` -> `PatientsSeen 3`; a booked-but-not-checked-in appointment does not count).
- [ ] **Step 2:** Run the class. Expected: FAIL (type missing).
- [ ] **Step 3:** Implement with the same "active" definitions `SchoolCore` (students) and `TeamService` (seats) already use, so the count matches what the limit checks count.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: headcount service`.

### Task 3: Quotes and periods

**Files:**
- Create: `api/src/Saas.Application/Billing/PaygService.cs` (quote part)
- Test: `api/tests/Saas.IntegrationTests/PaygQuoteTests.cs`

**Interfaces:**
- Consumes: `HeadcountService.CountAsync`.
- Produces: `sealed record PaygLine(string Unit, int Places, long UnitPriceMinor, long AmountMinor)`; `sealed record PaygQuote(string Product, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, bool FallbackPeriod, IReadOnlyList<PaygLine> Lines, long OverageMinor, int OveragePatients, long MinimumMinor, long TotalMinor, Dictionary<string,long> UnitPrices, Guid? OverageFromSubscriptionId)`; `PaygService.QuoteAsync(Guid tenantId, string product, PaygPlaces? wanted, DateTimeOffset now, CancellationToken ct) -> Task<PaygQuote>` where `record PaygPlaces(int? Students, int? Staff, int? Patients)`; `PaygService.RatesForAsync(Guid tenantId, string product, ct) -> Task<(Dictionary<string,long> UnitPrices, long MinimumMinor)>` (special rate wins over the plan); `PaygService.PeriodEndAsync(Guid tenantId, string product, DateTimeOffset start, ct) -> Task<(DateTimeOffset End, bool Fallback)>`.

- [ ] **Step 1: Failing tests:**
  - `School_quote_is_places_times_prices_to_the_term_end`: 300 students, 25 staff, current term ending in 60 days -> lines 300 x 50_000 and 25 x 200_000, total 20_000_000, `PeriodEnd` = term EndDate 23:59:59 Lagos, `FallbackPeriod false`.
  - `Minimum_applies`: 5 students, 1 staff -> total 1_000_000.
  - `No_current_term_or_a_term_ending_within_14_days_gives_4_months` (also a term that ended yesterday still flagged current) -> `PeriodEnd == start.AddMonths(4)`, `FallbackPeriod true`.
  - `Wanted_places_below_the_count_are_raised_to_the_count`: wanted students 10 with 30 active -> line places 30.
  - `Special_rate_wins`: a `PaygRate` with students 30_000 -> line price 30_000 and its minimum.
  - `Care_quote_prefills_the_patient_allowance_from_last_month` (12 patients seen last calendar month, no wanted -> patients 12; nothing seen -> 1) and `Care_overage_from_an_ended_unsettled_month_is_added`: ended payg subscription with allowance 10, `UnitPrices.patients 10_000`, 14 seen in its period -> `OveragePatients 4`, `OverageMinor 40_000`, `OverageFromSubscriptionId` = it; a settled one adds nothing.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. Period start for a quote is `now`, or the running pay-as-you-go period's end when one is running (early renewal).
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: quotes, periods, special rates, patient overage`.

### Task 4: Buying, top-ups and confirmation

**Files:**
- Modify: `api/src/Saas.Application/Billing/PaygService.cs` (checkout/transfer/top-up)
- Modify: `api/src/Saas.Application/Billing/BillingService.cs` (confirmation branch for Purpose `payg` / `payg_topup`; refuse `payg` in the fixed-plan `CheckoutAsync`/`ClaimTransferAsync`)
- Modify: `api/src/Saas.Api/Endpoints/CoreEndpoints.cs` (billing group)
- Test: `api/tests/Saas.IntegrationTests/PaygPurchaseTests.cs`

**Interfaces:**
- Consumes: `QuoteAsync`, `RatesForAsync`, `PeriodEndAsync`.
- Produces routes (owner/admin of a School or Care business):
  - `GET /api/billing/payg` -> `PaygStatusDto(bool Enabled, PaygQuote Quote, PaygRunningDto? Running)` with `PaygRunningDto(Guid SubscriptionId, DateTimeOffset PeriodEnd, Dictionary<string,long> Paid, Headcount Used, int PatientsOver)`.
  - `POST /api/billing/payg/checkout` body `PaygPlaces` -> existing `CheckoutResult`; `POST /api/billing/payg/transfer` body `PaygPlaces` -> `PendingTransferDto`.
  - `POST /api/billing/payg/topup/checkout` and `/topup/transfer`, body `PaygPlaces` (extra places only, each >= 0, sum > 0).
- Payment Metadata (frozen at checkout, read at confirmation): `planId`, `places.students|places.team_seats|places.patients`, `unit.<key>` prices, `periodStart`, `periodEnd`, `overageSub` (optional), `subscriptionId` (top-up only).

- [ ] **Step 1: Failing tests:**
  - `Paying_creates_a_subscription_whose_limits_are_the_places` (Paystack fake gateway as in `PlanReminderTests`/`BillingTests`): limits `students 300`, `team_seats 25`, `PriceMinor` = total, `UnitPrices` snapshot, period end = quote's.
  - `Webhook_and_verify_both_arriving_raise_places_once` for a top-up of 20 students: `students` 320 after both, one payment Succeeded.
  - `Top_up_uses_the_running_periods_prices_and_keeps_its_end`: admin raises students price to 80_000 after the purchase; top-up 10 costs 500_000; `CurrentPeriodEnd` unchanged.
  - `Confirmation_uses_the_frozen_amount_and_places`: checkout at 50_000, price changed before confirm -> subscription `UnitPrices.students == 50_000`.
  - `Early_renewal_starts_when_the_running_period_ends`.
  - `Renewal_settles_the_patient_overage` (care): the ended subscription's `OverageSettledAt` set on confirm, not before.
  - `Disabled_payg_and_demo_are_refused`: plan hidden -> 409 `payg_off`; demo tenant -> 409 `demo_business`; a non-owner staff -> 403; a fixed-plan checkout with PlanCode `payg` -> 400.
  - `Bank_transfer_confirmed_by_admin_raises_places` through the existing admin confirm route.
  - `Payg_period_gets_the_usual_reminders_and_falls_back_to_free`: a paid payg period ending in 6.5 days gets the `plan.ending` email from `PlanReminderJobs`; after it ends, `GetCurrentPlanAsync` returns the free plan's limits.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. Confirmation reuses the existing claim-once `ConfirmPaymentAsync`/`ConfirmTransferAsync` path: after the claim, `payg` creates the subscription (`Snapshot(plan, amount, currency)` then set `Limits` from places, `UnitPrices`, period from Metadata), `payg_topup` adds places to `subscriptionId`'s `Limits` in the same transaction. Mismatch handling stays the existing one.
- [ ] **Step 4:** Run the class plus `BillingTests`, `PlanReminderTests`, `PlanRefundTests` (or the existing billing classes). Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: checkout, transfer, top-ups, claim-once confirmation`.

### Task 5: Place limits

**Files:**
- Modify: `api/src/Saas.Application/Billing/PlanService.cs` (`EnsureCanAddAsync` error detail)
- Modify: `api/src/Saas.Application/School/StudentService.cs` (status change back to active), `.../School/Imports/Importers/StudentImporter.cs`, `.../Team/TeamService.cs` (role change into staff role), `.../School/Imports/Importers/StaffImporter.cs`, `.../Care/Imports/CareStaffImporter.cs` only where a check is missing
- Test: `api/tests/Saas.IntegrationTests/PaygLimitTests.cs`

**Interfaces:**
- Produces: on a pay-as-you-go plan, the 402 `plan_limit` body gains `reason: "places_full"`, `unit` (`students` | `staff`), `paid`, `used`, `needed`. Fixed plans' bodies are unchanged.

- [ ] **Step 1: Failing tests:** `The_first_student_over_the_places_is_refused_with_places_full` (`paid 300, used 300, needed 1`); `An_import_crossing_the_line_is_refused_whole_and_says_how_many_places` (10-row import with 4 places free -> nothing imported, `needed 6`); `Restoring_a_withdrawn_student_counts_as_an_add`; `Inviting_staff_over_the_places_is_refused`; `Care_patients_are_never_refused` (allowance 1, register and see 5 patients -> all succeed; `GET /api/billing/payg` shows `PatientsOver 4`); `A_branch_is_limited_by_its_own_places` (head office on payg 500 students, branch on free plan -> branch limit is the free plan's).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the class plus `SchoolStudentTests`, `SchoolImportTests`, `TeamTests`, `CareStaff*` classes. Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: places enforced with a top-up reason; patients never blocked`.

### Task 6: Admin console API

**Files:**
- Modify: `api/src/Saas.Application/Platform/PlatformManagement.cs` (or new `PlatformPayg.cs` beside it), `api/src/Saas.Api/Endpoints/PlatformEndpoints.cs`
- Modify: comp creation in the platform plans service to accept places for the payg plan
- Test: `api/tests/Saas.IntegrationTests/PaygAdminTests.cs`

**Interfaces:**
- Produces (platform roles that may edit plans today):
  - `GET /api/platform/payg/{product}` -> `PaygSettingsDto(bool Enabled, Dictionary<string,long> UnitPrices, long MinimumMinor, IReadOnlyList<PaygRateDto> Rates, IReadOnlyList<PaygBusinessDto> Businesses)`; `PaygBusinessDto(Guid TenantId, string Name, DateTimeOffset PeriodEnd, Dictionary<string,long> Paid, Headcount Used, int PatientsOver, DateTimeOffset? LastPaidAt)`.
  - `PUT /api/platform/payg/{product}` body `(bool Enabled, Dictionary<string,long> UnitPrices, long MinimumMinor)`; prices > 0, only the product's units, minimum >= 0.
  - `PUT /api/platform/payg/{product}/rates/{tenantId}` body `(Dictionary<string,long> UnitPrices, long MinimumMinor, string? Note)`; `DELETE` same path.
  - Comp: the existing comp route accepts optional `places` for the payg plan and writes them into the comp subscription's `Limits`.

- [ ] **Step 1: Failing tests:** `Turning_payg_on_shows_the_plan_and_off_hides_it_without_ending_running_periods`; `Price_change_does_not_touch_running_periods` (running subscription's `UnitPrices` unchanged; next quote uses the new price); `Special_rate_crud_and_audit` (audit rows for each change); `Business_list_shows_paid_vs_used`; `Validation_rejects_unknown_units_and_zero_prices`; `A_comp_with_places_sets_the_limits`; `Support_role_cannot_change_prices` (403).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement; invalidate `FeatureControlCache` as the plan editor does.
- [ ] **Step 4:** Run the class plus the platform plan-editor tests. Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: admin settings, special rates, business list, comps with places`.

### Task 7: Money views

**Files:**
- Modify: the MRR/overview and payments report queries in `api/src/Saas.Application/Platform/PlatformManagement.cs` and the reports service that sums plan payments
- Test: add to `api/tests/Saas.IntegrationTests/PaygAdminTests.cs`

- [ ] **Step 1: Failing test** `Mrr_counts_a_payg_period_spread_per_month`: a 4-month school period paid 20_000_000 adds 5_000_000 to MRR; a care month paid 1_200_000 adds 1_200_000; a top-up of 400_000 on the school period adds 100_000; demo excluded.
- [ ] **Step 2:** Run. Expected: FAIL (payg PriceMinor 0 reads as 0).
- [ ] **Step 3:** Use the subscription snapshot price plus succeeded `payg_topup` payments over the period length.
- [ ] **Step 4:** Run with `DemoExclusionTests` and the overview tests. Expected: PASS.
- [ ] **Step 5:** Commit `Pay as you go: MRR and reports`.

### Task 8: Business billing pages

**Files:**
- Modify: `school-web/src/app/app/billing/page.tsx`, `school-web/src/lib/plan-payment.ts`, `school-web/src/lib/types.ts`
- Modify: `care-web/src/app/app/settings/page.tsx` (its billing section), `care-web/src/lib/plan-payment.ts`
- Modify: the shared API error handling in each app so a `places_full` 402 shows "You've used all N paid places. Top up M places" linking to billing with the numbers prefilled.

**Interfaces:**
- Consumes: Task 4 routes and `PaygStatusDto`; Task 5's 402 body.

- [ ] **Step 1:** Pay-as-you-go card next to the plans (only when `Enabled`): current counts, price lines, minimum note, period end (and "4 months, as no current term is set" when `FallbackPeriod`), Paystack/OPay/transfer buttons via the existing `plan-payment.ts` helpers; when running: paid vs used per unit and a top-up form (extra places, live total = extra x snapshot price). Care: patient allowance input prefilled; overage line and the "N patients over your allowance this month" notice.
- [ ] **Step 2:** `npx next typegen; npx tsc --noEmit; npx eslint .` in school-web and care-web. Expected: no errors.
- [ ] **Step 3:** Commit `Pay as you go: school and clinic billing pages, top-up prompt on full places`.

### Task 9: Admin console page

**Files:**
- Modify: `admin-web/src/app/(console)/money/plans/page.tsx` (a "Pay as you go" section per product, or a sibling `money/payg/page.tsx` linked from it)

**Interfaces:**
- Consumes: Task 6 routes.

- [ ] **Step 1:** On/off switch, unit prices and minimum in naira (convert to kobo), special rates table with add/edit/remove (business search as on the Features page), businesses list with paid vs used and overage; a link to the `payg` plan in the existing plan editor for features and limits.
- [ ] **Step 2:** `npx next typegen; npx tsc --noEmit; npx eslint .` in admin-web. Expected: no errors.
- [ ] **Step 3:** Commit `Pay as you go: admin console section`.

### Task 10: Docs and full verification

**Files:**
- Modify: `docs/PLATFORM_API.md`, `docs/SCHOOL_API.md` and `docs/CARE_API.md` (or the existing billing doc), `docs/deploy-vps-handoff.md` (pay as you go ships off; admin turns it on)

- [ ] **Step 1:** Document the routes, Metadata keys, the 402 `places_full` body and the admin switch.
- [ ] **Step 2:** `dotnet build --no-incremental` then the full suite `dotnet test` in `api/`. Expected: all pass (demo tests run alone after the main collection).
- [ ] **Step 3:** Commit `Pay as you go: docs`.
