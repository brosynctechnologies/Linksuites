# Pay as you go for SchoolLink and CareLink (design)

Approved in conversation on 2026-12-04. Owner answers: per term for SchoolLink; prepay with top-ups; CareLink charges per staff plus
per patient; pay as you go is an extra option next to the fixed plans.

## Goal

A school or clinic can pay for the people it actually has instead of buying a fixed plan. It prepays for its headcount for a
period; adding people beyond what is paid for asks for a top-up that charges only for the extra people. The platform admin sets
the prices and decides which features pay as you go includes.

## Model

Pay as you go is one extra plan per product, code `payg`, name "Pay as you go", with a new pricing kind:

- `Plan.Pricing` (new): `Fixed` (every existing plan) or `PerPerson`.
- `Plan.UnitPrices` (new, `Dictionary<string, long>`, minor units): the price per person per period for each counted unit.
  - SchoolLink: `students` = 500_00, `staff` = 2_000_00.
  - CareLink: `staff` = 2_000_00, `patients` = 100_00.
- `Plan.MinimumMinor` (new): the least one period can cost (seeded at 10_000_00). The total is `max(sum(units x price), minimum)`.
- `Plan.PriceMinor` stays 0 for a per-person plan; nothing that reads it for fixed plans changes.
- Limits and Features are the plan's, edited in the existing exhaustive plan editor. The seeded pay-as-you-go plan copies the top
  plan's features and limits; its `students` and `staff` limits are not used (the paid places replace them, below).
- The plan is hidden (`IsHidden`) until admin turns pay as you go on for the product.

A pay-as-you-go subscription is an ordinary `Subscription` row:

- `Limits` snapshot carries the **paid places**: `students` and `staff` for SchoolLink, `staff` and `patients` (monthly allowance)
  for CareLink. These are the business's limits while the period runs, exactly as a fixed plan's snapshot is today.
- `PriceMinor` snapshot is what was paid; new `UnitPrices` snapshot (json) keeps the per-person prices of that period so a top-up
  in the same period uses them even if admin changes prices.

## Periods

- SchoolLink: the school's current term (`Term.IsCurrent`), from payment until `Term.EndDate` end of day (Africa/Lagos). No
  current term, or a term ending within 14 days: a period of 4 months from payment, and the page says so.
- CareLink: one calendar month from payment.
- Each branch of a multi-branch group is its own business and pays for its own people.
- The existing 7-day and 1-day reminders, the "plans don't renew themselves" rule and the fall-back to the free plan when a period
  ends unpaid all apply unchanged.

## Counting

- SchoolLink students: active students (not graduated, withdrawn or left). Staff: active memberships of any staff role, the
  owner excluded.
- CareLink staff: active memberships, the owner excluded. Patients: distinct patients with a visit, appointment check-in or
  admission in the period.
- One `HeadcountService.CountAsync(tenantId, product, from, to)` gives all counts; billing, limits and admin use it.

## Paying

From the business's billing page (school-web, care-web), next to the plans:

1. **Start or renew**: the page shows the current counts and the price. SchoolLink buys places = current students and staff;
   CareLink buys staff = current staff and a patient allowance the clinic chooses (prefilled with last month's patients seen, at
   least 1), plus any **patient overage** carried from the previous month (below). The business may buy more places than it has
   now; never fewer than it has.
2. **Top up** during a running period: choose extra students or staff (CareLink: staff or patients). Price = extra x the
   period's snapshot unit price, full price whatever is left of the period. Paying raises the paid places on the same
   subscription; the period end does not move.

Both use the existing checkout: Paystack, OPay and bank transfer with admin confirmation; the server computes every amount; the
webhook and the verify/recheck path are idempotent (a payment raises places once). A top-up is a `Payment` linked to the
subscription with kind `TopUp` and the place counts it buys; a start or renewal creates the subscription as today.

## Limits while the period runs

- Adding a student (single, import, admission) or staff member (invite, role change into a staff role) beyond the paid places is
  refused with 402 `plan_limit` and the reason `places_full`, `{ unit, paid, used, needed }`, so the page can offer "Top up N
  places". An import that would cross the line is refused whole, saying how many places it needs.
- Removing people never refunds and never lowers paid places; the next period is priced on the headcount then.
- CareLink patients are **never blocked**. Patients seen beyond the allowance are counted; the clinic sees a notice ("12 patients
  over your allowance this month; they are added to next month's payment"). The overage is snapshotted when the month ends into
  the next renewal's price (`patients_overage` x the ended period's unit price), shown as its own line. A clinic that does not
  renew keeps the overage owed: it is shown on the billing page and added to the next pay-as-you-go payment, whenever that is.

## Admin console

A "Pay as you go" section on each of SchoolLink's and CareLink's plan pages in admin-web:

- On or off for the product (shows or hides the plan; turning it off never ends running periods).
- Unit prices and the minimum, in naira. Changes apply from each business's next payment.
- Special rates for a named business (`payg_rates` table: tenant, unit prices, minimum, note, set by, at): they replace the
  product's prices for that business from its next payment. Listed and removable.
- A list of pay-as-you-go businesses: period end, paid places vs. current counts per unit, patient overage, last payment.
- Features and limits: the existing plan editor on the `payg` plan; feature switches apply as for any plan.
- Every change is audited.

## Rules that do not change

- Demo businesses are never charged: checkout and top-up refuse with 409 `demo_business`; demo businesses are seeded on comps.
- Payments, MRR and reports count pay-as-you-go payments like any plan payment (MRR: the period's price spread per month).
- Comps (admin gives a plan free) work for the pay-as-you-go plan too: admin chooses the places.

## Testing

Integration tests, written first:

- Price: counts x unit prices, minimum applied, business special rates win, snapshot prices used for top-ups after a price change.
- Period: ends at the current term's end; 4 months with no term or a term ending within 14 days; CareLink one month.
- Limits: the 1st student over paid places is refused with `places_full`; an import crossing the line is refused whole; a top-up
  payment raises places once even when the webhook and verify both arrive; the period end does not move.
- CareLink: patients over the allowance are never refused; overage carried into the next renewal's price.
- Admin: switch on/off hides the plan; price changes don't touch running periods; special rates; audit rows.
- Demo refusal; reminders and free-plan fallback unchanged; MRR counts it.
