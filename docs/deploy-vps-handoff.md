# LinkSuite (6saas) — VPS deploy handoff

**Status:** **LIVE since 2 Nov 2026** on the Health Tutor VPS. All 10 hosts serve over HTTPS. Email runs on Gmail SMTP; online payment is switched off in the admin console (plans are paid by bank transfer); R2 is **not configured yet** (see "Still open").  
**Last updated:** 17 Nov 2026 (the "Operations" section is current; the sections from "Decision so far" down are the pre-launch history)  
**Owner:** Brosync Technologies (`brosynctechnologies@gmail.com`)  
**Repo:** local `C:\Users\MichaelAyindePisiMob\source\repos\6saas` → https://github.com/brosynctechnologies/Linksuites (private; branch `main`; laptop remote `git@github-brosync:brosynctechnologies/Linksuites.git`; repo-local git identity Brosync Technologies)

This document is for any Cursor session that continues the LinkSuite deploy. Read it before changing the VPS.

---

## Operations (current state — start here)

| Item | Value |
|------|-------|
| Code on VPS | `/opt/linksuite` (clone of `Linksuites`, pulled with deploy key alias `github-linksuite`) |
| Compose | `docker compose -f docker-compose.vps.yml` (project name `linksuite`), run from `/opt/linksuite` |
| Secrets | `/opt/linksuite/.env` (root, mode 600). Template: `deploy/.env.vps.example`. Postgres password + JWT key were generated on the server; never copy them into git or chat |
| Platform admin email | `brosynctechnologies@gmail.com` (`PLATFORM_ADMIN_EMAIL` in `.env`; `appsettings.json` ships with no admin email, and empty means no bootstrap admin) |
| Platform admins granted | `guysky19@gmail.com` (Ayinde Micheal, owner) = **SuperAdmin**, granted 2 Nov 2026 via `docker compose -f docker-compose.vps.yml exec -T api dotnet Saas.Api.dll admin grant <email> <role>` (audited) |
| Emails in the log | No longer: since the security pass the API refuses to start in Production without SMTP or Brevo (and with `SMS_ENABLED=true` on any provider but Termii), and email and SMS bodies are only written to the log in Development. Delivery status stays in table `notifications` |
| nginx | `/etc/nginx/sites-available/linksuite` (certbot-edited copy of `deploy/nginx/linksuite.conf`) + `/etc/nginx/sites-available/00-catch-all` (unknown hosts → 444; self-signed cert in `/etc/nginx/ssl/`) |
| Certificate | Let's Encrypt cert name `linksuite`, all 10 hosts, auto-renew via `certbot.timer` (expires 2027-01-31 before renewal) |
| Health Tutor nginx backup | `/root/smartplay.nginx.bak-<timestamp>` taken before LinkSuite sites were added |
| DB | PostGIS container `linksuite-db-1`, volume `linksuite_pgdata`, `127.0.0.1:55432`, db `saas`, user `postgres` |
| Uploads | Volume `linksuite_uploads` → `/app/uploads` in API (`Storage:Provider=Local` until R2 keys exist) |
| Migrations | Run automatically on API start (`Database__MigrateOnStartup=true`); seeder only upserts plans (idempotent) |
| Data protection keys | Stored in Postgres table `data_protection_keys` (survive rebuilds). Until the certificate below is set up they are stored unencrypted, and the API logs a warning at startup; see "Data Protection certificate" |
| Resource caps | API 2 CPU / 3 GB, DB 1 CPU / 2 GB, each web app 0.5 CPU / 512 MB |
| Database backups | `deploy/backup-db.sh` from root's crontab at 01:30 UTC (`30 1 * * * /opt/linksuite/deploy/backup-db.sh >> /root/linksuite-backups/backup.log 2>&1`): gzipped `pg_dump` in `/root/linksuite-backups/saas-*-nightly.sql.gz`, checked complete, 14 days kept. Dumps taken by hand before a deploy (`saas-<stamp>-before-<what>.sql.gz`) are never deleted by it. They sit on the same disk: copy them off the server (R2 or a laptop) once R2 exists |
| Errors | Admin console → Errors (Support, super admin): API crashes and web app crash pages, one row per kind with a count. A new API error emails super and support admins once (at most 10 an hour) |
| Legal pages | `https://linksuite.brosync.ng/privacy` and `/terms` (hub), linked from every footer and signup form. Their contact line uses `CONTACT_EMAIL` when set, else "reply to any email from LinkSuite" |

### Security pass `sec-auth` (not yet deployed)

- Migrations `SecAuthPendingPassword` (column `users.pending_password_hash`) and `SecOrderPublicToken` (column
  `orders.public_token`, backfilled with a random token for every existing order, unique index) apply on API start.
- **Order links change.** Public order pages are now `/o/<32-character token>`; the 6-character code still shows on the page and in
  the seller's screens but `/o/<code>` and `GET /api/public/orders/<code>` answer 404. Links already sent in WhatsApp messages before
  the deploy stop working (customers can ask the seller); new orders get token links.
- **`INTERNAL_RENDER_KEY`** (new secret, recommended): set it once with
  `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh INTERNAL_RENDER_KEY` (e.g. `openssl rand -base64 48 | tr -d '\n/+='`).
  Compose passes it to the API as `InternalRender__Key` and to every web app as `INTERNAL_RENDER_KEY` (server-side only, never
  `NEXT_PUBLIC_`). The sites' own server renders send it in `X-Internal-Render`, which exempts them from the new per-IP limit on
  anonymous public reads (`/api/public/*`, `/api/listings*`, `/api/catalog*`, `.../availability`, school pages; 120 a minute per IP,
  `RateLimits__PublicReadsPerMinute`). Without it every visitor of a site shares the site container's IP bucket, so busy store or
  school pages would start answering 429. Then rebuild/restart everything: `docker compose -f docker-compose.vps.yml up -d --build`.
- The public order page has its own per-IP limit (`RateLimits__PublicOrdersPerMinute`, default 30; render secret exempt too).
- `X-Forwarded-For` is now believed only from loopback and `172.16.0.0/12` (Docker bridge networks). nginx on the host reaches the API
  through `127.0.0.1:5080`, so client IPs keep working; if a proxy ever sits elsewhere, add its network in `Program.ForwardedProxyNetworks`.
- `SMS_DAILY_CAP` (compose `Sms__DailyCap`, default 2000): platform-paid texts (sign-in and phone-check codes) stop for the day past it,
  with a warning in the API log; those texts now go only to Nigerian (+234) numbers.

### Web Push / installable apps (Wave 4, not yet deployed)

- Migration `Wave4WebPush` (tables `web_push_subscriptions`, `web_push_messages`) applies on API start.
- Push is **off** until both VAPID keys are in `/opt/linksuite/.env`. Generate the pair once, off the server:
  `npx web-push generate-vapid-keys` → put the public key in `WEB_PUSH_PUBLIC_KEY` and the private key with
  `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh WEB_PUSH_PRIVATE_KEY`; optional `WEB_PUSH_SUBJECT`
  (default `mailto:support@brosync.ng`). Compose passes them to the API as `WebPush__PublicKey`, `WebPush__PrivateKey`,
  `WebPush__Subject`. Then `docker compose -f docker-compose.vps.yml up -d api`. Never rotate the keys casually: every phone's
  subscription stops working and users must turn notifications on again.
- Check: `GET https://api.linksuite.brosync.ng/api/me/push` (signed in) answers `enabled: true`; the admin health page shows job `push`.
- The web apps need no new env: icons, `sw.js` and `offline.html` are in each app's `public/`, and each build gets a new worker
  version. Service workers only register over https on each app's own host.
- Outbound: the API makes HTTPS calls to `fcm.googleapis.com` (Android/Chrome) and other browser push services.

### Paid SMS (Wave 4, not yet deployed)

- Migration `Wave4Sms` (tables `sms_accounts`, `sms_ledger`, `sms_messages`, `sms_purchases`) applies on API start.
- SMS is **off** until `SMS_ENABLED=true` in `/opt/linksuite/.env`; while off nothing is queued, credit can't be bought and
  the delivery job doesn't run. Before switching on: a Termii account with a **registered sender ID** (approval takes days).
- Env (compose passes them as `Sms__*`):
  - `SMS_API_KEY`: secret, set with `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh SMS_API_KEY`.
  - `SMS_BASE_URL`: the account's own base URL from the Termii dashboard (default `https://api.ng.termii.com`).
  - `SMS_SENDER_ID`: the approved sender ID, 3 to 11 letters or digits (default `LinkSuite`).
  - `SMS_CHANNEL`: `dnd` (default; transactional, reaches DND numbers) or `generic` (doesn't reach DND numbers).
  - `SMS_PRICE_MINOR`: what a business pays per SMS page in kobo (default `500` = ₦5). Set it above Termii's per-page price.
  - `SMS_PROVIDER`: `Termii` (default in compose) or `Log` (texts only written to the API log).
  - Optional (no compose line; add one to change): `Sms__LowBalancePages` (20), `Sms__MinTopUpMinor` (100000),
    `Sms__MaxTopUpMinor` (50000000), `Sms__SignInCodesPerHour` (2), `Sms__DeliverySeconds` (15), `Jobs__SmsEnabled` (true).
- The API refuses to start if SMS is enabled with Termii and no key, or with a bad sender ID or channel.
- Then `docker compose -f docker-compose.vps.yml up -d api`. Check: admin console → SMS shows the Termii wallet balance; the
  health page shows job `sms`. Credit is bought through the platform payment provider (Payment settings), like boosts.
- Outbound: HTTPS to the Termii base URL.

### Demo data (not yet deployed)

- Migration `DemoData` applies on API start: columns `tenants.is_demo` (false), `tenants.demo_key` (unique when set),
  `tenants.demo_seeded_at`, `users.is_demo` (false). Nothing else changes for existing rows.
- Seed (on the VPS, one product or both; takes about a minute each, see the branch report for timings):
  `docker compose -f docker-compose.vps.yml exec -T api dotnet Saas.Api.dll demo seed --owner guysky19@gmail.com --product all`
  (`--product school` or `care` for one). It prints the demo businesses and the sign-in addresses it made. Nobody gets a password:
  every login signs in with an emailed code, and Gmail plus-addresses (`guysky19+principal@gmail.com`, ...) land in the owner's inbox.
  Student logins use the product's own `@students.schoollink.invalid` address and need a password set by the school (on the
  student's page) before use. Bulk parents and patients are on `@demo.linksuite.invalid` and never receive mail.
- Running it again does nothing for a product already seeded; `--reseed` deletes that product's demo businesses and builds them
  again (same names and numbers: the randomness has a fixed seed; dates move with today, Lagos time). A run cut short is replaced by the
  next run automatically.
- Status: `... dotnet Saas.Api.dll demo status`. Remove everything: admin console → Demo data → "Remove all demo data" (type
  REMOVE), or `... dotnet Saas.Api.dll demo remove --yes [--product school|care]`. Real businesses and the owner's account are never
  touched. Both seed and remove are audited (`demo.seed`, `demo.remove`).
- The owner's existing account is used as it is (made without a password only if missing). Demo businesses are left out of revenue,
  payments, reports, campaigns, SMS, partner leads and plan billing, and send no email except sign-in codes (see PLATFORM_API.md,
  "Demo data").

### Feature switches in the portals (not yet deployed)

- No migration, no settings. After the deploy, a feature turned off in the admin console (Off for everyone, a school or clinic forced
  off, or a parent/portal account forced off) is also refused (403 `feature_off`) in the parent app, the patient portal and on class
  devices, and hidden there. "Parent invites" is now "Parent app" (`school.parent_portal`) and `care.portal` covers the patient portal
  itself: switching either off for a business closes that business's portal (the account's list of children or patients still loads).
- Check: Features → `school.timetable` → force off a test school; that school's parent sees no Timetable and the API answers 403; put it back.

### CareLink theatre and telemedicine (Wave 4, not yet deployed)

- Migration `CareTheatreTelemedicine` applies on API start: tables `theatre_rooms`, `theatre_procedures`, `theatre_checklist_ticks`,
  `operation_notes`; columns `appointments.kind` (existing rows `InPerson`), `video_room_name`, `video_room_url`, `video_room_expires_at`;
  `care_assignments.procedure_id`. Nothing to configure for theatre.
- Telemedicine (Daily.co, the owner's choice) is **off** until `DAILY_ENABLED=true` in `/opt/linksuite/.env`; while off, video
  appointments can't be booked or joined and the screens hide the option.
- Env (compose passes them as `Daily__*`):
  - `DAILY_API_KEY`: secret (Daily dashboard → Developers), set with `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh DAILY_API_KEY`.
  - `DAILY_DOMAIN`: the Daily subdomain, such as `linksuite` for linksuite.daily.co (`linksuite.daily.co` also works).
  - `DAILY_ENABLED`: `true` to switch on.
- The API refuses to start with `DAILY_ENABLED=true` and no key or domain.
- In the Daily dashboard keep **recording off** for the domain: the API never asks for recording, but a domain-level setting would apply.
- Rooms are private, made on the first join and expire 2 hours after the appointment ends; Daily bills per participant minute.
- Then `docker compose -f docker-compose.vps.yml up -d api`. Check: book a video appointment for a test patient a few minutes ahead, join
  as the doctor from Appointments ("Join video") and as the patient from the portal; both should land in the same call.
- Outbound: HTTPS to `api.daily.co` from the API; browsers reach the `*.daily.co` call (daily-js is bundled into care-web, pinned in package-lock; no CDN).

### Bot protection: Cloudflare Turnstile (not yet deployed)

- Migration `BotProtectionSettings` applies on API start (table `platform_bot_protection_settings`, one row once saved). Nothing
  changes until a super admin switches it on; no `.env` value and no compose change (the secret lives only in the database, encrypted
  with the data-protection keys).
- Create the widget: Cloudflare dashboard → **Turnstile** → **Add widget** → name "LinkSuite" → hostname `linksuite.brosync.ng`
  (covers every product subdomain) → widget mode **Managed** → Create. Copy the **Site Key** and the **Secret Key**.
- Admin console → **Bot protection** (super admin) → paste both keys → switch on → Save. The web apps pick it up within 5 minutes
  (`GET /api/public/bot-protection` is cached that long by browsers).
- Protected: business and customer sign-up, email code requests, forgot-password, logins after one failed attempt, bookings and booking
  reviews, OrderLink orders (not from a store's own custom domain), property enquiries and reports, SchoolLink demo requests
  (full list in PLATFORM_API.md, "Bot protection").
- Outbound: HTTPS to `challenges.cloudflare.com` (API, 3-second timeout) and the browsers load `https://challenges.cloudflare.com/turnstile/v0/api.js`.
  If Cloudflare can't be reached the API lets the request through and logs `Turnstile siteverify could not be reached`
  (`docker compose -f docker-compose.vps.yml logs api | grep Turnstile`).
- Check: sign up on a product app in a private window (the widget is invisible unless Cloudflare wants a click); then
  `curl -s -o /dev/null -w '%{http_code}\n' -X POST https://api.linksuite.brosync.ng/api/auth/otp/request -H 'Content-Type: application/json' -d '{"email":"x@example.com"}'`
  answers 400 (no token). To switch it off again: Bot protection → off → Save.

### Least-privilege database user (not yet deployed)

Until now the API connects as `postgres` (superuser). After this deploy it serves requests as `linksuite_app` (rows only: no
CREATE/ALTER/DROP/TRUNCATE, not superuser, no BYPASSRLS) once `DB_APP_PASSWORD` is in `.env`; migrations and the startup seeding run
over `ConnectionStrings__Migrations` (postgres), which the compose file sets from `POSTGRES_PASSWORD`. Without `DB_APP_PASSWORD` the API
keeps connecting as postgres and logs a warning at startup ("The API connects to the database as 'postgres' because DB_APP_PASSWORD is not
set"), so deploying the code before the server step breaks nothing.

Server steps (once, after the code is deployed), from `/opt/linksuite`:

```bash
cd /opt/linksuite
# 1. Back up first.
bash deploy/backup-db.sh
# 2. Generate the password (44 characters, no ';' or quotes) and create the role with it. Order matters: the role must exist before
#    the API is told to use it.
DB_APP_PASSWORD="$(openssl rand -base64 33)"
docker compose -f docker-compose.vps.yml exec -T db \
  psql -U postgres -d saas -v ON_ERROR_STOP=1 -v app_password="$DB_APP_PASSWORD" -f - < deploy/db-least-privilege.sql
# 3. Store it in .env through set-secret.sh (it reads stdin when piped) and restart the API with it.
printf '%s\n' "$DB_APP_PASSWORD" | bash deploy/set-secret.sh DB_APP_PASSWORD
unset DB_APP_PASSWORD
# 4. (Only needed if the compose file on the server predates this change) ConnectionStrings__Migrations must point at postgres:
grep -n 'ConnectionStrings__Migrations' docker-compose.vps.yml
```

Verify:

```bash
docker compose -f docker-compose.vps.yml logs api --since 5m | grep -iE "DB_APP_PASSWORD|error|fail" || echo "no warnings"
docker compose -f docker-compose.vps.yml exec -T db psql -U postgres -d saas -c \
  "SELECT usename, count(*) FROM pg_stat_activity WHERE datname = 'saas' GROUP BY usename;"   # linksuite_app holds the API's connections
docker compose -f docker-compose.vps.yml exec -T db psql -U postgres -d saas -c \
  "SELECT rolsuper, rolbypassrls, rolcreatedb, rolcreaterole FROM pg_roles WHERE rolname = 'linksuite_app';"   # all f
curl -s https://api.linksuite.brosync.ng/health   # Healthy
```

Then sign in on one app and save something. Re-running the SQL is safe (it also resets the password: run step 2 and 3 together to
rotate it). Tables added by later migrations get the same grants automatically (`ALTER DEFAULT PRIVILEGES FOR ROLE postgres`).
Roll back: `sed -i '/^DB_APP_PASSWORD=/d' .env && docker compose -f docker-compose.vps.yml up -d api` (back to postgres).
The break-glass and demo commands (`dotnet Saas.Api.dll admin ...`, `demo ...`) run inside the api container and use the same limited
role; they only change rows. `deploy/backup-db.sh` keeps using postgres.

### Verified at go-live (2 Nov 2026)

- 11 containers up; all 10 `https://…linksuite.brosync.ng/` return 200 (API root 302 → `/docs`); `https://api.linksuite.brosync.ng/health` = Healthy; HTTP → HTTPS 301.
- 65 EF migrations applied, 190 tables, plans seeded for all 7 products.
- CORS allows LinkSuite origins only; web bundles contain `https://api.linksuite.brosync.ng` and no `localhost:5080`; hub links point at the product subdomains.
- Health Tutor `https://healthtutor.api.brosync.ng/health` = 200 throughout (≈20 ms even during builds).
- LinkSuite idle usage ≈ 1 GB RAM total.

### Deploy an update

1. Laptop: commit and `git push` in `6saas` (remote `git@github-brosync:brosynctechnologies/Linksuites.git`).
2. VPS (builds one image at a time, then `up -d`):

```bash
ssh healthtutor-vps 'nohup bash /opt/linksuite/deploy/update-vps.sh > /root/linksuite-build.log 2>&1 &'
ssh healthtutor-vps 'tail -n 30 /root/linksuite-build.log'
```

Rebuild only some services: `bash /opt/linksuite/deploy/update-vps.sh api orders`.  
Changing any `*_URL` in `.env` requires rebuilding the web apps (values are baked into bundles); changing secrets only needs `docker compose -f docker-compose.vps.yml up -d api`.

Useful: `docker compose -f docker-compose.vps.yml logs -f api`, `… ps`, `docker stats --no-stream`.

From a Windows laptop, PowerShell mangles nested quotes in `ssh host "…"`. Pipe a script instead: `(Get-Content -Raw script.sh) -replace "`r","" | ssh healthtutor-vps "bash -s"`.

### Still open

| Item | Effect until done |
|------|-------------------|
| Paystack **live** key | `PAYSTACK_SECRET_KEY` is a **test** key (`sk_test_…`, set and verified with Paystack on 3 Nov 2026), so platform payments taken on Paystack (plan upgrades, course sales, short-lets, boosts) work in test mode only. Platform webhook: `https://api.linksuite.brosync.ng/api/webhooks/paystack` (unsigned requests → 401). Go live: set the `sk_live_…` key with `set-secret.sh PAYSTACK_SECRET_KEY` and the live webhook URL in Paystack. Businesses add their own Paystack keys in their product settings |
| Email | **Working since 2 Nov 2026 via Gmail SMTP** (`smtp.gmail.com:587` StartTls, from/user `brosynctechnologies@gmail.com`, Google app password in `.env` as `SMTP_PASSWORD`, 16 letters; change with `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh SMTP_PASSWORD`). Sender display name: emails a business sends to its own customers/parents/patients use the business, school or clinic name from the payload (`EmailTemplates.SenderName` in `Notifications.cs`); all other emails use `EMAIL_FROM_NAME` (LinkSuite). Those business emails also set Reply-To: InvoiceLink settings email, else BookLink business email, else the active owner's account email (`NotificationDispatcher.BusinessReplyToAsync`). Delivery status is in table `notifications` (`status`, `attempts`, `error`); failures retry 5 times then stay `Failed`. With `SMTP_HOST` empty the API falls back to logging emails. Gmail limit ≈ 500/day; later move to a `@brosync.ng` sender (Brevo or WhoGoHost) — needs SPF/DKIM records, and note `brosync.ng`/`mail.brosync.ng`/MX currently point at this VPS, which runs no mail server (user confirmed no `@brosync.ng` mailboxes are used) |
| R2 keys + `STORAGE_PROVIDER=R2` | Uploads stay on the VPS disk (volume); course video processing runs FFmpeg on the shared CPU. With R2, also create a second bucket with **no public access** and set `R2_PRIVATE_BUCKET` (every `private/` key: ID documents, patient results, school report cards and receipts); the API refuses to start on R2 without it |
| `CONTACT_EMAIL` | Empty: the hub shows no "Email us" link and the privacy policy and terms point people at replying to a LinkSuite email. Set a public support address, then rebuild `hub` (it is baked into the bundle) |
| Optional: basic auth / IP allow-list on `admin.linksuite.brosync.ng` | Admin login page is public (protected by app login only) |

To add a secret: edit `/opt/linksuite/.env`, then `cd /opt/linksuite && docker compose -f docker-compose.vps.yml up -d api`.

### Data Protection certificate (security pass) — one-time setup

The API encrypts businesses' Paystack keys and CareLink clinical text with ASP.NET Data Protection keys stored in `data_protection_keys`.
Until a certificate is configured those keys sit in the table unencrypted, so a database dump alone can decrypt the data. With
`DATA_PROTECTION_CERT_PATH` set, every key is written encrypted with the certificate; `security rotate-data-keys` then moves the existing
data onto such a key and deletes the old plain ones. Keep a copy of the PFX and its password off the server (password manager): without
it, the encrypted columns can't be read after a restore.

```bash
# 1. Make the certificate (10 years) on the VPS, readable only by the API container's user (uid 1654).
sudo mkdir -p /opt/linksuite/secrets && cd /opt/linksuite/secrets
PASS=$(openssl rand -base64 32)
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -subj "/CN=linksuite-data-protection" \
  -keyout dp.key -out dp.crt
openssl pkcs12 -export -inkey dp.key -in dp.crt -out dataprotection.pfx -passout "pass:$PASS"
shred -u dp.key && rm dp.crt
sudo chown 1654:1654 dataprotection.pfx && sudo chmod 400 dataprotection.pfx
sudo chmod 700 /opt/linksuite/secrets && sudo chown 1654:1654 /opt/linksuite/secrets
echo "$PASS"   # store it in the password manager, then:

# 2. The password first (set-secret.sh prompts without echo and restarts the API; with no path set yet nothing changes), then the path
#    (the path's value isn't secret, so the same script is fine; this restart starts writing new keys encrypted).
bash /opt/linksuite/deploy/set-secret.sh DATA_PROTECTION_CERT_PASSWORD
bash /opt/linksuite/deploy/set-secret.sh DATA_PROTECTION_CERT_PATH     # value: /run/linksuite-secrets/dataprotection.pfx
docker compose -f /opt/linksuite/docker-compose.vps.yml logs api --since 2m | grep -i -E "certificate|error" || true
cd /opt/linksuite

# 3. Back up the database first, then stop the API so no running instance keeps writing with a key about to be deleted.
bash deploy/backup-db.sh
docker compose -f docker-compose.vps.yml stop api
docker compose -f docker-compose.vps.yml run --rm --no-deps api security rotate-data-keys --dry-run
docker compose -f docker-compose.vps.yml run --rm --no-deps api security rotate-data-keys
docker compose -f docker-compose.vps.yml up -d api
```

`--dry-run` lists how many values in which columns would be re-encrypted. The real run creates a certificate-protected key, re-encrypts
them in one transaction, and deletes the unencrypted keys; it stops without changing anything if a value can't be decrypted. Running it
again prints "Nothing to do". Side effect: links signed with an old key (an email-confirmation or password-reset link sent before the run)
stop working; ask for a new one. When the certificate is renewed, put the old PFX in `DataProtection__PreviousCertificatePaths__0` (same
password) so keys written under it stay readable.

### Private course media and photo originals (security pass) — one-time move

New uploads already go to private storage: course videos (the upload and its HLS files, in a random folder), lesson files (served only
through signed `/api/course-files/...` links, as downloads, with the type read from the file), and photo originals waiting for processing
(under random names, camera metadata removed). Files uploaded before this release are still under the old public keys until moved:

```bash
cd /opt/linksuite
docker compose -f docker-compose.vps.yml stop api
docker compose -f docker-compose.vps.yml run --rm --no-deps api security move-private-media --dry-run
docker compose -f docker-compose.vps.yml run --rm --no-deps api security move-private-media
docker compose -f docker-compose.vps.yml up -d api
```

Works the same on the uploads volume and on R2. It copies each file, saves the row, then deletes the old file, so it is safe to stop and
run again; a second run reports "Moved 0 file(s)". Video thumbnails stay public (the course page shows them).

### Custom domains for OrderLink stores (Wave 3) — one-time setup

How it works: an OrderLink Pro owner sets a domain in Store settings and adds two DNS records: one pointing it here (subdomain:
`CNAME shop → stores.linksuite.brosync.ng`; apex: `A @ → <VPS IPv4>`) and one proving it is theirs (`TXT _linksuite-verify.shop →
<the store's random code>`, shown in Store settings; `_linksuite-verify` for an apex). The API verifies a domain only when BOTH are in
place: pointing here alone proves nothing, since every site this nginx already serves (Health Tutor, LinkSuite's own hosts) points
here too. A claim that isn't verified within 7 days (pending or failed) is released by the API's job and the owner is emailed, so
nobody can sit on someone else's domain. `deploy/custom-domains.sh`, run by root's cron every 5 minutes, asks the API
(`http://127.0.0.1:5080/api/internal/custom-domains`, shared secret sent from a 600 temp file via `curl --config`, never on the
command line) which domains to serve, and for each:
- refuses it ("already served by this server", reported as failed) when any nginx config outside its own folder already has that
  `server_name` (exact or wildcard; read from `nginx -T`);
- gets a Let's Encrypt certificate under its own lineage `linksuite-<domain>` (`certbot certonly --webroot -w /var/www/certbot
  --cert-name linksuite-<domain>`), and only ever points `ssl_certificate` at `/etc/letsencrypt/live/linksuite-<domain>/`, never at a
  lineage it didn't create;
- writes `/etc/nginx/sites-available/linksuite-custom/<domain>.conf` (HTTP → HTTPS, proxy to the orders container on `127.0.0.1:3700`
  with the orders block's headers) and runs `nginx -t`: any error or any `conflicting server name` warning takes the new site out
  again and reports it failed.

It then reloads nginx, reports back, and deletes its own sites (only `*.conf` in its folder) for domains no longer listed (removed,
plan lapsed, business suspended, released). It changes nothing when the API doesn't answer or `nginx -t` already fails or warns. The
`orders` web app serves the store at `/` for a live domain (`web/src/proxy.ts`).

Apply once, as root on the VPS, after deploying the code that contains `deploy/custom-domains.sh` (rebuild `api` and `orders`):

1. DNS for the target: `stores.linksuite.brosync.ng` must resolve to this VPS. The `*.linksuite` wildcard already does; check with
   `dig +short stores.linksuite.brosync.ng` (must print the VPS IPv4). Note the VPS's public IPv4 (`curl -4 -s ifconfig.me`).
2. `.env` (`/opt/linksuite/.env`):
   ```bash
   CUSTOM_DOMAINS_TARGET=stores.linksuite.brosync.ng
   CUSTOM_DOMAINS_APEX_IP=<the VPS public IPv4>
   CUSTOM_DOMAINS_EMAIL=brosynctechnologies@gmail.com
   # Every host the OTHER sites on this nginx serve, comma-separated (Health Tutor's, and any non-LinkSuite site added later).
   # brosync.ng and all its subdomains are already refused (CustomDomains:Reserved), as are LinkSuite's own hosts; list them
   # anyway for clarity. A store can't claim these, anything under them, or a parent of them.
   CUSTOM_DOMAINS_FORBIDDEN=healthtutor.api.brosync.ng,healthtutor.brosync.ng
   ```
   (check the real list with `nginx -T 2>/dev/null | grep -E '^\s*server_name'`).
   and the secret (`openssl rand -hex 32`): `ssh -t healthtutor-vps bash /opt/linksuite/deploy/set-secret.sh CUSTOM_DOMAINS_HOST_SECRET`.
   Then `cd /opt/linksuite && docker compose -f docker-compose.vps.yml up -d api`.
3. Webroot and site folder: `mkdir -p /var/www/certbot/.well-known/acme-challenge /etc/nginx/sites-available/linksuite-custom`.
4. Catch-all answers ACME challenges: in `/etc/nginx/sites-available/00-catch-all`, replace the port-80 server's `return 444;` with
   ```nginx
       location /.well-known/acme-challenge/ { root /var/www/certbot; }
       location / { return 444; }
   ```
   (the repo copy `deploy/nginx/00-catch-all.conf` already has this; the 443 server is unchanged).
5. Include the custom sites inside nginx's `http` block: `echo 'include /etc/nginx/sites-available/linksuite-custom/*.conf;' >
   /etc/nginx/conf.d/linksuite-custom.conf` (Ubuntu's `nginx.conf` includes `conf.d/*.conf` in `http`).
6. `nginx -t && systemctl reload nginx`. Check the webroot: `echo ok > /var/www/certbot/.well-known/acme-challenge/ping && curl -s
   http://stores.linksuite.brosync.ng/.well-known/acme-challenge/ping` prints `ok`; then `rm /var/www/certbot/.well-known/acme-challenge/ping`.
7. Check the API side (the secret goes through stdin, not the command line):
   `grep '^CUSTOM_DOMAINS_HOST_SECRET=' /opt/linksuite/.env | cut -d= -f2- | sed 's/.*/header = "X-Host-Secret: &"/' | curl -s
   --config - "http://127.0.0.1:5080/api/internal/custom-domains?format=text"` prints `# end` (plus any verified domains).
8. Run the script once by hand: `chmod +x /opt/linksuite/deploy/custom-domains.sh && /opt/linksuite/deploy/custom-domains.sh`
   (no domains yet: it prints nothing and exits 0).
9. Cron (`crontab -e` as root):
   ```
   */5 * * * * /opt/linksuite/deploy/custom-domains.sh >> /var/log/linksuite-custom-domains.log 2>&1
   ```
10. Renewals: `certbot.timer` renews these certificates like the main one; each `linksuite-<domain>` lineage was issued with
    `--deploy-hook "systemctl reload nginx"`, which certbot keeps for renewals (check: `grep renew_hook
    /etc/letsencrypt/renewal/linksuite-*.conf` shows `systemctl reload nginx`). Also safe to add once, for every lineage:
    `printf '#!/bin/sh\nsystemctl reload nginx\n' > /etc/letsencrypt/renewal-hooks/deploy/reload-nginx && chmod +x
    /etc/letsencrypt/renewal-hooks/deploy/reload-nginx`.

Upgrading from the first Wave 3 version (before the TXT proof): the migration `CustomDomainOwnership` puts every existing claim back
to "Waiting for DNS" with a new code and 7 days to add the TXT record, so the next script run removes their sites until they verify
again. Certificates the old script issued under `/etc/letsencrypt/live/<domain>` are no longer used; delete each with `certbot delete
--cert-name <domain>` only after checking (`certbot certificates`) that it is not another site's (Health Tutor's or LinkSuite's own).

Troubleshooting: a store's status and error are in Store settings → Custom domain (and in `tenants.custom_domain_*`). A certificate
failure (or "already served by this server") is retried no sooner than an hour later (Let's Encrypt allows 5 failed validations per
name per hour). To take a domain off by hand, clear it in the database (`UPDATE tenants SET custom_domain = NULL, custom_domain_status
= NULL, custom_domain_token = NULL, custom_domain_pending_since = NULL WHERE custom_domain = '…'`); the next run deletes its site.
Log: `/var/log/linksuite-custom-domains.log`.

---

## Decision so far

- LinkSuite **can** share the Health Tutor VPS for launch/early traffic.
- Health Tutor is **live** and must not be broken (billing + SMS).
- **Every app gets its own subdomain** under `linksuite.brosync.ng` (decided 2 Nov 2026; replaces an earlier "products on paths" idea). No Next.js `basePath` is needed.
- LinkSuite needs production Dockerfiles/compose (mostly missing), first git commit + remote, and secrets before install.
- Prefer **CI-built images** and **R2 for media**; cap the API container CPU/RAM so FFmpeg cannot starve Health Tutor.

---

## Shared VPS (already in use by Health Tutor)

| Item | Value |
|------|--------|
| IP | `2.24.52.244` |
| Hostname | `srv2119772` |
| OS | Ubuntu 22.04.5 LTS |
| Specs | 4 vCPU, 15 GB RAM, 194 GB disk (~184 GB free as of Nov 2026) |
| SSH alias (laptop) | `ssh healthtutor-vps` → `root@2.24.52.244` with `~/.ssh/healthtutor-vps` |
| Public ports | **22, 80, 443 only** (UFW + Docker ports bound to 127.0.0.1) |
| nginx | Installed; Health Tutor site at `/etc/nginx/sites-available/smartplay` |
| Certbot | Active; renews via `certbot.timer` |

### Health Tutor on this box (do not disturb)

| Item | Value |
|------|--------|
| Code | `/opt/smartplay` → `git@github.com:brosynctechnologies/smartplay-microservices.git` |
| Public API | https://healthtutor.api.brosync.ng |
| Admin | https://healthtutor.api.brosync.ng/admin/ (basic auth: user `admin`, password in `/root/admin-panel-password.txt`) |
| Compose | `docker compose -f docker-compose.yml -f docker-compose.vps.yml` |
| Env | `/opt/smartplay/.env` (`DB_ROOT_PASSWORD`, `RABBITMQ_*`, `PISI_SECRET`) |
| Stack | MySQL 8, RabbitMQ, .NET 8 microservices (ingress/processor/content/sms/user/ussd/admin) |
| Localhost ports | 3306 (MySQL), 5000 (ingress), 5005 (ussd), 5010 (admin), 15672 (RabbitMQ UI) |

**Rule:** LinkSuite uses **separate** Docker network, **PostgreSQL** (not MySQL), and **localhost-only** app ports. Public traffic only via **new** nginx server blocks + Let’s Encrypt. Never re-run Health Tutor’s `deploy/setup-vps.sh` blindly (it resets UFW).

---

## What LinkSuite is

Multi-product SaaS (“LinkSuite”) from *Six SaaS Product Build Plans*:

| App folder | Product | Local port (dev) |
|------------|---------|------------------|
| `hub-web` | Hub (links to all products) | 3600 |
| `web` | OrderLink (WhatsApp orders) | 3700 |
| `invoice-web` | InvoiceLink | 3800 |
| `booking-web` | BookLink | 3900 |
| `course-web` | LearnLink | 4000 |
| `property-web` | PropertyLink | 4100 |
| `school-web` | SchoolLink | 4200 |
| `admin-web` | Platform admin | 4300 |
| `care-web` | CareLink | 4400 |
| `api` | Shared ASP.NET Core 10 API | 5080 |

- **DB:** PostgreSQL + PostGIS (`docker-compose.yml` uses `postgis/postgis:17-3.5`, host port `55432` for local).
- **API Dockerfile:** `api/Dockerfile` exists (includes FFmpeg).
- **Web apps:** Next.js 16; **no** `output: "standalone"` yet; **no** production Dockerfiles.
- **No** production `docker-compose` for full stack yet.
- Git: initial commit `7a9708c` pushed to `brosynctechnologies/Linksuites` (2 Nov 2026). `.superpowers/` (agent scratch) and all `.env*.local` are git-ignored.

---

## DECIDED (2 Nov 2026): one subdomain per app

DNS is at WhoGoHost (nameservers `nsa.whogohost.com` / `nsb.whogohost.com`), zone `brosync.ng`. Host field is only the left part (e.g. `api.linksuite`); do **not** append `.brosync.ng`. All records are **A → `2.24.52.244`**.

| App | Public URL | WhoGoHost host field | nginx → localhost | DNS status (2 Nov 2026, via 8.8.8.8) |
|-----|------------|----------------------|-------------------|--------------------------------------|
| Hub | `https://linksuite.brosync.ng` | `linksuite` | `127.0.0.1:3600` | Resolves |
| API | `https://api.linksuite.brosync.ng` | `api.linksuite` | `127.0.0.1:5080` | Resolves |
| OrderLink | `https://orders.linksuite.brosync.ng` | `orders.linksuite` | `127.0.0.1:3700` | Resolves |
| InvoiceLink | `https://invoices.linksuite.brosync.ng` | `invoices.linksuite` | `127.0.0.1:3800` | Resolves |
| BookLink | `https://book.linksuite.brosync.ng` | `book.linksuite` | `127.0.0.1:3900` | Resolves |
| LearnLink | `https://learn.linksuite.brosync.ng` | `learn.linksuite` | `127.0.0.1:4000` | Resolves |
| PropertyLink | `https://property.linksuite.brosync.ng` | `property.linksuite` | `127.0.0.1:4100` | Resolves |
| SchoolLink | `https://school.linksuite.brosync.ng` | via wildcard `*.linksuite` | `127.0.0.1:4200` | Resolves |
| CareLink | `https://care.linksuite.brosync.ng` | via wildcard `*.linksuite` | `127.0.0.1:4400` | Resolves |
| Platform admin | `https://admin.linksuite.brosync.ng` | `admin.linksuite` | `127.0.0.1:4300` | Resolves |

Example customer-facing links after deploy: store `https://orders.linksuite.brosync.ng/mama-put`, order `…/o/ABC123`, invoice `https://invoices.linksuite.brosync.ng/i/{token}`, booking page `https://book.linksuite.brosync.ng/{slug}`.

### WhoGoHost record limit (resolved 2 Nov 2026)

WhoGoHost allows only 8 records here. The user added the wildcard `*.linksuite` A → `2.24.52.244`; all 10 names plus any made-up `X.linksuite.brosync.ng` now resolve (verified via 8.8.8.8). Options that were considered, kept for reference:

1. **Wildcard record (preferred):** delete one of the explicit `*.linksuite` records (e.g. `property.linksuite`), then add **one** record: host `*.linksuite`, type A, value `2.24.52.244`. A wildcard answers for every `X.linksuite.brosync.ng` that has no explicit record, so school, care and the deleted one all resolve, and future products need no new records. Verify with `Resolve-DnsName school.linksuite.brosync.ng -Server 8.8.8.8`.
2. If WhoGoHost rejects `*`: ask WhoGoHost support to raise the limit or add the two records.
3. Last resort: move DNS for `brosync.ng` to Cloudflare (free, no practical record limit). Must recreate **every** existing record first, including `healthtutor.api` and the `MX 0 brosync.ng` mail record, or Health Tutor and email break.

Wildcard side effect: any made-up name (e.g. `junk.linksuite.brosync.ng`) reaches the VPS. nginx must have a catch-all `default_server` for unknown hosts that returns `444`, so they never land on Health Tutor or a LinkSuite app (see nginx sketch).

Certificates: still use HTTP-01 with each name listed explicitly in certbot (no wildcard certificate needed).

### Why one subdomain per app is the better layout

- Each app has its own browser origin, so a script bug in one app cannot read another app's login, including admin's. This removes the shared-origin risk discussed earlier.
- No `basePath` and no redirect rewrites in app code; apps run exactly as in local dev.
- The API builds every link from config (`AppUrls` in `api/src/Saas.Application/Common/Abstractions.cs`), so only config changes.
- Moving a product to a separate domain later (e.g. `orderlink.ng`) is DNS + config + rebuild of that app + an nginx redirect from the old host. Users log in again on that product; browser-saved carts/drafts stay on the old host.
- As of 2 Nov 2026 the web apps have no `dangerouslySetInnerHTML`, `innerHTML =`, `eval` or `new Function`, and the API sets no cookies (bearer tokens only).

### Code changes required before deploy (not done yet)

1. Each Next app `next.config.ts`: add `output: "standalone"` (no `basePath`).
2. Dockerfile per web app (or one shared multi-stage Dockerfile with a build arg for the app folder).
3. `docker-compose.vps.yml`: PostGIS, API, nine web apps; ports `127.0.0.1:…` only; API `deploy.resources.limits` (e.g. 2 CPUs, 3G RAM).

### Production config values

API (`/opt/linksuite/.env` → `App__*`, `Cors__*`):

```
App__WebBaseUrl=https://orders.linksuite.brosync.ng
App__ApiBaseUrl=https://api.linksuite.brosync.ng
App__ProductWebUrls__invoices=https://invoices.linksuite.brosync.ng
App__ProductWebUrls__bookings=https://book.linksuite.brosync.ng
App__ProductWebUrls__courses=https://learn.linksuite.brosync.ng
App__ProductWebUrls__property=https://property.linksuite.brosync.ng
App__ProductWebUrls__school=https://school.linksuite.brosync.ng
App__ProductWebUrls__admin=https://admin.linksuite.brosync.ng
App__ProductWebUrls__care=https://care.linksuite.brosync.ng
Cors__Origins__0=https://orders.linksuite.brosync.ng
Cors__Origins__1=https://invoices.linksuite.brosync.ng
Cors__Origins__2=https://book.linksuite.brosync.ng
Cors__Origins__3=https://learn.linksuite.brosync.ng
Cors__Origins__4=https://property.linksuite.brosync.ng
Cors__Origins__5=https://school.linksuite.brosync.ng
Cors__Origins__6=https://admin.linksuite.brosync.ng
Cors__Origins__7=https://care.linksuite.brosync.ng
Cors__Origins__8=https://linksuite.brosync.ng
```

Web apps (build-time; `NEXT_PUBLIC_*` are baked into the bundle):

```
NEXT_PUBLIC_API_URL=https://api.linksuite.brosync.ng
NEXT_PUBLIC_SITE_URL=https://<app>.linksuite.brosync.ng   # per app
# hub only:
NEXT_PUBLIC_ORDERLINK_URL=https://orders.linksuite.brosync.ng
NEXT_PUBLIC_INVOICELINK_URL=https://invoices.linksuite.brosync.ng
NEXT_PUBLIC_BOOKLINK_URL=https://book.linksuite.brosync.ng
NEXT_PUBLIC_LEARNLINK_URL=https://learn.linksuite.brosync.ng
NEXT_PUBLIC_PROPERTYLINK_URL=https://property.linksuite.brosync.ng
NEXT_PUBLIC_SCHOOLLINK_URL=https://school.linksuite.brosync.ng
NEXT_PUBLIC_CARELINK_URL=https://care.linksuite.brosync.ng
NEXT_PUBLIC_ADMIN_URL=https://admin.linksuite.brosync.ng
```

### nginx sketch (`/etc/nginx/sites-available/linksuite`)

```nginx
map $host $linksuite_upstream {
    linksuite.brosync.ng            127.0.0.1:3600;
    orders.linksuite.brosync.ng     127.0.0.1:3700;
    invoices.linksuite.brosync.ng   127.0.0.1:3800;
    book.linksuite.brosync.ng       127.0.0.1:3900;
    learn.linksuite.brosync.ng      127.0.0.1:4000;
    property.linksuite.brosync.ng   127.0.0.1:4100;
    school.linksuite.brosync.ng     127.0.0.1:4200;
    care.linksuite.brosync.ng       127.0.0.1:4400;
}

server {
    server_name linksuite.brosync.ng orders.linksuite.brosync.ng invoices.linksuite.brosync.ng
                book.linksuite.brosync.ng learn.linksuite.brosync.ng property.linksuite.brosync.ng
                school.linksuite.brosync.ng care.linksuite.brosync.ng;
    client_max_body_size 50m;
    location / { proxy_pass http://$linksuite_upstream; include /etc/nginx/proxy_params; }
}
server {
    server_name admin.linksuite.brosync.ng;
    add_header X-Frame-Options DENY always;
    add_header X-Robots-Tag "noindex, nofollow" always;
    location / { proxy_pass http://127.0.0.1:4300; include /etc/nginx/proxy_params; }
}
server {
    server_name api.linksuite.brosync.ng;
    client_max_body_size 500m;   # course video uploads; lower if R2 direct upload is used
    location / { proxy_pass http://127.0.0.1:5080; include /etc/nginx/proxy_params; }
}
```

Catch-all for unknown hosts (needed once the wildcard DNS record exists). Check first that Health Tutor's `smartplay` site is not already `default_server`; only one server per port may be:

```nginx
server { listen 80 default_server; server_name _; return 444; }
# after certbot, also: listen 443 ssl default_server; with any existing cert + return 444;
```

Then: `certbot --nginx --redirect -d linksuite.brosync.ng -d api.linksuite.brosync.ng -d orders.linksuite.brosync.ng -d invoices.linksuite.brosync.ng -d book.linksuite.brosync.ng -d learn.linksuite.brosync.ng -d property.linksuite.brosync.ng -d school.linksuite.brosync.ng -d care.linksuite.brosync.ng -d admin.linksuite.brosync.ng` (all names must resolve first).

Optional hardening: restrict `admin.linksuite.brosync.ng` with nginx basic auth or an IP allow-list (same idea as Health Tutor `/admin/`).

---

## What we need from the user (checklist)

Copy answers into this section when received:

### 1. DNS / hostnames (required)

- [x] URL scheme: one subdomain per app (table above)
- [x] All 10 names resolve to `2.24.52.244` (wildcard `*.linksuite` covers school + care; verified 2 Nov 2026)

### 2. Git remote (required)

- [x] First commit of 6saas completed (`7a9708c`)
- [x] Private GitHub repo: https://github.com/brosynctechnologies/Linksuites
- [x] VPS deploy key generated: `/root/.ssh/linksuite_deploy` (comment `linksuite-vps`); SSH alias `github-linksuite` in `/root/.ssh/config` (Health Tutor keeps `Host github.com` → `smartplay_deploy`)
- [ ] **User:** add the public key below as a **read-only** deploy key on the Linksuites repo (Settings → Deploy keys → Add deploy key, title `linksuite-vps`, leave "Allow write access" unchecked)

```
ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIPHw/qPdmxoJnPFpkS8yehCW7SZTChJyXEQAdE2CfNUZ linksuite-vps
```

VPS clone command once the key is added:

```bash
git clone git@github-linksuite:brosynctechnologies/Linksuites.git /opt/linksuite
```

Test access first: `ssh -T git@github-linksuite` should greet with the repo name.

### 3. Secrets / integrations (required for real traffic)

| Setting | Status | Notes |
|---------|--------|-------|
| `Jwt:SigningKey` | done | 32+ random chars; generate on server if needed |
| Postgres password | done | Separate from Health Tutor MySQL root |
| `Paystack:SecretKey` | test key | Platform payments when Paystack is the chosen provider, and refunds and checks of payments Paystack took (courses, short-lets, boosts, plan upgrades) |
| Payment switch (admin console) | done | **Online payment is off** after the `PlanBankTransfer` migration: businesses pay for plans by bank transfer to OPay 9067382888 (Brosync Technologies) and a finance admin confirms each one in Money → Bank transfers; course sales, short-lets and boosts are unavailable until it is switched on. The switch, the plan provider and the bank details are in Money → Payment settings (super admin); they are no longer env settings, and changes apply without a restart. Switching on needs the chosen provider's keys in the env below |
| `Billing:PlanProvider` + `Opay:*` | optional | Default provider until an admin picks one in Payment settings: `paystack` (default) or `opay`. The chosen provider is used for every platform payment: plans, course sales, short-let stays and listing boosts. Provider keys stay in env. To use OPay: set the OPAY_* values (`OPAY_MERCHANT_ID`, `OPAY_PUBLIC_KEY`, `OPAY_SECRET_KEY` via `set-secret.sh`, and `OPAY_BASE_URL=https://api.opaycheckout.com`, **required in production**: empty or the sandbox host counts as not configured there unless `OPAY_ALLOW_SANDBOX_IN_PRODUCTION=true`), then restart the api and choose OPay in Payment settings. An unknown `BILLING_PROVIDER` stops the api at startup. OPay callback URL (plans, courses, stays and boosts): `https://api.linksuite.brosync.ng/api/webhooks/opay`. Payments taken on Paystack before a switch keep verifying and refunding with Paystack, so keep `PAYSTACK_SECRET_KEY` set after switching. Stay cancellations and course refunds of OPay payments go through OPay's refund API (`/api/v1/international/payment/refund/create`); the first live refund should be watched in the OPay dashboard, since the refund endpoint was implemented from OPay's docs and not yet tried on the sandbox. Migration `Wave3SalesProviders` adds `provider` (existing rows `paystack`) and `rechecked_at` to course orders, stays and boosts |
| Email | done | Gmail SMTP (see "Still open" for moving to a `@brosync.ng` sender) |
| `Storage:Provider=R2` + R2 keys | [ ] | **Strongly recommended** before course/property media |
| `Platform:AdminEmails` | done | First super-admin email(s) |
| Product Paystack keys | later | Per-tenant invoice Paystack can wait |
| `Payouts:AutomaticTransfers` (`Payouts__AutomaticTransfers`) | off | **Leave off until the live Paystack key is in place and the dashboard steps below are done.** When on, Finance's "Send" in Money → Payouts pays a tutor/host by Paystack Transfer from the platform's Paystack balance; Paystack's `transfer.success` / `transfer.failed` / `transfer.reversed` webhooks (same URL as payments) and a 5-minute re-check job settle it. Failed or reversed transfers go back to the business's available balance and Finance is emailed. When off, Finance pays by hand and marks payouts paid (unchanged). Sellers must pick their bank from the list (the account name is checked with the bank) once it is on |
| `Payouts:PaystackSubaccounts` (`Payouts__PaystackSubaccounts`) | off | When on, a tutor/host can turn on "direct settlement" in Earnings: a Paystack subaccount is created for their checked bank account, and each course sale or short-let paid with Paystack is split at checkout (`subaccount` + `transaction_charge` = the platform fee, `bearer=account`). Paystack then settles the seller's share to their bank itself; those earnings show as "Paid by Paystack" and never enter payouts. Sales paid with another provider (OPay) are not split |
| `Payouts:RecheckAfter` | default | How long a transfer stays in flight before the re-check job asks Paystack (`00:10:00`). `Jobs:PayoutsEnabled=false` stops the job |

#### Paystack dashboard steps for automatic payouts (before switching `Payouts:AutomaticTransfers` on)

1. Use the **live** secret key (`Paystack:SecretKey`); transfers and subaccounts use the platform's own key, the same one as course/stay payments.
2. **Turn off transfer OTP**: Paystack asks for an OTP on every transfer by default, and an API can't give one, so transfers would wait at status `otp` (the console shows "Waiting for OTP" and Finance is emailed). In the Paystack dashboard: Settings → Preferences → Transfers, untick "Confirm transfers before sending" / OTP (or call `POST /transfer/disable_otp` then `POST /transfer/disable_otp_finalize` with the OTP Paystack sends to the business phone). Paystack may require the account to be on a plan that allows disabling OTP; ask Paystack support if the option is greyed out.
3. Webhook URL (Settings → API Keys & Webhooks): `https://api.linksuite.brosync.ng/api/webhooks/paystack` (already set for payments; transfer events arrive on it, signed with the same key).
4. Fund the Paystack **balance** (Transfers are paid from it, `source: balance`). Course sales and stays settle to the bank account by default; either keep enough in the balance or ask Paystack to keep settlements in the balance.
5. Then set `Payouts__AutomaticTransfers=true` and restart the api. Existing sellers whose account was typed by hand show "Not checked with the bank" in Money → Payouts; ask them to re-save it by picking their bank, or pay them by hand while automatic transfers are off.
6. For subaccounts: nothing extra in the dashboard; set `Payouts__PaystackSubaccounts=true`. Refunds of split payments come out of the platform's Paystack balance (the seller already has their share). Sellers can't refund those sales themselves; Finance refunds them from the admin console (`POST /api/admin/course-orders/{id}/refund`, `POST /api/admin/stays/{id}/refund`), and every platform refund of a split sale posts a clawback (a negative earning taken from the seller's next payouts) and emails Finance (`payout.clawback`) with the amount. If the seller has no further sales, recover it by hand.
7. Finance mailbox: these emails need someone reading them. `payout.transfer_late_success` (a transfer marked failed later succeeded: check the business wasn't paid twice), `refund.unconfirmed` (a refund the provider couldn't confirm within 24 hours, or reports failed: send it by hand from the provider's dashboard), `payout.clawback`. With no Finance admin yet they go to `Platform:AdminEmails`.
8. Migration `MoneySafetyFixes` (applied at startup) adds `refund_attempts`, `refund_pending_since` and `refund_alerted_at` to `course_orders` and `stays`; nothing to backfill. OPay refunds sent before it used `{reference}_rf`; a retry of one of those that OPay failed is now asked about (refund query) and then sent as `{reference}_rf2`.
9. The payout re-check job (`Jobs:PayoutsEnabled`, on by default) now runs even with `Payouts:AutomaticTransfers` off, so transfers still in flight when the switch is turned off are settled; it only re-sends a transfer while the switch is on.

### 4. Product scope for first deploy (optional but useful)

- [ ] Deploy **all** products, or only a subset (list which)?  
  Default if blank: **all** once Docker assets exist.

### 5. Approvals

- [x] OK to install LinkSuite on **same** VPS as Health Tutor with CPU/RAM caps  
- [x] OK that FFmpeg/course uploads may briefly raise load (mitigated by caps)

---

## Work already done (agent context)

| Area | Done? | Notes |
|------|-------|-------|
| Assess fit on Health Tutor VPS | Yes | Plenty of RAM/disk; CPU contention from FFmpeg is main risk |
| Document safeguards | Yes | Caps, R2, CI builds, localhost ports, separate PG |
| URL layout | Yes | One subdomain per app |
| DNS records | Yes | All 10 resolve (8 explicit + wildcard) |
| First git commit / GitHub remote | Yes | `brosynctechnologies/Linksuites`, `main` |
| VPS deploy key | Yes | `github-linksuite` alias on the VPS |
| Production compose for LinkSuite | Yes | `docker-compose.vps.yml` |
| Next.js Dockerfiles + `standalone` | Yes | `deploy/web.Dockerfile` |
| nginx + SSL for LinkSuite | Yes | certbot, cert `linksuite` |
| Seed / migrate on VPS | Yes | on API start |

Health Tutor deploy history lives in  
`C:\Users\MichaelAyindePisiMob\source\repos\smartplay-microservices\docs\deploy-vps.md`  
and chat transcript under smartplay agent-transcripts.

---

- **Pay as you go (Dec 2026):** SchoolLink and CareLink `payg` plans ship hidden (off). Finance or a super admin turns them on and
  sets prices in the console (Money > Pay as you go). Migration `PayAsYouGo` adds the columns and the `payg_rates` table; the seeder
  adds the two plans. See `docs/PLATFORM_API.md`, "Pay as you go".

## Next steps for the next agent (in order)

1. Confirm the user added the deploy key (`ssh healthtutor-vps "ssh -T git@github-linksuite"`), then clone to `/opt/linksuite` (command above).
2. Add production assets (see "Code changes required before deploy"), commit, push, `git pull` on the VPS.
3. Laptop pushes use remote `origin` = `git@github-brosync:brosynctechnologies/Linksuites.git`.
4. Create `/opt/linksuite/.env` (mode 600) with JWT, Postgres, App URLs, CORS origins, optional Paystack/Brevo/R2.
5. nginx: site from "nginx sketch" + catch-all if wildcard DNS is used; certbot with all ten names.
6. Smoke test: hub + API `/docs` + one product signup; confirm Health Tutor `https://healthtutor.api.brosync.ng/health` still 200.
7. Record credential locations here (never commit secrets).

### Do not

- Publish Docker ports on `0.0.0.0` (bypasses UFW).
- Share MySQL with Health Tutor or reuse Health Tutor `.env`.
- Build all nine Next apps on the VPS in one go without watching RAM.
- Overwrite `/etc/nginx/sites-enabled/smartplay`.
- Move DNS away from WhoGoHost without recreating `healthtutor.api` and MX first.

---

## Localhost port map (VPS)

| Service | Bind |
|---------|------|
| Postgres (PostGIS) | `127.0.0.1:55432` |
| API | `127.0.0.1:5080` |
| Hub | `127.0.0.1:3600` |
| OrderLink | `127.0.0.1:3700` |
| InvoiceLink | `127.0.0.1:3800` |
| BookLink | `127.0.0.1:3900` |
| LearnLink | `127.0.0.1:4000` |
| PropertyLink | `127.0.0.1:4100` |
| SchoolLink | `127.0.0.1:4200` |
| Admin | `127.0.0.1:4300` |
| CareLink | `127.0.0.1:4400` |

These do not conflict with Health Tutor’s 3306 / 5000 / 5005 / 5010 / 15672.

---

## Contact / accounts

| Account | Use |
|---------|-----|
| GitHub `brosynctechnologies` | Private repos; SSH via laptop host `github-brosync` (`~/.ssh/brosync`) |
| DNS | WhoGoHost for `brosync.ng` |
| Let’s Encrypt email used for Health Tutor | `brosynctechnologies@gmail.com` |

---

## One-line summary for the user

Provide: (1) the VPS deploy key added (read-only) on `brosynctechnologies/Linksuites`, (2) JWT/Postgres/Paystack/Brevo/R2/admin emails when ready for production traffic — then an agent can finish Docker + nginx + SSL without asking the same questions again.
