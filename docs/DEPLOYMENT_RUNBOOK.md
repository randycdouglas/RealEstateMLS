# Deployment runbook: listing search (monsterasp.net, Windows/IIS)

**Status: completed by slice D1 (2026-12-09).** The application, scripts and publish profile it describes are built and tested; the site id is known (`site116128`). Lines marked **(verify)** depend on the monsterasp panel and can only be confirmed on the first deploy. Nothing is deployed until the owner approves.

Target:

| Address | What it is |
| --- | --- |
| `https://search.beautifuldayrealty.com` | The first tenant's search site (tenant `beautifulday`). Behind Cloudflare, proxied, SSL mode Full (strict) |
| `https://search-admin.beautifuldayrealty.com/admin` | Admin, from slice L10. A second binding on the **same** site (decision H-2). Before L10 it answers a plain 404 |
| `https://site116128.siteasp.net/?account=beautifulday` | The host's own test address, reached directly (not through Cloudflare), for checking a deploy. Never indexable |

Database: a second monsterasp MSSQL database (`db86xxx`), reachable only from the hosted site. This is a different site and a different database from the brokerage website (`www.beautifuldayrealty.com`, `site115684`, `db86170`), which has its own runbook in its own repository. Nothing here touches them.

Modelled on the brokerage site's runbook, which was exercised on this host on 2026-12-08. Nothing here is done automatically: **no deploy happens without the owner's instruction.**

**Deployed is not launched.** The first deploy shows **sample listings** under a "Sample data" banner. Every response tells robots to stay away (`X-Robots-Tag: noindex, nofollow`, a `noindex` meta, `robots.txt` `Disallow: /`) until `Indexing:LaunchApproved` is true **and** the tenant no longer shows sample data (section 5). **Do not deploy a build older than slice D1.**

## 0. Decisions already taken (reasons in `DESIGN_DECISIONS.md`)

1. **One site, two names.** `search` and `search-admin` are bindings of one monsterasp site. A second subdomain slot would be a separate, empty website and cannot serve this application's admin. If the panel refuses a second binding on a subdomain-slot site, use path mode: in `appsettings.Production.json` set `Admin:Hosts` to `["search.beautifuldayrealty.com"]` (a commit), and admin lives at `https://search.beautifuldayrealty.com/admin`. Tell the architect which mode is in use; record it in the appendix.
2. **No host redirects.** There is no apex or `www` form of this site. Leave the panel's "redirect all domains to one" **disabled**: it would redirect the admin host and the test address.
3. **Content and listings come from the application, not from SQL.** The imported script carries schema only. At every start the seeder inserts what is missing (the tenant, its domain, its look, the sample source); the sync then loads the sample listings by itself. Nothing an administrator changes is overwritten by a redeploy.
4. **Proxy trust.** `X-Forwarded-Proto` and `CF-Connecting-IP` are believed only from the Cloudflare ranges in `ForwardedHeaders:KnownNetworks`. Review the list against `https://www.cloudflare.com/ips/` about once a year; a stale list fails safe.
5. **Key and media folders** default to `App_Data/keys` and `App_Data/media` under the site folder. They survive a redeploy only because the publish profile keeps extra server files and the publish output has no `App_Data` folder.
6. **Secrets** (connection string, job token, later the admin bootstrap password, mail password and the Spark access token) live only in `appsettings.Local.json` on the server and in your password manager. Never in git, never in chat, never in a screenshot.

## 1. One-time setup

### 1.1 Site and runtime (owner)

1. In the monsterasp panel create the website in a free **subdomain** slot for `search.beautifuldayrealty.com`. **(verify)** the panel's wording and whether the slot asks for the name at creation.
2. Runtime **.NET 10**, in-process hosting; datacenter **USA**. **(verify)**; if .NET 10 is not offered, stop and tell the architect.
3. Note the site id (`siteNNNNNN`), the Web Deploy host and user. Record them in the appendix (they are not secrets; the Web Deploy password is).
4. Done in D1: the site id `site116128` is in the publish profile (`MSDeployServiceURL`, `DeployIisAppPath`, `UserName`) and `Tenancy:PlatformHosts` is `["site116128.siteasp.net"]` in `appsettings.Production.json`.

### 1.2 Bindings

- `search.beautifuldayrealty.com` (the slot's own name).
- `search-admin.beautifuldayrealty.com`: try to add it as an additional domain of the **same** site. **(verify)** that a subdomain-slot site accepts a second domain. If not: decision 1, path mode. Not needed until L10; adding it now only proves the answer.

What each host serves (from D1):

| Host | Behaviour |
| --- | --- |
| `search.beautifuldayrealty.com` | The tenant's search site. `/admin` and `/account` are 404 here (unless path mode) |
| `search-admin.beautifuldayrealty.com` | Before L10: plain 404 `Not found` for everything except `/healthz` and `/robots.txt`. From L10: `/` → `/admin` → sign-in |
| `site116128.siteasp.net` | Platform host: `/` is the platform page; `/?account=beautifulday` is the tenant site with canonical links pointing at `search.beautifuldayrealty.com` |
| anything else, the bare IP address | plain 404 |

### 1.3 DNS (Cloudflare; the zone already exists for the brokerage site)

| Name | Type | Value | Proxy |
| --- | --- | --- | --- |
| `search` | A or CNAME | the monsterasp target the panel shows for this site **(verify)** | proxied |
| `search-admin` | same | same | proxied (only if the binding exists) |

- SSL/TLS mode is already **Full (strict)** for the zone. Never Flexible.
- **(verify)** whether monsterasp can issue its certificate while the record is proxied; if not, set the record DNS-only until the certificate is issued (section 1.4), then proxy it.
- Do not create any name two levels deep (`admin.search…`): Cloudflare's free certificate does not cover it.
- No Page Rule, Transform Rule or Worker that rewrites `robots.txt` or strips `X-Robots-Tag`. Leave "Cache Everything" off: HTML must not be cached at the edge.
- HSTS at Cloudflare: off for this host (the application sends the header).
- Existing records (`@`, `www`, `admin`, mail) are not touched.

### 1.4 SSL

Enable the free certificate for each binding in the panel **(verify)**. Confirm `https://` works on each name. Note each certificate's expiry date in the appendix and check about a month before it that renewal happened (the brokerage runbook, section 1.4, lists what to do if renewal fails behind the proxy).

If the site loops on redirects: add `"Security": { "HttpsRedirect": false, "Hsts": false }` to the server's `appsettings.Local.json`, read `/internal/diag`, and tell the architect what it shows.

### 1.5 Database

1. Create the second MSSQL database. Note server, database name and login in the appendix; check the plan's size limit **(verify)** and record it (it matters when the real feed arrives).
2. It is reachable only from the hosted site. Do not run `dotnet ef database update` from a PC.
3. Create `appsettings.Local.json` **on the server** (a ready-to-fill copy is `.local/appsettings.Local.template.json` on the build PC; it is git-ignored, and the password and token in it are placeholders you replace), in the site root next to `ListingSearch.Web.dll`:

```json
{
  "ConnectionStrings": {
    "Default": "Server=<server>;Database=<database>;User Id=<login>;Password=<password>;Encrypt=False;MultipleActiveResultSets=True"
  },
  "Internal": {
    "JobToken": "<a random string of at least 32 characters>",
    "SettingsToken": "<another random string of at least 32 characters; lets the Beautiful Day Realty admin choose the listing area (L10-A)>"
  }
}
```

The connection-string shape follows what worked for the brokerage database **(verify)** for this one. Later slices add `Admin` (L10), `Email` (L8) and `Sources:roam:AccessToken` (L17) to this same file; each slice's release note in section 2 says so.

### 1.6 Key folder and media folder

`App_Data/keys` (antiforgery now; admin and consumer sign-in cookies later) and `App_Data/media` (tenant logos now; uploads from L11). Created at first start; the application proves both writable at every start and refuses to start otherwise. Back them up with the database. Never publish with "remove additional files at destination". Observed in D1: nothing beyond this; a publish output has no `App_Data` folder, and the first start creates both folders.

### 1.7 Web Deploy

Publish with `scripts\publish-prod.ps1` (it asks for the Web Deploy password, or reads the one saved by `scripts\save-deploy-password.ps1` in `%LOCALAPPDATA%\RealEstateMLS\deploy.cred`, encrypted for your Windows account and kept apart from the brokerage site's). It uses only the committed profile `src/ListingSearch.Web/Properties/PublishProfiles/ListingSearch-WebDeploy.pubxml` (D1). The password is not saved in it. Do not use a profile downloaded from the panel or generated by Visual Studio (it saves the password and does not protect `App_Data`); delete it or leave it untracked.

## 2. Every release

1. **Verify locally:** `dotnet build` (0 warnings) and `dotnet test` on the commit being released.
2. **Back up** the database and the `App_Data` folder in the panel. **(verify)**
3. **Generate the schema script:** `pwsh scripts\make-schema.ps1` → `.local\schema.sql` (idempotent, UTF-8 without BOM). Read it once for anything destructive.
4. **Import the script** in the panel, **before** publishing. Confirm `__EFMigrationsHistory` lists every migration. The first time, this creates the whole schema.
5. **Publish** with the committed profile (`scripts\publish-prod.ps1`; it asks for the Web Deploy password and never writes it down). The output must contain `appsettings.Production.json` and `web.config`, and must not contain `appsettings.Local.json` or `App_Data`.
6. **Smoke test** (section 3).

If step 4 is skipped the application refuses to start and names the missing migrations. No data script is ever imported.

### 2.1 First deploy (the D1 build)

Order: site, bindings, DNS and certificate (1.1 to 1.4) → database and server `appsettings.Local.json` (1.5) → site id committed (1.1 step 4) → import schema → publish → wait about half a minute for the first sample sync → smoke test.

### 2.2 Per-slice release notes

**(Each later slice adds a short subsection here: new migration name, new keys for the server's `appsettings.Local.json`, new checks.)**

**L10-S (feed switch-over).** No migration beyond `20261210031505_ComplianceProfile`: run `scripts\make-schema.ps1`, back up the database, import `.local\schema.sql` in the panel, then `scripts\publish-prod.ps1` (it refuses a stale schema file). After this release the site is unchanged (sample banner; `/internal/diag` shows `cutover: beautifulday -> roam: waiting for token`). To switch: download `appsettings.Local.json`, run `scripts\make-server-settings.ps1`, upload the file it writes, replacing the old one, and run `scripts\watch-cutover.ps1`; within about 15 minutes the real listings replace the sample ones. `.github/workflows/wake.yml` pings `/healthz` every 2 hours so an idle site wakes.

**L8 (listing inquiries).** Migration `Leads` (table `Leads`): run `scripts\make-schema.ps1`, back up the database, import `.local\schema.sql` in the panel, then publish. Release the Beautiful Day Realty site first (its intake is inert until its `Leads:IntakeToken` is set). Then connect the two: download the search site's `appsettings.Local.json`, run `scripts\make-server-settings.ps1` (it keeps the Spark token and the settings key, makes `Leads:beautifulday:Token` once, and writes `.local\server\appsettings.Local.json` and `.local\server\bdr-search-settings.json`), upload the first to the search site; merge the `Leads` section of the second into the brokerage site's `appsettings.Local.json` and upload it. Nothing is printed. Check both `/internal/diag` pages: the search site shows `leads beautifulday: configured yes, waiting 0, gave up 0, last delivered never`, the brokerage site shows `lead intake: configured`. Send a test inquiry from a listing page and see it in the brokerage inbox. A lead that cannot be delivered stays in the table and shows as `waiting` or `gave up` in diag; `POST /internal/run/leads` (job token) tries again now.

**L16 (hardening and SEO).** No migration. New keys, all optional: `Security:CspMode` (`enforce` by default; `report` while checking a page, `off` only as a last resort), `Security:HstsDays` (30 by default; 365 at launch), `RateLimit:SearchPerMinute`, `RateLimit:ListingPerMinute`, `RateLimit:SitemapPerMinute`. After the release open a listing page with the browser console: no Content-Security-Policy messages, the gallery works, photos show. If something is blocked, set `Security:CspMode` to `report` in the server file, tell the architect, and fix the policy. `Sources:{code}:MediaHosts` must be bare lower-case host names or the site refuses to start.

**B2 (appearance sync).** Migration `TenantThemeKey` (column `Tenants.ThemeKey`): run `scripts\make-schema.ps1`, back up the database, import `.local\schema.sql` in the panel, then publish. No new keys (the existing `Internal:SettingsToken` is used). No visual change until the brokerage site pushes a look. Check `appearance beautifulday: ...` in `/internal/diag`. Rollback: choose Classic on the brokerage site, or `UPDATE Tenants SET ThemeKey = NULL WHERE [Key]='beautifulday'`.

## 3. Smoke test after deploy

PowerShell, `curl.exe` (`-I` shows headers only; nothing follows redirects). Expected output is noted on each line; `/internal/diag` is described below.

```powershell
curl.exe -sI https://search.beautifuldayrealty.com/                 # 200, X-Robots-Tag: noindex, nofollow, Strict-Transport-Security
curl.exe -s  https://search.beautifuldayrealty.com/healthz          # Healthy
curl.exe -s  https://search.beautifuldayrealty.com/robots.txt       # User-agent: * / Disallow: /
curl.exe -sI https://search.beautifuldayrealty.com/sitemap.xml      # 404 until launch
curl.exe -sI https://search.beautifuldayrealty.com/search           # Content-Security-Policy present (L16)
curl.exe -sI http://search.beautifuldayrealty.com/search            # redirect to https, same path
curl.exe -sI https://search.beautifuldayrealty.com/admin            # 404
curl.exe -sI https://search-admin.beautifuldayrealty.com/           # 404 before L10 (skip in path mode)
curl.exe -sI "https://site116128.siteasp.net/?account=beautifulday" # 200, not redirected, X-Robots-Tag present
curl.exe -s -H "X-Internal-Token: <Internal:JobToken>" https://search.beautifuldayrealty.com/internal/diag
```

- `/internal/diag`, recorded in the appendix the first time: `scheme: https`; `remote trusted: yes` through `search` and `no` through `siteasp.net`; `client address:` is your own public address through `search`; `tenant: beautifulday`; `indexable: no`; `pending: 0`; both folders `writable`; `source sample-houma: listings` about 300 with a recent `last success`. Anything else: tell the architect.
- If the source line shows 0 listings after a minute: `curl.exe -s -X POST -H "X-Internal-Token: <token>" https://search.beautifuldayrealty.com/internal/run/sync`, then read diag again.
- In a browser: the black header with the Beautiful Day Realty logo, the two typefaces, the "Sample data" banner; a search for Houma lists cards with placeholder photos; a card opens a detail page; a made-up URL shows the branded not-found page; no console errors; no request to any other origin; no redirect loop.
- `view-source`: canonical links are on `https://search.beautifuldayrealty.com`; there is a `noindex` robots meta.
- Redeploy the same build once and repeat: nothing changed, the key folder still holds the same key file, the listing count did not double.
- Then, in the brokerage site's admin, `SearchBaseUrl` can stay `https://search.beautifuldayrealty.com` (its gate G8), and that repository's S8 can be built.

## 4. Rollback and trouble

- **App:** redeploy the previous build.
- **Database:** never run migrations down; restore the pre-release backup with the matching `App_Data`.
- **`HTTP Error 500.30`:** in the panel's File Manager set `stdoutLogEnabled="true"` in the server's `web.config`, request the site once, read the newest log, look for `Startup checks failed:`; each line names one thing to fix and never contains a secret. Turn logging off again.
- **Redirect loop:** section 1.4.
- **Listings must come down (L10-S):** set `Cutover:Source` to `sample-houma` in `appsettings.Production.json` and publish (about 5 minutes); the swap happens on the next sync cycle. Token withdrawn: `scripts\make-server-settings.ps1 -Remove`, upload. Full reload of the feed: `UPDATE ListingSources SET ModificationCursorUtc = NULL WHERE Code = 'roam'`.
- **Listings missing or old:** `/internal/diag` source line; then `POST /internal/run/sync`; then the stdout log.

## 5. Launch (later; not part of the first deploy)

Launch needs all of: real listings (L17 live and the tenant switched from `sample-houma` to `roam`), ROAM's display rules entered in the compliance profile (L5) and, if ROAM requires it, their approval of the site; the brokerage's confirmed contact and licence details entered as tenant data; lead forms tested (L8); hardening done (L16); and the owner's explicit approval, recorded by the commit that sets `"Indexing": { "LaunchApproved": true }` in `appsettings.Production.json`. Then check on `search`: no `X-Robots-Tag`, no `noindex` meta on `/search`, `robots.txt` no longer `Disallow: /`; and on the admin host and `siteasp.net`: still blocked.

Launch checklist (L16): `/internal/diag` shows source `roam` with about 2,300 listings, a last success under 12 hours old and no error; a listing page shows the listing attribution; the ROAM notice is sent and the agreement signed; the end-to-end inquiry test (L8) and the CSP console check passed; the `Content-Security-Policy` header is present; no sample banner.

Launch commit: `Indexing:LaunchApproved: true` and `Security:HstsDays: 365` in `appsettings.Production.json`; test; publish; then verify the headers, `robots.txt` (with its `Sitemap:` line), `sitemap.xml`, a 404 page, that a filtered search says `noindex, follow`, and diag; the admin host and the `siteasp.net` address must still be blocked. Submit the sitemap in Google Search Console and Bing Webmaster Tools.

Emergency close: set `Indexing:LaunchApproved` to `false` in the server's `appsettings.Local.json`.

## Appendix: this deployment's identifiers (no secrets)

- Website: site id `site116128`, test address `site116128.siteasp.net`, Web Deploy host `site116128.siteasp.net`, user `site116128`, IIS app path `site116128`; datacenter …, runtime ….
- Bindings: `search.beautifuldayrealty.com`; `search-admin.beautifuldayrealty.com` (added: yes / no, panel refused → path mode).
- DNS: `search` record type …, target …, proxied …; `search-admin` ….
- Certificate expiry dates: ….
- Database: MSSQL `db86532` on `db86532.databaseasp.net`, login `db86532`, size limit …. Connection-string shape that worked: ….
- Cloudflare ranges in `ForwardedHeaders:KnownNetworks`: copied 2026-12-08 (15 IPv4, 7 IPv6), via the brokerage repository's settings.
- First `/internal/diag` reading: ….
- Launch state: **not deployed**.

## L10-R: own-office rentals and rent display

1. Back up the database, run the schema script (migration `TenantOfficeAndLeaseFrequency`), then publish.
2. The first start clears the ROAM cursor once (`roam-refetch-1`); the next pass reloads the area and records each rental's lease frequency. Check `/internal/diag` for the line `source roam lease frequency: ...`.
3. If the feed answers HTTP 400 for the lease field, set `Sources:roam:LeaseFrequencyField` to blank in `appsettings.Local.json` and restart.
4. The owner sets the office ID in the Beautiful Day Realty admin (S15). To roll back, save a blank ID with "All rentals in our area".
