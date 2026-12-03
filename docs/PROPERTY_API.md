# API contract — Property Listing Website (PropertyLink)

Same API and conventions as the other products: camelCase JSON, string enums, money in minor units (kobo), ProblemDetails
(`errors` keyed by camelCase field path, e.g. `costs[0].label`), `402` + `code: "plan_limit"`. Instants are ISO 8601 with offset;
dates `YYYY-MM-DD`; the business time zone is `Africa/Lagos`.

Web app: `property-web`, `http://localhost:4100` (`App:ProductWebUrls.property`). Links the API puts in emails:
`/listings/{agencySlug}/{listingSlug}`, `/agencies/{slug}`, `/agents/{slug}`, `/renew/{token}`, `/trips/{stayId}`,
`/me/viewings`, `/me/searches`, `/studio/listings/{id}`, `/studio/enquiries`, `/studio/viewings`, `/studio/stays`,
`/studio/verification`, `/studio/boosts/{id}` (checkout return for boosts).

## Accounts and tokens

| Who | Sign up / log in | Token |
|---|---|---|
| Agency, solo agent or landlord | `POST /api/auth/signup` `{ fullName, email, password, country: "NG", product: "property", businessName, accountKind?: "Agency"\|"Agent"\|"Landlord" }`; login/otp with `product: "property"` | tenant token (roles Owner/Admin/Staff/Accountant) |
| Seeker / short-let guest | `POST /api/auth/seeker/signup` `{ fullName, email, password }`; `POST /api/auth/seeker/login` `{ email, password }`; refresh `/api/auth/refresh` | seeker token: `AuthResponse.tenant` is **null** |
| Moderator | a seeker (or any) account whose email is in `Platform:AdminEmails` | `user.isPlatformAdmin = true` |

Seeker routes (`/api/me/...`, bookings, reviews) accept any signed-in token. `GET /api/me` returns `{ user, tenant | null }`.

## Plans (`/api/billing`, product `property`)

| Plan | Price/month | Live listings | Listing stays up | Views & lead stats | Team seats | Project pages |
|---|---|---|---|---|---|---|
| Free | ₦0 | 3 | 30 days | — | 1 | — |
| Pro | ₦10,000 | 30 | 60 days | ✓ | 3 | 1 |
| Agency | ₦35,000 | unlimited | 60 days | ✓ | 10 | 10 |

"Live" counts Active + Pending. Limit keys: `listings`, `listing_expiry_days`, `listing_stats`, `team_seats`, `projects` (wave 4; project pages that are Active, Pending or Hidden).

## Enums

- `ListingPurpose`: Rent, Sale, ShortLet. `PricePeriod`: Year, Month (rent), Total (sale), Night (short-let).
- `ListingStatus`: Draft, Pending (moderation), Active, Expired, Rented, Sold, Rejected, Hidden (reported).
- `CostKind`: AgencyFee, LegalFee, Caution, ServiceCharge, Other. A cost label containing "inspection" is refused (400).
- `MediaStatus`: Processing, Ready, Failed. `AgencyKind`: Agency, Agent, Landlord, Developer. `LocationKind`: State, City, Area.
- `EnquiryStatus`: New, Replied, Closed. `InspectionStatus`: Requested, Confirmed, Done, Cancelled, NoShow.
- `StayStatus`: Pending (held 15 min, unpaid), Confirmed, Completed, Cancelled, Expired. `StayCanceller`: Guest, Host.
- `ReportReason`: Fake, AlreadyTaken, WrongPrice, Duplicate, Scam, Other. `VerificationStatus`: Pending, Approved, Rejected.
- `AlertFrequency`: Off, Instant, Daily. `BoostKind`: Featured, Top. `BoostStatus`: Pending, Active, Expired.
- `ReviewBasis`: Enquiry, Inspection, Stay. `ListingEventKind`: View, WhatsApp, Call.

## Public (no sign-in)

| Method | Path | Returns |
|---|---|---|
| GET | `/api/listings?purpose=&location=&type=&minPrice=&maxPrice=&beds=&amenities=pool,parking&verified=true&bbox=w,s,e,n&sort=recommended\|newest\|price_asc\|price_desc&page=&pageSize=` | `SearchResultDto` |
| GET | `/api/listings/{agencySlug}/{listingSlug}` | `ListingDetailDto` (Active only; 404 otherwise) |
| POST | `/api/listings/{id}/events` `{ kind }` | 204. Call on page view (`View`) and on WhatsApp/call button taps. |
| POST | `/api/listings/{id}/enquiries` `{ name, phone, email?, message? }` | 204 (rate limited; sends the token's user id if signed in) |
| POST | `/api/listings/{id}/report` `{ reason, details? }` | 204; 409 "You've already reported this listing…" if this user (or, signed out, this IP) already reported it, including two reports sent at the same moment. Signed-out reporters are stored as an HMAC of their IP (keyed with the server secret), so the stored value can't be reversed by hashing every IP. |
| GET | `/api/listings/{id}/inspection-times` | `string[]` of instants (next 14 days, ≥ 2 h ahead) |
| GET | `/api/listings/{id}/availability?from=&to=` | `{ booked: [{ start, end }], blocked: [{ start, end }] }` (end exclusive) |
| POST | `/api/listings/{id}/stay-quote` `{ listingId, checkIn, checkOut, guests }` | `{ nights, nightlyMinor, subtotalMinor, cleaningMinor, totalMinor, currency }` or 400/409 |
| GET | `/api/listings/renew/{token}` | `{ title, status, expiresAt, note }` without renewing, so the `/renew/{token}` page can show the listing and ask first. 400 on `token` if invalid or expired. |
| POST | `/api/listings/renew/{token}` | `{ title, status, expiresAt, note }` (renews; the renew link in expiry emails) |
| GET | `/api/locations?parent={slug}` | `LocationDto[]` (no parent = the 37 states) |
| GET | `/api/areas/{slug}` | `AreaGuideDto` (any location: state, city or area) |
| GET | `/api/agents/{slug}` | `AgentPageDto` |
| GET | `/api/agencies/{slug}` | `AgencyPageDto` |

Prices (Wave 2): `minPrice`/`maxPrice` and the `price_asc`/`price_desc` sorts compare rents on a yearly basis, so a monthly rent counts
as twelve months (₦1.5m a month is ₦18m on that scale). Short-lets compare the nightly price and sales the total. Saved-search alerts
use the same rule.

Errors: unknown `location` → 404; malformed `bbox` (not 4 finite numbers, out of range, w ≥ e or s ≥ n; `NaN` and `Infinity` are refused) → 400 on `bbox`; `minPrice > maxPrice` → 400; unknown `type`/`amenities` → 400.

```ts
LocationDto { id, name, slug, kind, parentSlug, lat, lng }
ListingCardDto { id, title, slug, agencySlug, agencyName, verified, purpose, typeName, priceMinor, currency, pricePeriod, bedrooms,
  bathrooms, sizeSqm, areaName, cityName, coverUrl, photoCount, featured, top, lat, lng, publishedAt }
SearchResultDto { items: Paged<ListingCardDto>, pins: [{ id, lat, lng, priceMinor, pricePeriod, slug, agencySlug }] (≤ 500; link a pin to `/listings/{agencySlug}/{slug}`), location: LocationDto | null }
Paged<T> { items: T[], page, pageSize, total }
ListingDetailDto { id, title, slug, description, purpose, type: { name, slug }, breadcrumb: LocationDto[] (state → city → area),
  address, lat, lng, priceMinor, currency, pricePeriod, bedrooms, bathrooms, toilets, sizeSqm, furnished, tourUrl, videoUrl,
  photos: [{ thumbUrl, cardUrl, fullUrl, width, height }], costs: [{ kind, label, amountMinor }], moveInTotalMinor,
  amenities: [{ name, slug }], shortLet: { cleaningFeeMinor, minNights, maxGuests, checkInTime, checkOutTime, houseRules } | null,
  agent: AgentCardDto, agency: AgencyCardDto, publishedAt, lastConfirmedAt, similar: ListingCardDto[] }
AgentCardDto { id, displayName, slug, photoUrl, phone, whatsApp, verified, ratingAverage, ratingCount }
AgencyCardDto { id, name, slug, kind, logoUrl, verified, phone }
AgentReviewDto { id, userName, rating, comment, basis, createdAt }
AgentPageDto { agent: AgentCardDto, bio, licenceNo, agency: AgencyCardDto, listings: ListingCardDto[], reviews: AgentReviewDto[] }
AgencyPageDto { agency: AgencyCardDto, bio, address, agents: AgentCardDto[], listings: ListingCardDto[], ratingAverage, ratingCount }
AreaGuideDto { location, breadcrumb, areas: LocationDto[] (children), activeCount, rentByBedrooms: [{ bedrooms (5 = 5+), medianMinor, count }]
  (yearly rents), medianSaleMinor | null, medianNightlyMinor | null, latest: ListingCardDto[] (8) }
```

`moveInTotalMinor` = price + every cost (for rent: first year/month plus fees). Photos: `thumbUrl` 400 px, `cardUrl` 960 px,
`fullUrl` 1920 px wide WebP, watermarked with the agency name (except thumbnails).

## Seekers (any signed-in token)

| Method | Path | Body / returns |
|---|---|---|
| GET | `/api/me/saved-listings` | `ListingCardDto[]` (still-live ones) |
| POST / DELETE | `/api/me/saved-listings/{listingId}` | 204 (POST is idempotent) |
| GET | `/api/me/saved-searches` | `SavedSearchDto[]` |
| POST / PUT | `/api/me/saved-searches[/{id}]` `{ name, filter: ListingFilter, frequency }` | `SavedSearchDto` (max 20; unknown location/type/amenity → 400) |
| DELETE | `/api/me/saved-searches/{id}` | 204 |
| GET | `/api/me/enquiries` | `[{ id, listingId, listingTitle, listingUrl, agencyName, message, status, createdAt }]` |
| POST | `/api/listings/{id}/inspections` `{ at, phone?, notes? }` | `InspectionDto`; 400 if `at` isn't an offered time, `phone` is over 30 characters or `notes` over 1,000; 409 if just taken, 403 on own listing |
| GET | `/api/me/inspections` | `InspectionDto[]` |
| POST | `/api/me/inspections/{id}/cancel` | 204 |
| POST | `/api/stays` `{ listingId, checkIn, checkOut, guests, phone? }` | `{ stayId, authorizationUrl, totalMinor, holdExpiresAt }`; 400 if `phone` is over 30 characters; 409 "Those dates were just booked"; 503 while online payment is off in Payment settings, or the chosen provider has no keys on the server |
| POST | `/api/stays/{id}/verify` `{ reference }` | `MyStayDto` (the checkout returns to `{web}/trips/{stayId}?reference=…`; for OPay the API puts the reference in the return URL, and a guest who cancels comes back with `&cancelled=1`). Asks the stay's own provider. |
| POST | `/api/stays/{id}/cancel` | `MyStayDto` |
| GET | `/api/me/stays` | `MyStayDto[]` |
| POST | `/api/agents/{slug}/reviews` `{ rating 1-5, comment? }` | `AgentReviewDto`; 403 unless the user enquired ≥ 24 h ago, had a Done viewing or a Completed stay with this agent (and isn't in the agency); 409 if already reviewed |
| POST | `/api/reviews/{id}/report` | 204 (hides the review until a moderator decides) |

```ts
ListingFilter { purpose?, location? (slug), type? (slug), minPrice?, maxPrice?, minBeds?, amenities?: string[], verifiedOnly: boolean, bbox?: [w,s,e,n] }
SavedSearchDto { id, name, filter: ListingFilter, frequency, lastSentAt, createdAt }
InspectionDto { id, listingId, listingTitle, areaName, seekerName, seekerPhone, agentName, agentPhone, scheduledAt, status, notes }
MyStayDto { id, listingId, listingTitle, listingUrl, coverUrl, areaName, checkIn, checkOut, guests, nights, totalMinor, currency, status,
  holdExpiresAt, refundMinor, agentName, agentPhone (once confirmed), checkInTime, checkOutTime, address (once confirmed), houseRules,
  paid, nightlyMinor, cleaningMinor, refundPending }
```

Short-let rules: check-out after check-in, check-in not in the past, `minNights` ≤ nights ≤ 90, 1 ≤ guests ≤ `maxGuests`, no host-closed
dates. Price = nights × nightly + cleaning. Guest cancels > 48 h before 14:00 on check-in day: full refund; later: refund minus one night;
not after check-in. Host cancels: full refund. A paid stay is refunded once: the cancel claims it (Confirmed → Cancelled) before
the refund is sent, so a second cancel at the same time (a double click, or guest and host together) gets 409 "This stay has already
been cancelled." The refund goes to the provider that took the payment (Paystack or OPay, see below); if it definitely refuses, the stay goes back to Confirmed and the cancel fails (503). If the provider gives no clear answer (timeout, 5xx), the cancellation stands with `refundPending: true`; the sales re-check confirms the refund with the provider and emails Finance if it can't within 24 hours (see PLATFORM_API.md).

Stays Paystack split to the host (direct settlement): the host can't cancel them (409 "This sale was paid to you directly by Paystack.
Ask LinkSuite support to refund it."); Finance can (`POST /api/admin/stays/{id}/refund`, full refund, `cancelledBy: Platform`). When the
platform refunds such a stay (Finance, a guest cancellation, a payment that landed after the guest cancelled or after the hold ran out),
the host's settled share less what they keep is posted as a clawback earning (negative `netMinor`, `status: Clawback`) that comes off
their next payouts, and Finance is emailed the amount to recover.

Providers: stays and boosts are paid to the platform through the provider chosen in the admin console's Payment settings (Paystack or OPay). Each stay and boost records it (`provider`), and the return check, callbacks, the background re-check (every 10 minutes for 48 hours, for unpaid stays and boosts whose callback never came) and refunds always use that provider, so payments taken before a switch keep working. Paystack payments also confirm from the signed `POST /api/webhooks/paystack`; OPay callbacks arrive on `POST /api/webhooks/opay`, which reads only the reference and asks the provider (at most every 30 seconds per stay or boost).

Payments that don't confirm a stay:
- **Wrong amount or currency.** The stay isn't confirmed. The guest is emailed that the payment didn't go through (template
  "stay.payment_mismatch"), and every active Finance and SuperAdmin admin is emailed to sort it out ("payments.mismatch").
- **Wrong amount for a boost.** Same emails ("boost.payment_mismatch" to the buyer, "payments.mismatch" to Finance), sent once per
  boost: the alert is claimed with a conditional update (`boosts.mismatch_alerted_at`), so a webhook and the return page arriving
  together can't both send it.
- **Cancelled before the payment arrived.** The whole payment is refunded. The refund is claimed with a conditional update first, so
  the webhook and the return page refund it only once. The guest is emailed "stay.refunded".
- **Paid after the hold ran out, and someone else took the dates.** Refunded in full, the stay is Cancelled, and the guest is emailed
  "stay.refunded".

## Agency studio (`product: property` token)

Reads: any member, except earnings, payouts and the payout account, which only Owner/Admin can read. Writes: Owner/Admin/Staff
unless noted (money: Owner/Admin; payouts and payout account: Owner).

| Method | Path | Body / returns |
|---|---|---|
| GET | `/api/property/listings?status=` | `StudioListingSummaryDto[]` |
| POST | `/api/property/listings` | `SaveListingRequest` → `StudioListingDto` (status Draft) |
| GET / PUT / DELETE | `/api/property/listings/{id}` | `StudioListingDto` / `SaveListingRequest` / 204 |
| POST | `/api/property/listings/{id}/submit` | `StudioListingDto` → Active (verified agency, no reports, no duplicate photo) or Pending; 402 at the plan limit (Active, Pending and Hidden listings all count); 400 if a photo is still processing or failed |
| POST | `/api/property/listings/{id}/renew` | Active: extends expiry; Expired/Rented/Sold: republishes (plan limit applies) |
| POST | `/api/property/listings/{id}/status` `{ status: Rented\|Sold\|Draft }` | `StudioListingDto` |
| POST | `/api/property/listings/{id}/media` | multipart `file` (JPEG/PNG/WebP ≤ 15 MB, ≤ 30 per listing) → `ListingMediaDto` (Processing; poll the listing until Ready) |
| PUT | `/api/property/listings/{id}/media/order` `{ ids }` | 204 (every photo once). Wave 4: support may hide a photo from the public listing at the agency's request (`hidden: true` on the studio's `ListingMediaDto`; see PLATFORM_API.md, Customer content) |
| DELETE | `/api/property/listings/{id}/media/{mediaId}` | 204 |
| GET / POST | `/api/property/listings/{id}/blocks` | `BlockDto[]` / `{ start, end (exclusive), note? }` → `BlockDto`; 409 over booked nights |
| DELETE | `/api/property/listings/{id}/blocks/{blockId}` | 204 |
| GET | `/api/property/profile/agency` · PUT (Owner/Admin) | `AgencyProfileDto` / `{ name, slug, kind, phone?, email?, address?, bio? }` |
| GET | `/api/property/profile/agents` | `AgentProfileDto[]` (team) |
| GET / PUT | `/api/property/profile/agent` | my `AgentProfileDto` / `{ displayName, bio?, phone?, whatsApp?, licenceNo? }` |
| GET | `/api/property/enquiries?status=` | `EnquiryDto[]` |
| POST | `/api/property/enquiries/{id}/status` `{ status }` | 204 |
| GET / PUT | `/api/property/inspection-slots` | `SlotDto[]` / `{ slots: [{ weekday, start: "09:00", end: "17:00", slotMinutes }] }` (my weekly windows) |
| GET | `/api/property/inspections?from=&to=` | `InspectionDto[]` |
| POST | `/api/property/inspections/{id}/status` `{ status, proposedAt? }` | `InspectionDto` (proposedAt moves it) |
| GET | `/api/property/stays?from=&to=` | `StudioStayDto[]` |
| POST | `/api/property/stays/{id}/cancel` (Owner/Admin) | 204 (full refund to the guest; counted against the agency) |
| GET | `/api/property/stats?days=30` | `ListingStatsDto`; 402 on Free. Days are Lagos days (views, clicks and enquiries count on the Lagos date; `days=1` is today in Lagos). |
| GET | `/api/property/verification` | latest `VerificationDto` or 204 |
| POST | `/api/property/verification` (Owner/Admin) | multipart `idDocument` (required), `businessDocument?`, `licenceNo?` (JPEG/PNG/WebP/PDF ≤ 10 MB) → `VerificationDto`; 409 while one is pending |
| GET | `/api/property/boost-options` | `[{ code, kind, days, priceMinor, currency, name }]` |
| POST | `/api/property/listings/{id}/boosts` `{ code }` | `{ boostId, authorizationUrl, amountMinor }`; 409 unless Active |
| POST | `/api/property/boosts/{id}/verify` `{ reference }` | `BoostDto` (the checkout returns to `{web}/studio/boosts/{id}?reference=…`, OPay with `&cancelled=1` when the buyer cancels). Asks the boost's own provider; amount and currency must match. |
| GET | `/api/property/boosts` | `BoostDto[]`. Each paid boost adds its days in the database (from the current end, or now if none), so two boosts paid at the same moment both count. |
| GET | `/api/property/earnings` (Owner/Admin) | `{ currency, availableMinor, pendingMinor, paidOutMinor, settledMinor, entries: [{ id, stayId, description, grossMinor, feeMinor, netMinor, availableAt, createdAt, status }] }` |
| GET (Owner/Admin) / POST (Owner) | `/api/property/payouts` | `PayoutDto[]` / `{ amountMinor }` (minimum ₦5,000; 409 without a bank account) |
| GET (Owner/Admin) / PUT (Owner) | `/api/property/payout-account` | `{ bankName, accountNumber, accountName, bankCode, verified, directSettlement }` or 204 / `{ bankName, bankCode?, accountNumber, accountName }` (with `bankCode` the name is checked with the bank; see "Bank accounts" in `COURSES_API.md`) |
| POST / DELETE (Owner) | `/api/property/payout-account/direct-settlement` | payout account (DELETE: or 204): Paystack direct settlement (subaccount) on or off; 409 when `Payouts:PaystackSubaccounts` is off or the account isn't checked. Stays paid with Paystack are then split at checkout (the 10% commission stays with the platform) and their earnings show `status: Settled` |

In a support view (see `docs/PLATFORM_API.md`), `accountNumber` in the payout account and the payouts list is masked as `••••1234`.

Team, billing and invites use the shared core routes (`/api/team`, `/api/billing`, `/api/me/businesses`, `/api/auth/switch`).

```ts
SaveListingRequest { title, description?, purpose, propertyTypeId, locationId (an Area), address?, lat, lng (Nigeria), priceMinor, pricePeriod,
  bedrooms, bathrooms, toilets, sizeSqm?, furnished, tourUrl?, videoUrl?, costs?: [{ kind, label, amountMinor }] (≤ 10),
  amenityIds?: Guid[], shortLet?: { cleaningFeeMinor, minNights, maxGuests, checkInTime? "HH:mm", checkOutTime?, houseRules? } (required for ShortLet),
  agentProfileId? }
StudioListingDto { id, title, slug, description, purpose, propertyTypeId, locationId, address, lat, lng, priceMinor, currency, pricePeriod,
  bedrooms, bathrooms, toilets, sizeSqm, furnished, tourUrl, videoUrl, status, moderationNote, publishedAt, expiresAt, featuredUntil,
  topUntil, viewsCount, costs, amenityIds, shortLet, moveInTotalMinor, agentProfileId, publicUrl, media: ListingMediaDto[], createdAt, updatedAt }
StudioListingSummaryDto { id, title, slug, purpose, status, priceMinor, currency, pricePeriod, areaName, coverUrl, viewsCount, expiresAt,
  featuredUntil, topUntil, updatedAt }
ListingMediaDto { id, fileName, thumbUrl, cardUrl, fullUrl, status, position, error, duplicateOfListingId, duplicateOfAgency }
AgencyProfileDto { id, name, slug, kind, logoUrl, phone, email, address, bio, verified, verifiedAt, publicUrl }
AgentProfileDto { id, userId, displayName, slug, bio, phone, whatsApp, licenceNo, photoUrl, verified, ratingAverage, ratingCount }
EnquiryDto { id, listingId, listingTitle, name, phone, email, message, status, createdAt }
StudioStayDto { id, listingId, listingTitle, guestName, guestPhone (once confirmed), checkIn, checkOut, guests, nights, totalMinor,
  commissionMinor, status, refundMinor, cancelledBy, createdAt }
ListingStatsDto { days, views, whatsAppClicks, callClicks, enquiries, listings: [{ listingId, title, status, views, whatsAppClicks, callClicks, enquiries }] }
VerificationDto { id, kind, status, licenceNo, note, documents: [{ index, label, fileName, contentType }], createdAt, reviewedAt }
BoostDto { id, listingId, listingTitle, code, kind, days, amountMinor, status, paidAt, endsAt, createdAt }
```

Reference data for the wizard: `GET /api/locations` (states), `?parent=lagos` (areas); property types and amenities come from
`GET /api/property-types` and `GET /api/amenities` (below).

| GET | `/api/property-types` | `[{ id, name, slug }]` |
|---|---|---|
| GET | `/api/amenities` | `[{ id, name, slug }]` |

## Platform admin (`isPlatformAdmin`)

| Method | Path | Body / returns |
|---|---|---|
| GET | `/api/admin/property/moderation` | `ModerationItemDto[]` (Pending and Hidden) |
| POST | `/api/admin/property/listings/{id}/decision` `{ approve, note? }` | 204 (reject needs a note); 409 if it isn't Pending or Hidden; 409 on approve when the agency is at its plan's listing limit (e.g. a Hidden listing after a downgrade): reject with a note instead, or the agency ends another listing or upgrades |
| GET | `/api/admin/property/verifications?status=` | `AdminVerificationDto[]` |
| GET | `/api/admin/property/verifications/{id}/documents/{index}` | the file (fetch with the token, show as a blob) |
| POST | `/api/admin/property/verifications/{id}/decision` `{ approve, note? }` | 204 (approval releases the agency's waiting listings) |
| GET | `/api/admin/property/reports?status=Open` | `[{ id, listingId, listingTitle, listingStatus, agencyName, reason, details, status, createdAt }]` |
| POST | `/api/admin/property/reports/{id}/decision` `{ uphold }` | 204 (dismissing the last open report restores a hidden listing) |
| GET | `/api/admin/property/reviews` | hidden reviews `[{ id, agentName, agentSlug, userName, rating, comment, reportCount, status, createdAt }]` |
| POST | `/api/admin/property/reviews/{id}/decision` `{ restore }` | 204 |
| GET / POST / PUT | `/api/admin/property/locations[/{id}]` | `[{ id, parentId, kind, name, slug, lat, lng, position }]` / `{ name, slug?, kind, parentId?, lat?, lng?, position? }` |
| GET | `/api/admin/payouts?status=Requested` | shared queue (courses and property): `PayoutDto & { product, businessName, currency }`; automatic Paystack transfers (`/settings`, `/{id}/send`): see `PLATFORM_API.md` |
| POST | `/api/admin/payouts/{id}/paid` `{ reference }` · `/reject` `{ note }` | `PayoutDto` |

```ts
ModerationItemDto { listingId, title, status, note, agencyName, agencySlug, agencyVerified, hostCancellations, openReports, coverUrl,
  priceMinor, pricePeriod, areaName, duplicates: [{ myPhotoUrl, theirPhotoUrl, theirListingId, theirListingTitle, theirAgency }], submittedAt,
  photos: string[] (a URL per photo, full size where there is one), publicUrl /* the listing's public page */ }
// submittedAt (Wave 2): when the listing entered the queue (sent for review, sent back by a duplicate photo, or hidden after
// reports). Editing a listing while it waits doesn't change it, and the queue is ordered by it, oldest first.
AdminVerificationDto { id, tenantId, agencyName, agencySlug, kind, status, licenceNo, note, submittedByName, submittedByEmail, documents, createdAt }
```

## What happens in the background

- Photos are processed within seconds (three sizes, watermark, duplicate check). A photo matching another agency's sends the listing to moderation.
  The original upload is stored with the content type detected from the file (JPEG, PNG or WebP), not the type the uploader sent. It is
  deleted once processed, and also when processing fails, since it can carry the camera's GPS location. A photo is marked Ready only
  after the original has been deleted; if deleting it fails, the photo stays Processing and is tried again when its claim goes stale
  (10 minutes).
- Listings expire 30 (Free) or 60 days after publishing; the agent gets a "still available?" email 5 days before with a one-click renew link.
- Instant saved searches are emailed when a matching listing first goes live; daily ones get one digest a day with new matches.
- Confirmed viewings get a reminder 24 hours before. Unpaid stay holds free their dates after 15 minutes; stays complete on check-out day.
- Host earnings (total − 10% commission) become available 24 hours after check-in and are paid out through the shared payout queue.
- Project gallery photos go through the same photo processor (three sizes, watermark, original deleted), without the duplicate check.

## Wave 4 (4d): video and 3D tours, developer project pages

### Tours on listings

- `tourUrl` / `videoUrl` on `SaveListingRequest` are read on save. A link on YouTube (`youtube.com/watch?v=`, `youtu.be/`, `/shorts/`,
  `/embed/`, `/live/`, `youtube-nocookie.com`), Vimeo (`vimeo.com/{id}[/{hash}]`, `player.vimeo.com/video/{id}?h=`) or Matterport
  (`my.matterport.com/show/?m={id}`, `matterport.com/discover/space/{id}`) is stored as provider + id and saved in canonical form
  (e.g. `https://www.youtube.com/watch?v={id}`). Hosts match exactly (no suffix match), with no user info or port, and ids must match the
  provider's format. A link on one of those hosts that isn't a video or tour (a channel, a home page) is a 400 on that field. Any other
  https link is kept as a plain link and never embedded.
- `ListingDetailDto` gains `tour` and `video`: `EmbedDto { provider: "YouTube" | "Vimeo" | "Matterport", id, embedUrl, watchUrl } | null`,
  and `project: { id, name, slug, agencySlug } | null` (only when the linked project is live). `embedUrl` is always one of
  `https://www.youtube-nocookie.com/embed/{id}`, `https://player.vimeo.com/video/{id}?dnt=1[&h={hash}]`, `https://my.matterport.com/show/?m={id}`.
  Listings saved before wave 4 are read on the fly. The page shows a click-to-play poster (the listing's own photo; nothing loads from the
  provider until play) and a link to `watchUrl`. The site sets no CSP; the iframe is sandboxed.

### Developer projects

`AgencyKind` gains `Developer`. Any agency on a plan with `projects` ≠ 0 can publish project pages; listings can link to one of the
agency's own projects with `projectId` on `SaveListingRequest` (400 `projectId` for another agency's; PUT replaces it, so send it every
time; deleting a project unlinks its listings). `StudioListingDto` gains `projectId`.

Moderation follows listings: submitting goes live at once for a verified agency, otherwise the project waits (`Pending`) for a
moderator; verifying an agency also releases its pending projects. Edits to a live project don't send it back for review.

| Method | Path | Result |
|---|---|---|
| GET | `/api/projects?location=&page=1&pageSize=24` | `Paged<ProjectCardDto>` (live projects, verified developers first, then newest) |
| GET | `/api/projects/{agencySlug}/{projectSlug}` | `ProjectDetailDto`; 404 unless live |
| POST | `/api/projects/{id}/enquiries` `{ name, phone, email?, message? }` | 204; to the project's agent, same inbox and `enquiry.new` email as listing leads; 404 unless live |
| GET | `/api/property/projects` | `StudioProjectSummaryDto[]` |
| POST | `/api/property/projects` `SaveProjectRequest` | `StudioProjectDto` (Draft); 402 when the plan has no project pages |
| GET/PUT/DELETE | `/api/property/projects/{id}` | `StudioProjectDto` / 204; another agency's project is 404 |
| POST | `/api/property/projects/{id}/submit` | `StudioProjectDto` (Active or Pending); 402 over the plan's count; 400 `media` while a photo isn't Ready |
| POST | `/api/property/projects/{id}/unpublish` | `StudioProjectDto` (back to Draft) |
| POST | `/api/property/projects/{id}/media` multipart `file`, `caption?` | `ProjectMediaDto` (JPEG/PNG/WebP ≤ 15 MB, ≤ 40 photos) |
| PUT | `/api/property/projects/{id}/media/order` `{ ids }` | 204 |
| DELETE | `/api/property/projects/{id}/media/{mediaId}` | 204 |
| POST | `/api/property/projects/{id}/brochure` multipart `file` | `StudioProjectDto`; a PDF (checked by its `%PDF-` header) ≤ 20 MB, public URL, replaces the old one |
| DELETE | `/api/property/projects/{id}/brochure` | `StudioProjectDto` |
| GET | `/api/admin/property/projects` | `ProjectModerationItemDto[]` (Pending and Hidden, oldest first) |
| POST | `/api/admin/property/projects/{id}/decision` `{ approve, note? }` | 204; note required to reject; emails `project.approved` / `project.rejected`; 409 if approving would exceed the plan |

```ts
ProjectStatus = Draft | Pending | Active | Rejected | Hidden; ProjectStage = OffPlan | UnderConstruction | Completed | SoldOut
PhaseStatus = Planned | UnderConstruction | Completed
SaveProjectRequest { name ≤ 120, description? ≤ 8000, locationId (an Area), address?, lat?, lng? (both or neither, Nigeria), stage,
  phases?: [{ name, status, completion? (free text, e.g. "Q4 2027"), description? }] (≤ 12),
  houseTypes?: [{ name, bedrooms 0-20, sizeSqm?, priceMinor > 0, unitsAvailable? }] (≤ 20),
  paymentPlans?: [{ name, depositPercent 0-100, months 0-120 (0 = outright), note? }] (≤ 10), agentProfileId? }
StudioProjectDto { id, name, slug, description, locationId, address, lat, lng, stage, currency, phases, houseTypes, paymentPlans, brochureUrl,
  brochureFileName, status, moderationNote, publishedAt, agentProfileId, publicUrl, media: ProjectMediaDto[], listingCount, createdAt, updatedAt }
StudioProjectSummaryDto { id, name, slug, status, stage, areaName, coverUrl, houseTypeCount, fromPriceMinor, currency, listingCount, updatedAt }
ProjectMediaDto { id, fileName, caption, thumbUrl, cardUrl, fullUrl, status, position, error }
ProjectCardDto { id, name, slug, agencySlug, agencyName, verified, stage, areaName, cityName, coverUrl, fromPriceMinor, currency,
  houseTypeCount, minBedrooms, maxBedrooms, publishedAt, updatedAt }
ProjectDetailDto { id, name, slug, description, stage, breadcrumb, address, lat, lng, currency, fromPriceMinor, phases, houseTypes,
  paymentPlans, photos: [{ thumbUrl, cardUrl, fullUrl, width, height, caption }], brochureUrl, agent: AgentCardDto, agency: AgencyCardDto,
  listings: ListingCardDto[] (live listings linked to it), publishedAt, updatedAt }
ProjectModerationItemDto { projectId, name, status, note, agencyName, agencySlug, agencyVerified, areaName, description, stage,
  houseTypeCount, fromPriceMinor, currency, brochureUrl, photos: string[], submittedAt, publicUrl }
// Enquiries: EnquiryDto and MyEnquiryDto gain projectId; listingId is null for a project lead and listingTitle is the project name.
// MyEnquiryDto.listingUrl is the project page for project leads.
```

Web: `/projects` (index) and `/projects/{agency}/{slug}` (schema.org `Residence` with each house type as an `Accommodation` and its
`Offer`, plus a breadcrumb) are in the sitemap; studio pages under `/studio/projects`; admin queue at `/moderation/projects`.
The `projects` limit reached existing plans and subscription snapshots through the `PropertyWave4` migration (Free 0, Pro 1, Agency 10).

## Wave 4 (4d): partner leads

Seekers can ask for offers from approved partners: `PartnerCategory = Mortgage | Movers | Interior`. Every box starts unticked; a lead is
only ever built from a consent the seeker gave, and only active partners in the ticked categories receive it.

- **Where the box is:** the enquiry form (listing and project), the save-search form and the account page `/me/offers`.
  `EnquiryRequest` and `SaveSearchRequest` gain `partnerOffers?: PartnerCategory[]` (empty or missing = no consent). On an enquiry it
  needs a signed-in seeker (signed out: 400 `partnerOffers`), so the consent can be listed and withdrawn.
- **What is shared** (a snapshot when the box is ticked): always the **account's own** name and email, and its phone only when it is
  confirmed on the account. Details typed on an enquiry go to the agent only, never to partners (they may be someone else's). Plus:
  enquiry → the listing or project title and link, its area and price; saved search → the search's area and price range; profile → the
  optional area and budget typed. A `phone` sent to the profile opt-in must be the account's confirmed phone (400 `phone` otherwise); the
  page no longer asks for one.
- **Who gets it:** each active partner with a ticked category is emailed (`partner.lead`), except that a partner hears about the same
  seeker in a category at most once in 30 days (every tick is still recorded). A `PartnerLead` row records the partner, its name and email
  at the time, the categories and when.
- **Withdrawing:** the consent gets `withdrawnAt`; each partner that received it is emailed once (`partner.withdrawn`) to delete the
  details. Withdrawing twice is harmless; another seeker's consent is 404.

| Method | Path | Result |
|---|---|---|
| GET | `/api/me/partner-offers` | `PartnerOffersDto` (newest first, up to 200) |
| POST | `/api/me/partner-offers` `{ categories, phone?, area? ≤ 100, budget? ≤ 100 }` | `PartnerOffersDto`; 400 `categories` when none; 400 `phone` unless it is the account's confirmed phone |
| POST | `/api/me/partner-offers/{id}/withdraw` | `PartnerOffersDto` |
| GET | `/api/admin/property/partners` | `PartnerDto[]` (Moderator) |
| POST | `/api/admin/property/partners` `SavePartnerRequest` | `PartnerDto`; audited `partner.create` |
| PUT | `/api/admin/property/partners/{id}` `SavePartnerRequest` | `PartnerDto`; audited `partner.update` with before and after |

```ts
PartnerOffersDto { categories: [{ category, name, description }], consents: PartnerConsentDto[] }
PartnerConsentDto { id, source: "Enquiry" | "SavedSearch" | "Profile", categories, shared: { name, phone, email, listingTitle, listingUrl,
  area, budget }, sharedWith: [{ partnerName, categories, sentAt }], createdAt, withdrawnAt }
SavePartnerRequest { name 2-100, categories (≥ 1), contactEmail, website? (https), description? ≤ 500, active = true }
PartnerDto { id, name, categories, contactEmail, website, description, active, leadCount, lastLeadAt, createdAt }
```

The hub's privacy page says partners see details only when a seeker ticks a box, and how to withdraw.

## Wave 4 (4d): banner ads

Agencies (Owner and Admin) book banners by the week (Monday to Sunday, Lagos time), paid to the platform exactly like boosts: reference
`ban_…`, the provider chosen in Payment settings recorded on the booking (`paystack` or `opay`), the return-page check
(`/studio/banners/{id}?reference=`), the Paystack webhook and the OPay callback (both route `ban_`), and the sales re-check job. Refunds go
through the provider that took the payment; an unclear refund is marked pending and settled by the same job (Finance is told after a day).

| Slot | Size | Where | Capacity a week | Price a week |
|---|---|---|---|---|
| `search-top` | 1200×200 | top of every rent, buy and short-let search page | 3 | ₦20,000 |
| `city-top` | 970×250 | one city's area guide and the search pages of that city and its areas (`city` is a City slug) | 2 per city | ₦10,000 |

- **Creative:** upload the image first (`slot` + `file`, JPEG/PNG/WebP ≤ 15 MB). The photo processor cuts it to the slot's exact size as
  WebP (no watermark) and deletes the original; an image more than 5% off the slot's shape, or narrower than half its width, fails with a
  message naming the size. `linkUrl` must be an absolute `https://` URL (≤ 500); `altText` 3-150 characters. Both can change, and the
  image can be replaced, while the booking is `Pending` or `InReview`; an approved banner is final (409). Every change is a new
  `creativeVersion`: a paid banner stays in review, and the change is a conditional update on the status, so one racing an approval gets
  409 and never lands on the approved banner.
- **Booking:** `startsOn` is a Monday from next Monday up to 11 weeks after it; 1-8 weeks; amount = weekly price × weeks. Under one
  advisory lock, every week must have room: paid bookings (`InReview`, `Approved`) and unpaid ones still in their 30-minute hold count
  (409 naming the first full week). Booking again releases the agency's own unpaid holds on those weeks.
- **Payment:** a confirmed payment moves the booking to `InReview`. A payment after the hold ran out is kept if every week still has
  room, otherwise it is refunded in full and the booking is `Cancelled` (`banner.refunded`); a payment for a booking the agency
  cancelled is refunded too. A wrong amount or currency leaves it `Pending` and alerts the buyer (`banner.payment_mismatch`) and Finance
  (`payments.mismatch`) once.
- **Moderation:** a Moderator approves (`banner.approved`) or rejects with a note (3-500), naming the `creativeVersion` the queue showed
  (required to approve, 400 without it; 409 `banner_changed` if the agency changed the banner since, and the console reloads): rejecting refunds the full amount
  (`banner.rejected`); if the provider refuses the refund it's a 503 and the banner stays in review. Both are audited
  (`banner.approve`, `banner.reject`). Only approved banners within their weeks are shown.
- **Showing and counting:** `/api/ads` returns at most one banner per slot, picked at random among the live ones. The page labels each
  banner "Ad" with the advertiser's name and links with `rel="sponsored"`. Impressions (once, when half the banner is on screen) and clicks
  are counted per banner per day, once per visitor (IP) per banner per kind per Lagos day (repeats answer 204 and are not counted; the
  check is in the server's memory only, under a salted hash of the IP, for a day); no IP, cookie or visitor id is stored and no
  third-party script is used. The events route has its own
  per-IP limit (`RateLimits:AdEventsPerMinute`, default 120).

| Method | Path | Result |
|---|---|---|
| GET | `/api/ads?page=search\|city&location={slug}` | `AdDto[]` (public) |
| POST | `/api/ads/{id}/events` `{ kind: "Impression" \| "Click" }` | 204 (counted once per IP, banner, kind and day); 404 unless the banner is live now; 400 for another kind |
| GET | `/api/property/banner-options` | `{ slots: BannerSlotDto[], cities: [{ slug, name }] }` |
| GET | `/api/property/banner-slots/{code}/weeks?city=` | `[{ startsOn, remaining }]` for the 12 bookable weeks; 400 `city` for `city-top` without a city |
| POST | `/api/property/banner-images` multipart `slot`, `file` | `BannerImageDto` (Processing) |
| GET | `/api/property/banner-images/{id}` | `BannerImageDto` |
| GET | `/api/property/banners` | `BannerBookingDto[]` (newest first, with impressions and clicks) |
| POST | `/api/property/banners` `{ slot, city?, startsOn, weeks, imageId, linkUrl, altText }` | `{ bannerId, authorizationUrl, amountMinor, holdExpiresAt }`; 503 while online payment is off |
| GET | `/api/property/banners/{id}` | `BannerBookingDto`; another agency's is 404 |
| POST | `/api/property/banners/{id}/verify` `{ reference }` | `BannerBookingDto` |
| PUT | `/api/property/banners/{id}/creative` `{ imageId?, linkUrl, altText }` | `BannerBookingDto`; 409 unless Pending or InReview |
| POST | `/api/property/banners/{id}/cancel` | `BannerBookingDto`; 409 unless unpaid |
| GET | `/api/admin/property/banners?status=` | `AdminBannerDto[]` (Moderator; without `status`, every paid booking) |
| POST | `/api/admin/property/banners/{id}/decision` `{ approve, note?, creativeVersion }` | 204; 400 `creativeVersion` to approve without it; 409 unless InReview; 409 `banner_changed` if the creative changed since that version |

```ts
BannerStatus = Pending | InReview | Approved | Rejected | Cancelled   // DTOs show "Expired" for an unpaid booking past its hold
BannerSlotDto { code, name, description, width, height, capacity, weeklyPriceMinor, currency, needsCity }
BannerImageDto { id, slotCode, status: MediaStatus, url, width, height, error }
BannerBookingDto { id, slotCode, slotName, citySlug, cityName, startsOn, endsOn (exclusive), weeks, imageId, imageUrl, linkUrl, altText,
  amountMinor, currency, status, moderationNote, holdExpiresAt, paidAt, refundMinor, refundPending, impressions, clicks, createdAt }
AdminBannerDto { id, businessName, slotCode, slotName, width, height, cityName, startsOn, endsOn, weeks, imageUrl, linkUrl, altText,
  amountMinor, currency, status, moderationNote, paidAt, refundMinor, refundPending, impressions, clicks, createdAt, creativeVersion }
AdDto { id, slotCode, width, height, imageUrl, linkUrl, altText, advertiser }
```

Web: studio `/studio/banners` (book, upload, list) and `/studio/banners/{id}` (the return page, details, change link or description,
cancel); banners on the search pages and area guides; admin queue `/property/banners`.

## Wave 4 (4d): guides

Area guides and renting tips, written by platform admins (Moderator) in the admin console (`/property/guides`, with a live preview), in a
small markdown. Drafts are private; published guides are public at `/guides` and `/guides/{slug}` (schema.org `Article` plus a
breadcrumb), in the sitemap (read from the API at request time), and listed on the area pages of the places they're about (and of the
places those sit in).

- **Markdown:** `#`/`##` (both h2) and `###` headings, paragraphs, `-`/`*` and `1.` lists, `>` quotes, `**bold**`, `_italic_`, `` `code` ``,
  links to `https://` or a site path (`/rent/lekki-lagos`; anything else stays text), and on a line of its own: `![alt](url)` (shown only
  for an uploaded guide image; any other image is dropped and its alt text kept), `[[listing:{id}]]` (a live listing's card; listings that
  aren't live drop out) and `[[area:{slug}]]` (the place and its four best live listings). The source is HTML-encoded before anything
  else, so raw HTML and scripts show as text; the renderer only adds its own tags. Control characters (other than tab and newline) are
  stripped from the source first (the renderer's own placeholders use one), and a link target can never hold a quote, a tag or a
  placeholder (such a link stays text), so an href can't break out of its attribute.
- **Images:** uploaded once (JPEG/PNG/WebP ≤ 15 MB), resized by the photo processor to 960 and 1920 wide WebP (no watermark), original
  deleted. Use `url` (1920) or `cardUrl` (960) in the body; `coverImageId` sets the cover (1920).
- **Audit:** `article.create`, `article.update` (before and after, body length only), `article.publish`, `article.unpublish`,
  `article.delete`, `article.image_upload`.

| Method | Path | Result |
|---|---|---|
| GET | `/api/guides?tag=&area=&page=1&pageSize=12` | `Paged<ArticleCardDto>` (published, newest first; `area` includes places under it; 404 for an unknown area) |
| GET | `/api/guides/{slug}` | `ArticleDto`; 404 unless published |
| GET | `/api/admin/property/articles` | `ArticleSummaryDto[]` |
| POST | `/api/admin/property/articles` `SaveArticleRequest` | `AdminArticleDto` (Draft) |
| GET/PUT/DELETE | `/api/admin/property/articles/{id}` | `AdminArticleDto` / 204 |
| POST | `/api/admin/property/articles/{id}/publish` | `AdminArticleDto`; 400 `body` or `summary` when empty; `publishedAt` is kept from the first publish |
| POST | `/api/admin/property/articles/{id}/unpublish` | `AdminArticleDto` (Draft) |
| POST | `/api/admin/property/articles/preview` `{ body }` | `GuideBlockDto[]`, rendered exactly as the public page |
| POST | `/api/admin/property/article-images` multipart `file` | `ArticleImageDto` (Processing); 400 `file` when the request isn't a form |
| GET | `/api/admin/property/article-images/{id}` | `ArticleImageDto` |

```ts
SaveArticleRequest { title 3-150, slug? (from the title when empty; unique, else 400 slug), summary? ≤ 300, body? ≤ 50,000,
  coverImageId? (a Ready guide image), tags? (≤ 10, slugged, ≤ 30 each), areaSlugs? (≤ 10 known places) }
ArticleCardDto { id, title, slug, summary, coverUrl, tags, publishedAt, updatedAt }
ArticleDto = ArticleCardDto & { authorName, areas: LocationDto[], blocks: GuideBlockDto[] }
GuideBlockDto = { type: "html", html } | { type: "listing", listing: ListingCardDto } | { type: "area", area: LocationDto, listings: ListingCardDto[] }
ArticleSummaryDto { id, title, slug, status: "Draft" | "Published", tags, publishedAt, updatedAt, createdAt }
AdminArticleDto = ArticleSummaryDto & { summary, body, coverImageId, coverUrl, areaSlugs, authorName, publicUrl }
ArticleImageDto { id, status, url, cardUrl, width, height, error }
```
