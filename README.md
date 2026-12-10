# Leader Properties â€?property website

Public property website for a real-estate agency. Listings come from the agency's **Agentbox** CRM, which exports ("Custom Website Feed" portal) to an **SFTP server**; this app periodically pulls those files, parses them, stores the listings and serves them through a React front end that visually follows the approved demo in `leader-properties-1/`.

```
Agentbox  â”€â”€(Custom Website Feed)â”€â”€â–º SFTP  â—„â”€â”€(poll every 5 min, read-only)â”€â”€  ASP.NET Core API  â—„â”€â”€  React site
                                                                                  â”?  parse â†?upsert â†?SQLite
                                                                                  â”?  images â†?App_Data/images (/media)
```

## Quick start

Requirements: .NET SDK 10, Node 20+.

```powershell
.\start.ps1            # dev: API http://localhost:5274 + Vite http://localhost:5173  (open 5173)
.\start.ps1 -Single    # builds the web app into the API and serves everything from http://localhost:5274
.\start.ps1 -Lan       # dev + opens Vite to your Wi-Fi so you can try the site on a phone (see below)
```

### Phones, tablets and browsers

The site is mobile-first and checked at 360, 390, 768, 1024, 1440 px wide and phone landscape (844x390): no horizontal scrolling, form controls at 16 px (no iOS zoom on focus), 44 px tap targets, `svh` heroes, safe-area insets on the phone action bar, swipeable gallery, collapsible filters, `prefers-reduced-motion` respected.

Supported browsers (see `browserslist` in `web/package.json`; Autoprefixer is applied at build time): last 2 versions of Chrome, Edge, Firefox and Chrome on Android, Safari / iOS Safari 15.4+. Glass/blur effects use `-webkit-backdrop-filter` and fall back to a solid background where blur isn't available.

**Trying it on a real phone:** run `.\start.ps1 -Lan`, then open the printed `http://<your-PC-IP>:5173` on a phone on the same Wi-Fi. Windows Firewall will probably ask to allow `node` on private networks - allow it. Only the Vite server is exposed; the API stays on localhost (Vite proxies `/api` and `/media`). While `-Lan` is on, anyone on that network can reach the site **and the staff login**, so stop it when you're done.

### Browser tests (Playwright)

```powershell
cd web
npm run test:e2e                          # chromium + firefox + webkit
npx playwright test --project=chromium    # one browser
```

First run: `npx playwright install chromium firefox webkit`. The suite starts its **own** API (port 5290, temp data folder, `Mail:Mode=Pickup`, local sample feed, test-only admin password, no external network) and its own Vite (5291); it never touches the dev site on 5173/5274. `e2e/responsive.spec.ts` loads every route at every viewport and fails on horizontal overflow, console errors, failed requests, broken images and undersized controls; `e2e/journeys.spec.ts` covers search -> detail -> gallery, the What's-around map (tabs, pins, keyboard, hidden/pending/failed states), Apply with two PDFs (checks the `.eml`), the enquiry modal, mobile menu/action bar, admin Sync, not-found pages and API-down recovery. WebKit here is the Playwright build, not a real iPhone.

If PowerShell reports "running scripts is disabled", use `powershell -ExecutionPolicy Bypass -File .\start.ps1` (add `-Single` as needed).

Out of the box the feed source is the **local folder `sample-feed/`** (13 REAXML files + JSON + CSV, regenerated with `node scripts/generate-sample-feed.mjs`), so the site works without the real SFTP. Pages: `/` home, `/buy`, `/rent`, `/sold`, `/property/{id}/{slug}` (gallery, inspection times with "add to calendar", map, suburb card, agent), `/suburb/{slug}`, `/suburbs`, `/agents`, `/selling`, `/resources`, `/about`, `/contact`, `/admin` (sync status, "Sync now").

Builds: `dotnet build` Â· `cd web; npm run build` Â· `npm run lint`. Tests: see **Testing** below.

## Testing

```powershell
.\scripts\test-all.ps1                     # everything; non-zero exit if any step fails
.\scripts\test-all.ps1 -SkipE2E            # skip the (slow) Playwright browser tests
.\scripts\test-all.ps1 -Project chromium   # Playwright in one browser only
```

It runs, in order: `dotnet test` -> web `lint` -> `tsc` + Vite build -> Vitest -> Playwright, then prints a pass/fail summary with counts per layer. Nothing talks to the real SFTP, SMTP, OpenStreetMap or school servers, and nothing touches the dev site on 5173/5274.

| Layer | Where | Covers |
|---|---|---|
| Backend (xUnit) | `tests/PropertySite.Tests` | Parsers (REAXML/JSON/CSV) and golden-file parsing of `sample-feed/` + `Feeds/`; feed resilience (empty/truncated/BOM/UTF-16/unknown elements/bad or duplicate listings); sync logic, images and versions; `SftpFeedSource` against a fake SFTP server (case-sensitive path, strictly read-only, young files, connect failure and recovery); `FeedSyncBackgroundService` on a fake clock (interval, no overlap, survives errors, stops on cancel); public API through `WebApplicationFactory` (search/filter/sort/paging, detail, hidden-address masking, 404 JSON for unknown routes, enquiries); auth, mail composer/outbox, schools, nearby |
| Front-end unit (Vitest + Testing Library) | `web/src/*.test.ts(x)` | `api.ts` retry/backoff and friendly errors, not-found UI, nav contents, filters to query params, gallery, Apply form validation, formatting helpers, admin bar hidden for guests |
| Browser (Playwright) | `web/e2e` | Every route at 360/390/768/1024/1440 + phone landscape (no overflow, console errors, failed requests, broken images); user journeys (search -> detail -> gallery, Apply with PDFs, enquiry, mobile menu, admin Sync, API-down recovery); chromium, firefox, webkit |

**Adding a feed fixture:** drop the file (`.xml`, `.json`, `.csv` or `.zip`) into `tests/PropertySite.Tests/Feeds/`. `GoldenFeedTests` picks it up automatically (see the README in that folder).

Not covered by automated tests: a real iPhone/Android device, the real SFTP server, and a real SMTP provider (the MailKit sender is exercised against a loopback SMTP server with TLS, AUTH and an attachment; the real provider's account and policies are not).

## Switching to the real SFTP

Nothing secret is committed. Supply the password via user-secrets or an environment variable:

```powershell
cd src\PropertySite.Api
dotnet user-secrets set "Feed:Source" "Sftp"
dotnet user-secrets set "Feed:Sftp:Password" "<password>"
# or:  $env:Feed__Source="Sftp"; $env:Feed__Sftp__Password="<password>"
```

Host / port are in `appsettings.json` (`Feed:Sftp`); the username and password are secrets (user-secrets or the `Feed__Sftp__Username` / `Feed__Sftp__Password` environment variables). **Finding:** logging in lands in the account's home directory; the real folder is **`www/In`** (capital I, relative to the home dir; `/www/in` does not exist). The SFTP client resolves paths case-insensitively relative to home. The real feed files have started to arrive (see "The real Reapit/Agentbox feed" below).

The SFTP source is **read-only** by default (`DeleteRemoteAfterProcessing=false`): it only lists and downloads.

**Security note - the drop folder is inside the public web root.** `www/` is the OVH web root, and `http://<host>/In/` and `/Out/` were found to be publicly browsable (Apache "Index of", directory listing on). Any feed file Agentbox drops there, with listing prices, agent details and (for hidden-address listings) the full address, could be listed and downloaded by anyone. Recommended: put a deny-all `.htaccess` in `www/In` and `www/Out` (`Require all denied`, plus `Options -Indexes`), or move the drop folder outside `www/` and change `Feed:Sftp:RemotePath`. The sync ignores dotfiles (such as `.htaccess`) and anything whose extension is not in `Feed:FeedExtensions` (`.xml .json .csv .zip`), so such a file never disturbs the feed. This app never writes to the remote server.

**Outcome (2026-12-09):** the first real files carried the SFTP username and password in plain text as attributes of the root `<propertyList>` element (Reapit writes them into every file). A deny-all `.htaccess` was therefore added by hand to `www/In` and `www/Out`; HTTP HEAD on `/In/`, `/Out/` and the XML file URLs now returns 403. **Rotate the SFTP password** (it was exposed publicly for a short while, and every file Reapit writes still contains it); the site itself never stores it: the parser ignores those attributes, and `CredentialScrubber` blanks them in the archived copy of each file (tests cover DB, API, sync history, logs and archive).

## Staff accounts, roles and the "Sync now" button

Visitors are **guests** by default (no registration). Staff sign in at `/staff-login` (footer link) with their **email and password**. Once signed in, a slim bar at the very top shows **Settings** on the left (admins only; a red **!** appears beside it while email is not really being delivered) and **"Hello <name>"** with a role badge plus **Log out** on the right. The bar is not rendered for guests. People change their own password at `/account/password` (also where a temporary or admin-reset password sends them to choose a new one).

| Role | Can do |
| --- | --- |
| **Admin** | Everything: Sync now (including "force"), the admin page, mail outbox, school/nearby tools, suburb profile editing, user accounts. |
| **Agent** | Greeting, log out, change own password and **Sync now**. No Settings, no user management, no mail/schools/nearby tools. |

The API is the real check: every `/api/admin/*` call needs a signed-in role (401 for guests, 403 for the wrong role); the SPA only hides what the API would refuse. Accounts live in the database; role, disable and password changes take effect on the **next request** (the session is rejected, not downgraded at cookie expiry). The last active admin can never be removed or disabled. A password set by an admin is temporary: its owner must choose a new one at first sign-in. User-management endpoints accept a signed-in human only (not `X-Admin-Key`).

### First administrator: the `/setup` page (no password in chat or code)

1. Set a secret `Setup__Token` (at least 24 random characters) on the server (Fly: `fly secrets set Setup__Token=...`).
2. Open `https://<your-site>/setup#token=<the token>`. The token sits in the URL fragment, so the browser never sends it in the request line, and the page removes it from the address bar at once.
3. Enter your name, email and a password (at least 10 characters). `/setup` then closes for good (it answers 404 whenever an active admin exists or the token is unset). Remove the `Setup__Token` secret afterwards.

Until the first account exists, outside Development the old shared login (`Admin__*`) still works so a server is never locked out; once a database admin exists it **stops working in Production**. `Admin__SharedLoginAlongsideAccounts=true` keeps it valid next to real accounts; it exists only for the throw-away end-to-end test server and must stay off on a real server.

### Development, schedulers and security

* **Local login (Development):** shared username `admin`. Set your own local password once with `dotnet user-secrets set "Admin:Password" "<password>" --project src/PropertySite.Api` (stored outside the repo, loaded in Development only). If none is configured, a random password is generated, saved in `src/PropertySite.Api/App_Data/dev-admin-password.txt` (git-ignored) and printed in the API log at startup.
* **Shared login for a server without accounts:** `Admin__PasswordHash` (create with `dotnet run --project src/PropertySite.Api -- hash-password "<password>"`) or `Admin__Password`, optionally `Admin__Username`. Outside Development, staff login is **disabled** (503) until an account, `Setup__Token` or a shared password exists, and a weak `Admin__Password` (under 10 characters or containing a common word such as `admin`) is refused.
* **Schedulers/cron:** set `Admin__ApiKey` and send header `X-Admin-Key` (no cookie/CSRF needed) to the sync endpoints. Disabled when empty.
* Security: HttpOnly + SameSite=Strict session cookie (8 h), CSRF header `X-CSRF-TOKEN` on all state-changing calls, lockout for 10 min after 5 failed logins (per IP and per user; the same message whether the email exists or not). Behind HTTPS the cookie is marked Secure (the app honours `X-Forwarded-Proto` from a trusted proxy, see "Go live"). The Data Protection key ring is persisted in `<data>/keys`, so sessions and antiforgery tokens survive restarts and redeploys. The SQLite database runs in WAL mode so sign-ins and the background sync can write at the same time.

## School catchment zones (open data)

The listing detail page has a Domain-style "School Catchment Zones" block (`GET /api/properties/{id}/schools`).
It is built only from open data, loaded into a local `App_Data/schools.db` (raw downloads in `App_Data/school-data`, git-ignored):

| Data | Source | Licence |
|---|---|---|
| Intake zones (polygons) for NSW government primary/secondary/infants schools | NSW Department of Education, data.nsw.gov.au | CC BY 4.0 |
| NSW public school list with coordinates, level, year range, gender | NSW Department of Education "Public Schools master dataset" | CC BY (data.gov.au listing; data.nsw.gov.au shows the agency licence) |
| Private / Catholic / independent schools and childcare centres | OpenStreetMap via the Overpass API | ODbL - "(c) OpenStreetMap contributors" |

Load or refresh (takes a few minutes; the Overpass server is sometimes busy and the importer retries):

```powershell
.\scripts\import-school-data.ps1          # or: dotnet run --project src/PropertySite.Api -- import-school-data
```

An admin can also `POST /api/admin/schools/refresh`. Re-run it every few months (NSW publishes new intake zones each year).

How it works: a listing's coordinates come from the feed, otherwise they are geocoded once (Nominatim, max 1 request/second, identifying User-Agent, cached in `schools.db`, retried at most weekly; configurable under `Geocoding`, swap provider by implementing `IGeocoder`). Zones are matched with point-in-polygon; distances are straight-line (haversine) and labelled approximate. If a listing hides its address, only zone school *names* are returned: no distances and no coordinates.

Caveats: zones change - the section tells users to confirm with the school/Department. OpenStreetMap coverage of private schools and childcare is community-maintained and incomplete. ACARA (school profiles/locations) and ACECQA (childcare register) were evaluated but not used: ACARA data needs a request form with restrictive terms, and the ACECQA register has no open download without scraping.

## What's around (nearby places and map)

The detail page's "What's around" block replaces the old Location iframe and shows a map plus Domain-style tabs: Schools (with intake-zone flag), Childcare, Transport, Shopping, Parks, Health and Lifestyle (cafes, gyms, libraries). Each place shows straight-line distance and an approximate walking time (distance x 1.3 at 80 m/min). `GET /api/properties/{id}/nearby[?category=]` serves it from the local cache only: **pages never call an external service**.

- **Where the data comes from**: schools from the NSW Department of Education (CC BY 4.0, see above); everything else from OpenStreetMap through the Overpass API (ODbL, "(c) OpenStreetMap contributors"), fetched by a background service (`Nearby:Enabled`, default on) in cached grid cells, one request at a time with a pause (`MinIntervalSeconds`), retries with back-off, mirrors (`OverpassUrls`) and a refresh every `RefreshDays` (30). A new listing shows "still gathering places" until its cell is fetched (the page re-checks a few times). Admin page -> "What's around" shows progress and has **Run enrichment** / **Re-run all** (`POST /api/admin/nearby/enrich?force=`).
- **Map**: Leaflet (lazy-loaded, ~45 kB gzip, only on detail pages). On touch screens one-finger drag scrolls the page instead of the map (use the zoom buttons and pins); pins are keyboard-focusable (Enter selects the matching card). Attribution and the data licences are shown under the block.
- **Privacy**: when a listing hides its address (or Agentbox "hide what's around" is set) no coordinates or distances are returned; hidden-address listings only list the intake-zone school names, and agent-hidden listings show a short message.
- **Tiles**: the default is the public OpenStreetMap tile server, which is for light use only (see the OSM tile usage policy). For production traffic set `Nearby:TileUrl` and `Nearby:TileAttribution` to a commercial or self-hosted provider (MapTiler, Stadia, Mapbox... with your own key) via user-secrets/environment variables.
- **Limits**: OSM coverage is community-maintained and may be incomplete or out of date; Overpass public servers can rate-limit or time out (the next pass retries); no live public-transport timetables (TfNSW) and no Google Places - both need API keys and different terms and are not implemented. Suburb pages do not show nearby places.

## Apply for a rental and email

Every rental detail page has a prominent **Apply for this property** button (next to the inspection times, in the sticky contact card and the mobile action bar; rental cards in the lists also show **Apply** beside **Email**). The short enquiry pop-up ("Email Agent") also carries an **Applying to rent? Apply online** button on rentals, so enquiring and applying stay separate. Applying is its own page, `/property/{id}/apply` (not a pop-up): contact details, tenancy, employment, a "what to attach" checklist (photo ID, proof of income, references), a required privacy-notice checkbox (`/privacy`, placeholder text for legal review) and up to 10 documents (PDF/JPG/PNG, 10 MB each, 15 MB total). Only **current rentals** can be applied for; the rule is the single `canApply` function in `web/src/util.ts` (plus the matching server check), so widening it later is a small change. `POST /api/properties/{id}/applications` (multipart) validates everything server-side (extension allow-list **and** magic bytes, size limits, sanitised names, per-IP rate limit `Applications:PerIpPerHour`, hidden honeypot field, optional Cloudflare Turnstile via `Applications:TurnstileSecret`), stores the application record (fields and attachment name/size/sha256, never the file bytes) and queues an email to the listing agent (from the feed; otherwise `Mail:DefaultTo`) with the documents attached and Reply-To set to the applicant. The applicant gets a reference such as `APP-20261207-7AE8C0`. Property, agent and contact enquiries use the same queue.

**How email is sent.** Every message goes into a database *outbox* and a background service sends it with retry/backoff (1, 5, 15, 60 min, up to `Mail:MaxAttempts`), so a mail outage never loses an enquiry or application. Attachments wait in `App_Data/outbox/attachments` (not served publicly, deleted once sent; failed ones after `Mail:FailedRetentionDays`). `/admin/settings` (**Settings**, admins only) is where the email settings are changed (see below); `/admin` keeps the feed sync and the nearby-places tools. The Settings page also shows the outbox (pending/sent/failed counts, recent messages with the last error, *Retry failed*).

### Settings > Email (Admin only)

Mode (Smtp / Pickup / Off), SMTP server, port, security, username, **password (write-only)**, From name and address, default recipient and Cc, a *test redirect* address, the applicant-confirmation switch, and a **Send test email** button (default recipient: the signed-in admin's own address). The test sends one real message with the *saved* settings and shows the server's actual, sanitised answer or error ("server did not accept the username and password", "could not connect", ...), so you can prove the whole Apply -> SMTP path.

* **Where messages go (also shown on the page).** An enquiry about a listing goes to that listing's agent (from the feed), otherwise to the default recipient; Reply-To is the person who enquired. An application goes to the listing's agent, otherwise the default recipient; Reply-To is the applicant. The *test redirect* address overrides everything while it is filled in. The person who enquired or applied gets nothing unless a confirmation switch is on: **applicant confirmation** (applications) and **enquirer confirmation** (enquiries, off by default; a short generic text that does not repeat their message, at most 2 per address per hour and 60 per hour overall).
* **"Email is not reaching people" banner.** Whenever mail is not really being delivered (mode Pickup or Off, SMTP settings incomplete, the SMTP password lost, the last send failed, or test redirect on) a red banner at the top of Settings > Email lists why, with the last error and the number of unsent messages, and a **!** marker appears next to Settings in the staff bar. Pickup mode only writes `.eml` files under `<data>/outbox/sent`; nothing is sent. Guests never see any of this.
* **Stored in the database and applied immediately.** Saved values override `Mail:*` configuration/environment; clear nothing and the configuration is the fallback. The next email uses them without a restart. Changes are audit-logged with who and which fields (never values).
* **The password is never returned** by any API (only "password set") and is stored encrypted with ASP.NET Data Protection. The key ring lives in `<data>/keys` (Fly: `/data/keys`), which must persist across deploys like the database. If the key ring is ever lost, the app does not crash: the password is treated as unset, a warning appears, and an admin enters it again.
* Humans only: the machine `X-Admin-Key` is rejected on these endpoints; agents get 403.
* Port 25 is blocked on Fly.io and most clouds: use 587 (STARTTLS) or 465 (SSL).
* Proven in tests: `MailSettingsTests` runs the real MailKit sender against a loopback SMTP server over STARTTLS and implicit TLS with AUTH and a PDF attachment, plus authorization, secrecy, immediate effect and the lost-key-ring case. One combined test chains the whole path: SMTP configured through the Settings API, a real multipart application with a PDF posted to `/api/properties/{id}/applications`, the real background outbox sending it, and the fake SMTP server receiving the agent mail (Reply-To = applicant, PDF attached, or the redirect address when one is set) and the applicant confirmation, with the password absent from the outbox rows and logs.

| `Mail:Mode` | Effect |
|---|---|
| `Pickup` (default) | Nothing is sent; each message is written as an `.eml` file under `App_Data/outbox/sent` (open it in any mail client). Safe for development. |
| `Smtp` | Sends through your SMTP server using MailKit (MIT). |
| `Off` | Messages stay queued. |

### Settings > Property feed (Admin only)

Source (SFTP or Local sample folder), SFTP host, port, username, **password (write-only)**, folder on the server, and how often to check (minutes). Below the form: the last sync (time, result, error), a **Sync now** button, **Test connection**, and a short history of who changed what.

* **Test connection** is read-only: it lists the folder with the values currently on the screen (leave the password empty to use the saved one) and reports how many files and feed files it found, or a plain, sanitised error ("could not connect", "server did not accept the username and password", "folder not found"). It never uploads, renames or deletes anything.
* **Stored in the database and applied immediately.** Saved values override `Feed:*` / `Feed__Sftp__*` configuration (including the interval); the configuration and the Fly secrets stay the fallback. Saving wakes the sync loop, so a sync starts straight away with the new values. The password is encrypted with the same Data Protection key ring as the SMTP password and is never returned by any API; if the key ring is lost it is treated as unset and must be entered again.
* `Feed:Sftp:DeleteRemoteAfterProcessing` stays configuration-only (shown read-only) so nobody can switch on deleting files from the agency's server by accident.
* **Startup warning:** in Production, if the source is Local and the sample folder is missing or empty, the app logs a loud "NO LISTINGS" error and the panel shows it too, so a site that silently shows zero listings is obvious.

### Settings > Users (Admin only)

List, add, disable/enable, change role (Admin or Agent) and reset password. A new user or a reset gets a **temporary password shown once**; the person must choose their own at first sign-in. The last active administrator can never be disabled or demoted. Role and active changes apply on the person's next request.

### Settings > Suburb information (Admin only)

Choose a suburb and edit its summary, population, median age, owner-occupied and renter percentages and highlights (one per line). Listing counts and prices on the suburb page still come from the feed.

### Email: go live with Gmail (testing)
1. Turn on 2-Step Verification for the Google account, then create an **App Password** at https://myaccount.google.com/apppasswords (16 characters).
2. Run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\set-mail-secrets.ps1`. It asks for the username (the full Gmail address), the App Password and a *test recipient*, and stores them in user-secrets (nothing in git, nothing printed). While a test recipient is set, **all** mail is redirected there with a `[TEST]` subject, so real agents are never emailed by accident.
3. Restart the API, open **Settings** (`/admin/settings`), click **Send test email**, then submit an application on a rental. (You can also enter the SMTP details there instead of using the script.)
4. When happy, clear the redirect: `dotnet user-secrets remove "Mail:RedirectAllTo" --project src/PropertySite.Api`.

Gmail notes: `smtp.gmail.com`, port 587 (StartTls) or 465 (`Mail:Smtp:Security=SslOnConnect`); Gmail rewrites the From address to the account and allows about 25 MB per message and roughly 500 recipients a day. For production use the agency's own domain mail (e.g. OVH SMTP) or a transactional provider (SendGrid, Mailgun, Amazon SES, Postmark) and publish SPF/DKIM/DMARC records so messages are not marked as spam. Settings live under `Mail:*` and `Applications:*` in `appsettings.json`; secrets only via user-secrets or environment variables (`Mail__Smtp__Password`).

## Feed images and versions

How pictures arrive: the feed XML only *names* the pictures. They can sit next to the XML on the server (the usual Agentbox way), be packed inside a zip, or be a web address (URL). The site fetches each one, makes a small thumbnail (about 400 px) and a large copy (about 1600 px), and serves those from `/media`. Cards and the photo strip use the small ones; the big photo uses the large one.

When the same listing is sent again (price change, photos added, removed, reordered or replaced), the **newest version wins** and there is always exactly one row per listing:

* Files are processed oldest to newest, and a file whose own `modTime` is older than what we already hold is ignored (counted as "older ignored" in `/admin`). It never replaces or deletes anything.
* Photos are replaced as a whole set to match the latest XML. Photo files nothing refers to any more are deleted, but only **after** the database save succeeded, so a failed save never leaves a listing pointing at deleted files.
* A photo whose per-image `modTime` (or file size/time, or ETag/Last-Modified for URLs) is unchanged is never downloaded or re-encoded again.
* Photo changed in place under the same name or URL: noticed through the above and refreshed. URL photos without a `modTime` are re-checked every `Sync:RemoteImageRecheckMinutes` (default 360) with a conditional request, so unchanged ones cost almost nothing.

If photos are late or fail: when the XML arrives before its photos, or a download fails, the listing is still published without them, `/admin` shows "N images missing", and the XML is **processed again automatically** when the missing file shows up in the folder, or on a retry schedule for failed downloads (5, 10, 20 â€¦ minutes, at most `Sync:ImageRetryMax` = 6 tries). Files modified in the last `Sync:MinFileAgeSeconds` (default 30) are skipped so half-uploaded files are never read. Nothing on the remote server is deleted unless explicitly configured, and then never while photos are still missing.

Big listings (100+ photos): photos are handled `Sync:ImageParallelism` (default 6) at a time, images inside a zip are extracted one at a time (the zip itself is still read once), and the gallery shows a paged photo strip with the counter ("12 / 100"), loading thumbnails lazily.

Other options under `Sync:`: `ThumbPixels`, `LargePixels`, `ImageFormat` (`jpg` or `webp`), `ImageQuality`, `MaxImageMegabytes`. Image resizing uses **SkiaSharp** (MIT licence; `SkiaSharp.NativeAssets.Linux.NoDependencies` is also MIT). To see it with 100 photos, run `node scripts/generate-sample-feed.mjs` and sync; listing `1P10999` has 100 images.

After upgrading an existing install, the next sync (or **Force re-sync** in `/admin`) regenerates thumbnails for photos stored earlier.

## Architecture

* **ASP.NET Core Web API (Controllers)** â€?`PropertiesController` (search/detail/filters/suggest), `SuburbsController`, `SiteController`, `EnquiriesController` (contact/"email agent" forms are stored; forwarding by email is a TODO), `AuthController` (`/api/auth/login|logout|me`), `AdminController` (`POST /api/admin/sync?force=`, `GET /api/admin/sync/status`, `PUT /api/admin/suburbs/{slug}/profile`; admin only, see "Admin sign-in").
* **SQLite + EF Core** â€?zero setup, a database is worthwhile because the site needs searching/filtering/paging, history (sold/leased), and survives the CRM file being replaced. Swap provider for SQL Server/Postgres by changing the registration in `Program.cs`. The schema is created with `EnsureCreated` and extended by an additive `SchemaUpgrader`; before any schema change is applied the database is copied automatically (see "Backups, restore and upgrades" under "Go live").
* **Feed pipeline** (`Feed/`, `Parsing/`, `Sync/`)
  * `IFeedSource` â€?`SftpFeedSource` (SSH.NET) or `LocalFolderFeedSource`.
  * `IFeedParser` â€?tried in order: `ReaxmlFeedParser` (the usual Agentbox format: `<propertyList>` with `residential/rental/land/commercial/...`), JSON and CSV parsers (using `FlatRecordMapper`, which maps many common column names via aliases). A file no parser recognises is recorded as "Unrecognised", not an error.
  * `FeedSyncService` â€?lists files, skips ones already processed (name + size + modified, then SHA-256), parses, upserts listings by CRM id (insert / update / mark sold-leased-withdrawn), downloads images to `App_Data/images` (served at `/media`), archives raw files in `App_Data/archive`, writes a `SyncRun` row.
  * `FeedSyncBackgroundService` â€?runs the sync every `Sync:IntervalMinutes` (default **5**).
* **React + TypeScript (Vite)** in `web/`; `demo-styles.css` is the approved demo stylesheet, `site.css` the additions.

**Better than "poll every 5 minutes"?** SFTP can't push. Polling is cheap here because a cycle only lists file metadata and downloads files that changed. If you control the host, a cron/inotify script can additionally call `POST /api/admin/sync` the moment a file lands; Agentbox typically exports on listing changes, so 5 minutes is normally plenty.

## The real Reapit/Agentbox feed (REAXML, account LP-2318)

Sanitised copies of the first two files are in `tests/PropertySite.Tests/Feeds/` (`reapit-2318-file1.xml`, `-file2.xml`; credentials blanked, agent contacts replaced by examples that keep the formatting quirks). What is known:

* **The feed is incremental.** Reapit writes one file per recently changed listing (a full re-run drops many files at once). The sync is **upsert only**: a listing missing from a file is never withdrawn; status comes only from the listing's own `status` attribute. An older `modTime` never overwrites a newer one; reprocessing an unchanged file is a no-op. To populate the site with the whole portfolio, Reapit must re-send every listing.
* One SFTP connection is opened per sync pass (OVH throttles SSH bursts), however many files arrive. Files are read with `XmlReader` (`DtdProcessing.Ignore`, no resolver), so the `<!DOCTYPE ... propertyList.dtd>` is never fetched and hostile entities are inert. A parse failure shows as a **Failed** file with a clear message.
* `modTime` and inspection times are **Sydney local time** (converted explicitly via Australia/Sydney); only upcoming or in-progress inspections are shown.
* **Address:** `streetNumber` combines unit and number (`203/39`, `606A/1-17`) and is displayed as is; slugs, search and geocoding cope with it. `address display="no"` hides the street address. Parking comes from `openSpaces`.
* **Price:** the displayed text is `<priceView>`; a number-only range gets a `$` (`950,000 - 980,000` -> `$950,000 - $980,000`). Sort/search/filter use the same text: `Price` is the range's lower bound (used for sorting and min filters), `PriceMax` the upper bound, and a range matches a price filter when it overlaps it. The `price`/`rent` element is only the fallback. In the first three listings these disagreed (Agentbox data issue): 1P10983 rent 750 vs "$780 pw"; 1P10948 580000 vs "$600,000 - $650,000"; 1P10966 900000 vs "950,000 - 980,000". A bond of 0 is not shown; a past `dateAvailable` reads "Available now"; area/frontage 0 means unknown.
* **Features:** `1`/`0` flags (zeros ignored), counters equal to 0 are hidden, and a comma-separated `<otherFeatures>` is split into separate chips. `<extraFields>` supply lat/long and flags (`hiddenListing`, `OffMarketListing` are respected); empty ones are skipped.
* **Images:** remote URLs from `<objects>` (`m` first, then alphabetical; empty placeholders such as `<img id="u"/>` are skipped and never trigger the conventional `<uniqueID>_<id>.jpg` side-file fallback, which is kept only for old-style feeds), plus floorplans.
* **Descriptions** (tabs, bullets, headings, trailing "Disclaimer:") render as escaped paragraphs/lists, never HTML.
* **Agents:** preferred name is the nickname in parentheses (title-cased) plus the last word outside them (`Wan Hao (michelle) Cai` -> `Michelle Cai`). `AgentDirectory` builds the public agent list from the feed, deduped across listings and files by digits-only mobile, with phone numbers formatted `0410 768 768` / `02 9745 5038`. Configured `Site:Team` members add photos and stable ids when they match by mobile or e-mail (each id is used once); "Email agent" enquiries go to that agent.

## Assumptions about the feed (before the real files arrived)

* Agentbox "Custom Website Feed" is assumed to deliver **REAXML** (XML) files, optionally with images referenced by URL or delivered as files/zip next to them. JSON/CSV are supported as fallbacks.
* Mapped fields: listing id, status (current/sold/leased/withdrawn/under offer), sale vs rent, property type, address parts (unit/street no./street/suburb/state/postcode) and **address display flag** (hidden addresses show suburb only), price + "display price" flag (hidden price â†?"Contact Agent"), beds/baths/cars, land/building area, headline, description, features, images, floorplans, inspection times, auction date, agent(s), lat/long, rental bond/available date.
* Inspection times are treated as local wall-clock times (Australia/Sydney).

## When the real template arrives

1. Drop the file into `sample-feed/` (or point `Feed:Local:Path` at it) and run the sync; check the sync status on `/admin` / `GET /api/admin/sync/status`.
2. If fields are missing or mis-mapped: adjust `ReaxmlFeedParser` (element names) or the alias table in `FlatRecordMapper`; or add a new class implementing `IFeedParser` and register it in `Program.cs` (order matters). Add a test in `tests/PropertySite.Tests`.
3. Re-run with `POST /api/admin/sync?force=true` to reprocess already-seen files.
4. Switch `Feed:Source` to `Sftp` (see above).

## Deploy on Fly.io (main hosting path)

The site runs as one small machine on [Fly.io](https://fly.io) in Sydney, app `leader-properties-site` (https://leader-properties-site.fly.dev). The VPS guide under "Go live" below is an optional alternative.

**What is in the repository.** `fly.toml` (replaces the file Fly generated; the branch `flyio-new-files` is not needed) and `.github/workflows/fly-deploy.yml`. `fly.toml` holds no secrets: only `Feed__Source=Sftp`, `Storage__DataPath=/data`, `AllowedHosts`, proxy settings, and the machine size. One machine, always on (the 5-minute feed sync runs inside the site), one 3 GB volume mounted at `/data` that holds the database, photos and school data. Never run two machines: each gets its own volume and the SQLite database must not be split.

**Secrets (set once by the owner or admin, never in the repo).** `fly secrets set ...` for:

| Secret | Meaning |
|---|---|
| `Feed__Sftp__Host` | SFTP host name |
| `Feed__Sftp__Port` | `22` |
| `Feed__Sftp__RemotePath` | folder that Reapit writes to |
| `Feed__Sftp__Username` | SFTP user |
| `Feed__Sftp__Password` | SFTP password |

Later, if needed: `Admin__PasswordHash` (staff login, see "Admin sign-in"), `Mail__Mode=Smtp` plus `Mail__Smtp__*` (or enter them in Settings > Email; `Mail__PublicSiteUrl` is already set to the fly.dev address in `fly.toml`, change it there when a custom domain goes live) (without these, enquiry and application emails are only written to `/data/outbox`; they are not sent; use ports 587/465, Fly blocks port 25). Fly restarts the machine when secrets change.

**One-time school data.** `fly ssh console -C "/app/docker-entrypoint.sh import-school-data"` downloads the catchment data into `/data` (run it through the entrypoint so the files belong to the app user).

**Staff accounts from the command line (operator).** Passwords are never typed on a command line or kept in logs. Create a person with a one-time temporary password: `fly ssh console -C "/app/docker-entrypoint.sh create-staff agent@leader.test \"Demo Agent\" Agent"` (role `Admin` or `Agent`; the display name is one quoted argument; no pipes needed). It prints `Temporary password (shown once): ...` to the terminal only; the person must choose their own password at first sign-in. `reset-staff-password EMAIL` does the same for an existing account (for example a locked-out admin). Both write an audit entry with actor `cli`, exit non-zero with a clear message for a duplicate or invalid email, a bad role or an unknown account, and work while the site is running. Logins are email addresses and passwords need at least 10 characters, so very short passwords are refused by design.

**Auto-deploy.** In GitHub: Settings, Secrets and variables, Actions: add the secret `FLY_API_TOKEN` (create it with `fly tokens create deploy -a leader-properties-site`) and the variable `FLY_DEPLOY_ENABLED` = `true`. From then on every push to `main` that passes CI is deployed by `fly-deploy.yml` (`flyctl deploy --remote-only --ha=false`, then a `/health` check). It can also be started by hand (Actions, Deploy to Fly.io, Run workflow). Fork pull requests never get the token. Set the variable to anything else to stop.

**Cost in plain words.** Building images and the registry are free; you pay for machine time and the volume only, so the number of deploys does not matter. A 256 MB shared machine running all month plus 3 GB of volume is roughly US$2-3 in Sydney (volume US$0.15/GB/month), under the US$5 monthly allowance of the Free plan. Fly needs a card on file, otherwise machines stop after a few minutes. If a month's usage goes over the allowance, that whole month is billed at normal rates, so check the Fly dashboard's usage page now and then. **Memory (measured on GitHub's Linux machines in a container hard-limited to 256 MB, no swap):** a full feed sync of 120 big photos (24 and 6 megapixels) plus the school-data import peaks at about 128 MB of program memory with one photo decoded at a time (`Sync__ImageParallelism = "1"`, the setting in `fly.toml`), and about 178 MB with two. Without the memory settings in the `Dockerfile` (fixed glibc mmap threshold, few malloc arenas, GC conserve memory) the same run was killed for running out of memory, so those settings matter. 256 MB therefore fits with headroom, plus `swap_size_mb = 512` as a safety net. If the Fly dashboard ever shows the machine restarting from out-of-memory, change `[[vm]] memory` to `512mb` (roughly 60% more machine cost) and set `Sync__ImageParallelism` to `2`.

**Roll back.** `fly releases -a leader-properties-site` lists releases and their images; `fly deploy -a leader-properties-site --image <image from the list> --ha=false` redeploys one. Or re-run the deploy workflow on an older commit. Data on the volume is not rolled back.

**Custom domain.** `fly certs add www.example.com -a leader-properties-site`, add the DNS records Fly prints, then set `AllowedHosts` in `fly.toml` to `leader-properties-site.fly.dev;www.example.com` (keep the fly.dev name first: Fly's `/health` check uses it as its Host header) and deploy.

**Behind Fly's proxy.** Fly sends the visitor's address in `Fly-Client-IP`; `fly.toml` trusts it only from Fly's private networks (`ForwardedHeaders__Trusted__0`, `ForwardedHeaders__ClientIpHeader`), so the rate limiter, login lockout and Secure cookies see the visitor. The container starts as root only to fix ownership of a fresh `/data` volume, then drops to the app user (`docker-entrypoint.sh`). CI runs `deploy/container-check.sh`: the image on a root-owned volume with a 256 MB limit, a forged Host refused, data and photos surviving a restart and a re-created container. `deploy/memory-check.sh` (manual workflow "Memory check") repeats the memory measurement.

## Go live (optional: your own VPS instead of Fly.io)
The .NET app cannot run on the agency's OVH account (Linux shared hosting: PHP/Node/Python/Ruby only). It needs its own server, typically a small Linux VPS (for example in Sydney) behind a TLS-terminating reverse proxy. OVH `www/In` simply stays Reapit's drop box; the site reads it over SFTP. Items marked **DECISION** need the user or the agency.

### Checklist (any host)

1. **DECISION: host and domain.** Any machine that runs .NET 10 (or Docker) and a reverse proxy that does HTTPS. Point the domain's DNS A/AAAA record at it.
2. **Run in Production** (`ASPNETCORE_ENVIRONMENT=Production`) and set at least:
   `Admin__PasswordHash`, `Feed__Source=Sftp` with `Feed__Sftp__Username/Password/RemotePath`, `Mail__Mode=Smtp` with `Mail__Smtp__*`, `AllowedHosts=<your domain>`, `Nearby__TileUrl`, `Storage__DataPath` (a persistent directory) and `ForwardedHeaders__Trusted`. `.env.example` lists every one. Secrets go in environment variables or a secret store, never in the repo or an image.
3. **Reverse proxy and forwarded headers.** The app honours `X-Forwarded-For/-Proto/-Host` **only from trusted proxies** (`ForwardedHeaders:Trusted`: IPs/CIDRs; default = loopback, i.e. a proxy on the same host; `ForwardedHeaders:Enabled=false` turns it off). That is what makes the per-IP rate limiter and the admin lockout see the visitor, and the cookies `Secure`, behind a proxy. **The app port must never be reachable from the internet** (bind to 127.0.0.1 or a private Docker network; firewall it): otherwise anyone could forge those headers. In Docker, trust the compose subnet.
4. **Startup warnings.** Outside Development the app logs `UNSAFE CONFIG` warnings for: Feed Local, SFTP without credentials, Mail Pickup/Off/incomplete SMTP, `Mail:RedirectAllTo` set, `Mail:PublicSiteUrl` on localhost, admin login disabled, `AllowedHosts` `*`, and the default OpenStreetMap tile URL. Set `Production__FailOnUnsafeDefaults=true` to make the app refuse to start instead (opt-in so that a first deployment is never bricked; recommended once configuration is settled).
5. **Admin account.** `dotnet PropertySite.Api.dll hash-password "<long passphrase>"` prints the value for `Admin__PasswordHash`. Without it, `/staff-login` is disabled.
6. **DECISION: real email (SMTP).** Enquiries and rental applications are only delivered with `Mail__Mode=Smtp`. Use a mailbox on the agency's own domain or a transactional provider (Postmark, SES, Mailgun, ...) and publish **SPF, DKIM and DMARC** for the sending domain, or mail lands in spam. A personal Gmail is for testing only. Send yourself a test from Settings > Email. Keep `Mail__RedirectAllTo` empty.
7. **DECISION: map tiles.** The default tile.openstreetmap.org server is for light use only (OSM tile usage policy) and may block a busy site. Pick a provider (MapTiler, Stadia, Mapbox, ...) and set `Nearby__TileUrl` / `Nearby__TileAttribution` with the required attribution. (Nearby places data comes from OSM via Overpass and is cached.)
8. **DECISION: legal text.** The privacy page (`/privacy`) is a generic collection notice, not legal advice; the agency should supply or approve the final text.
9. **DECISION: rotate the SFTP password** (it was exposed once, and every Reapit file embeds it). After rotating on OVH, update Reapit's FTP settings **and** the site's `Feed__Sftp__Password`; the site picks it up after a restart. Optionally pin the server's SSH host key once you have verified its fingerprint with OVH (not enforced today).
10. **DECISION: ask Reapit to re-send the whole portfolio.** The feed is incremental, so only re-sent listings appear. Until then the site shows only what has arrived. A fresh install starts empty ("0 properties found"), never with demo content.
11. **Uptime monitoring.** Point an external monitor (UptimeRobot, Better Stack, ...) at `https://<domain>/health` (returns `{"status":"ok"}`, no data, not rate limited). Alert on repeated failure. Also watch `/admin` sync status for failed files.
12. **Backups** (below) scheduled and copied off the server.
13. **Cutover and rollback.** Deploy and test on a staging hostname or the server's IP via the proxy first; check Home, Buy, a detail page, a suburb page, `/staff-login`, a test enquiry email. Lower DNS TTL a day before; switch the record; keep the old site/records unchanged for a few days. Roll back by pointing DNS back. To roll back the app itself, redeploy the previous image/publish and, if a schema change was applied, restore the pre-upgrade database copy (below).
14. **Nothing else writes to OVH.** The site only reads `www/In`. Keep the deny-all `.htaccess` in `www/In` and `www/Out` (see "Switching to the real SFTP").

### Reference deployment: VPS + Docker + Caddy (the CI workflow builds and runs the image and validates the Caddyfile on every push; Docker is not installed on the machine this was written on, so it was never run locally)

Files: `Dockerfile` (builds the React app and the API; non-root; `/data` volume; `HEALTHCHECK` using `dotnet PropertySite.Api.dll healthcheck`, because the runtime image has no curl; no secrets or sample feed baked in), `docker-compose.yml` (app + Caddy; only Caddy publishes 80/443; the app port is not published; fixed subnet `172.28.0.0/16` trusted for forwarded headers; volumes for data, Caddy certificates), `Caddyfile` and `.env.example`. Treat them as a starting point and fix anything the first `docker compose build` reports.

```bash
# on the VPS (Ubuntu/Debian with Docker + the compose plugin; open ports 80, 443 and 22 only)
git clone <your repository> site && cd site
cp .env.example .env            # edit: SITE_DOMAIN, AllowedHosts, Mail__*, Feed__Sftp__*, Nearby__*, ...
docker compose build
docker compose run --rm --no-deps app hash-password 'a long passphrase'   # paste the output into .env as Admin__PasswordHash (single quotes!)
docker compose up -d
docker compose logs app | grep -i "unsafe config"   # should print nothing
curl -fsS https://<your domain>/health
```

Caddy obtains and renews the certificate by itself once DNS points at the VPS. Update with `git pull && docker compose up -d --build`. Optional: `docker compose exec app dotnet PropertySite.Api.dll import-school-data` (school catchment data).

### Go live, step by step (owner's guide) â€” **untested until a real server exists**

The code lives in a **public** GitHub repository: everyone can read it and its full history. So never commit passwords, keys, real Reapit feed files (their root element carries the FTP credentials) or customer data; secrets live only in environment variables, user-secrets or the server's `.env`. Every time the checks pass on `main`, GitHub builds the website into a Docker image and stores it in GitHub Container Registry. That image is a separate package and stays **private** (an anonymous pull is refused); the deploy workflow's own `GITHUB_TOKEN` can still pull it. `.github/workflows/deploy.yml` can then copy it to your server automatically. The CI workflow does run the image and Caddy configuration on GitHub's machines; the deploy to a real server has not been run yet.

**What is public (in the repository and its history):**

* Agency staff names, photos and business contact details, and the sample listing photos (`sample-feed/`, `appsettings.json`).
* The SFTP host name (in `appsettings.json`); the SFTP username and password are **not** in the repository.
* The end-to-end tests use a throwaway admin password (`web/e2e/helpers.ts`, `web/e2e/start-api.mjs`). It exists only for the temporary test server: never reuse it for the real admin account.

1. **Rent a small Linux server** (Ubuntu 24.04, 1-2 GB RAM, ideally in Sydney) from any provider. Write down its IP address.
2. **Buy or pick a domain** and add a DNS "A" record for the website name pointing at the server's IP.
3. **Make a deploy key** on your own computer: `ssh-keygen -t ed25519 -f deploy_key -N ""`. This makes two files: `deploy_key` (private, secret) and `deploy_key.pub` (public).
4. **Prepare the server.** Log in to it, then run `deploy/bootstrap-vps.sh` with the contents of `deploy_key.pub` as its argument: `sudo bash bootstrap-vps.sh "ssh-ed25519 AAAA..."`. It installs Docker, creates the `deploy` user, the `/opt/leader-properties-site` folder, opens only ports 22, 80 and 443, and writes a template `.env` file.
5. **Fill in `/opt/leader-properties-site/.env`** on the server (domain, staff password hash, SFTP username and password, email settings; see "Checklist" above). Passwords live only in this file.
6. **Give GitHub the keys.** In the repository: Settings, Secrets and variables, Actions. Add these four **secrets**: `DEPLOY_HOST` (the server IP), `DEPLOY_USER` (`deploy`), `DEPLOY_SSH_KEY` (the whole content of the private file `deploy_key`), `DEPLOY_KNOWN_HOSTS` (the output of `ssh-keyscan -H <server ip>`, run on your computer). Add one **variable**: `DEPLOY_ENABLED` = `true`.
7. **Deploy.** Actions tab, Deploy, Run workflow. From then on every green change on `main` deploys by itself. To stop automatic deploys, set `DEPLOY_ENABLED` to anything else.
8. **Check** `https://<your domain>/health` shows `{"status":"ok"}`. The first visit can take a minute while Caddy gets the HTTPS certificate.

To roll back, run the Deploy workflow again from an older commit, or on the server edit `APP_IMAGE=` in `.env` to an older image tag and run `docker compose up -d`.

### Backups, restore and upgrades

What lives in the data directory (`Storage__DataPath`, `/data` in Docker): `propertysite.db` and `schools.db` (SQLite, WAL), `images/` (downloaded listing photos), `keys/` (Data Protection key ring), `archive/` (credential-scrubbed copies of feed files), `outbox/`, `backups/` (automatic pre-upgrade copies) and `school-data/` (re-downloadable).

* **Back up:** `dotnet PropertySite.Api.dll backup <folder>` (Docker: `docker compose exec app dotnet PropertySite.Api.dll backup /data/backups-manual`, then `docker cp`) writes a timestamped folder `propertysite-backup-yyyyMMdd-HHmmss` with consistent copies of both databases (SQLite's online backup API, safe while the site is running) plus `images`, `keys`, `archive` and `outbox`. Run it daily from cron and copy the result **off the server** (object storage, another machine); also use the VPS provider's snapshots. The folder contains the key ring and customer enquiry data: store it privately. The key ring is unencrypted XML on Linux, so protect the volume and backups; losing it only signs everyone out.
* **Restore:** stop the app; copy `propertysite.db`/`schools.db` from the backup into the data directory (delete any stale `*.db-wal` / `*.db-shm` next to them); copy `images` and `keys` back; start the app. If the databases are lost entirely, the site rebuilds from the feed (force re-sync, images are re-downloaded), but enquiries/applications and admin-edited suburb profiles are only in the backup.
* **Schema upgrades:** the schema is created and extended by an additive upgrader at startup (new tables/columns only, nothing dropped or renamed). Instead of introducing EF migrations (more moving parts, and a bad migration is harder to undo on a small single-file database), the app fingerprints the expected schema; when an existing database does not match the stamp it first copies the database to `<data>/backups/pre-upgrade-<UTC time>/` (the last 5 are kept), then upgrades. To roll back an upgrade, stop the app, copy that file back over the database and deploy the previous version. A rename or removal of a column would need a hand-written script; none is planned.

## Public preview link (no server needed, temporary)

`scripts\preview-public.ps1 start` publishes the Release build into `%LOCALAPPDATA%\LeaderPreview`, runs it as its own instance (Production, port 5380, its own empty data folder, the real SFTP feed read-only, admin sign-in off, email off, `Site__PreviewReadOnly=true`) and exposes only that port through a free Cloudflare quick tunnel (`cloudflared` is downloaded once into `%LOCALAPPDATA%\LeaderPreview\tools` and checked against the SHA256 that GitHub publishes for the release; nothing is installed system-wide). It prints a `https://....trycloudflare.com` address. `status` and `stop` do what they say. The SFTP username and password are read from user-secrets into the child process only and are never printed.

* Read-only: every non-GET request under `/api` gets `403` with a clear message (enquiries, applications, sign-in, admin writes), and a thin "Preview site" strip shows in the page header.
* Limits: it works only while this PC, the app and the tunnel are running; the address changes at every start; quick tunnels have no uptime guarantee. It is a way to show the site, not hosting. Start it from a normal PowerShell window (do not pipe its output). If `cloudflared` cannot connect, `-Tunnel ssh` tries `localhost.run` instead.
* Never tunnel the Vite dev server or the dev instance on 5274.

## Front end â†?demo

`leader-properties-1/` (static HTML/CSS/JS, read-only reference) was rebuilt in React: same header/mega-menu, hero with slideshow and search tabs, journey cards, property grid/cards, testimonial, recent sales, agents, results/refine panel, resources, about, contact, footer â€?all fed by the API instead of hard-coded cards. Deliberate differences: pages other than home get a solid navy header (the demo's white nav text is unreadable over its light page heroes), and the demo's missing pages (property detail with inspection times and suburb information, modelled on Domain.com.au) were added. Suburb statistics are derived from the agency's own listings; richer profile text can be set through the admin endpoint.
