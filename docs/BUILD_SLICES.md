# Build slices: RealEstateMLS (listing search service)

Ordered vertical slices for the implementer (Sonnet), built **one at a time**. The design is in `ARCHITECTURE.md`, `LISTING_SEARCH_DESIGN.md` (LS), `SEARCH_URL_CONTRACT.md` (the versioned public link contract) and `DESIGN_DECISIONS.md` (why, and what was rejected). If a slice needs a decision those docs do not make, stop and ask the architect; do not design in the build pass.

The Beautiful Day Realty brokerage website is a separate repository (`BeautifulDayRealty`) with its own slices. Nothing here depends on it at build or run time, and nothing here may reference its code. Where a slice says "copy from the brokerage repository", it means a one-time file copy into this repository, after which the copy is owned here.

Revised 2026-12-08 (second revision): the order now reaches a viewable, deployable search on sample data as early as possible.

## Rules for every slice

- Done means: solution builds with zero warnings, all tests pass, any schema change has an EF migration, development startup migrates and seeds cleanly on an empty LocalDB, and the acceptance criteria below are demonstrated (test or manual check noted in the slice report).
- Stay inside the slice. No speculative features, no package beyond those named in the architecture.
- No hardcoded phone numbers, hours, rates, license numbers or MLS wording in code or Razor. Blank data hides its element.
- Every page is static SSR, admin included. No interactive render mode, no `blazor.web.js`, no inline `<script>` body, no `<style>` element and no `style=` attribute in any `.razor` file (guard test from S0).
- The public URL contract is frozen once `L3` ships. Any change to paths, parameter names, canonical form or a test vector is a contract change: update `SEARCH_URL_CONTRACT.md` (version rules in its section 1) in the same slice, and tell the architect.
- **Read-only folders:** `C:\Users\rdouglas\source\repos\Storefront.Design` and `C:\Users\rdouglas\source\repos\BeautifulDayRealty`. Read and copy from them; never edit, build, commit or run anything in them.
- **Nothing is downloaded** except NuGet packages named in the architecture. A slice that needs a file from the internet (Leaflet in L9, a new font, a Cloudflare address list) names it, and the owner approves the download first.
- **No secret is written anywhere tracked**: no connection string with a password, no feed token (the Spark demo token included), no admin password, in any file, test, fixture, log line or slice report.
- **No slice deploys, commits or pushes on its own.** Commit and push when the owner says so; deploy only by the runbook with the owner's approval.
- End each slice with a short report: what was built, how each criterion was verified, anything deferred, anything observed that contradicts the docs. From B1 onward, slices that change a public page attach screenshots at 1440 px and 390 px wide.

## Order

```text
S0   Repository scaffold
L1   Tenancy core and seeding
B1   Tenant theme: the brokerage look as tenant data
L2   Listing schema, provider abstraction, sample sync
L3   Search results + sample marking          (contract frozen here)
L4   Listing detail                            <- first viewable search, locally
D1   Deploy readiness                          <- may go live, unlaunched, at search.beautifuldayrealty.com
       (owner: runbook deploy; then the brokerage repository's S8 "Search links" can be built and deployed)
L6   Back to site                              <- completes the brokerage S8 round trip
L5   Compliance profile
L7   Advanced filters + presets
L8   Inquiry and leads
L9   Map search
L10  Admin: platform
L11  Admin: tenant
L12  Links for your website
L13  Mortgage estimate + share
L14  Consumer accounts
L15  Saved-search alerts (optional)
L16  Hardening and SEO
L17  Spark RESO Web API provider               (blocked until the ROAM key arrives; then it jumps the queue, after L5)
L10-S Feed switch-over (sample to ROAM, configuration-driven)   (after L17; removed again when L10 lands)
```

Slice ids are stable names, not positions: `B1` and `D1` are new, `L5` and `L6` swapped places, and `L17` may be built any time after `L5` once it is unblocked.

---

## S0. Repository scaffold

State today: the repository exists at `C:\Users\rdouglas\source\repos\RealEstateMLS`, is a git repository on `main` with remote `origin` = `https://github.com/randycdouglas/RealEstateMLS.git`, and contains only `docs/` (six files). Do not run `git init` and do not touch `docs/`.

Scope, exactly:

1. Root files:
   - `.gitignore`: `bin/`, `obj/`, `.vs/`, `.idea/`, `*.user`, `*.suo`, `*.log`, `TestResults/`, `publish/`, `App_Data/`, `.local/`, `appsettings.Local.json`, `appsettings.*.Local.json`, `*.pubxml.user`, `.env`.
   - `.gitattributes`: `* text=auto`.
   - `global.json`: SDK `10.0.100`, `rollForward` `latestFeature`.
   - `Directory.Build.props`: `TargetFramework` `net10.0`, `Nullable` enable, `ImplicitUsings` enable, `TreatWarningsAsErrors` true.
   - `RealEstateMLS.slnx` with folders `/src/` and `/tests/` holding the four projects.
2. `src/ListingSearch.Contract`: class library, no package or project references. One type: `public static class ContractVersion { public const string Value = "1"; }`.
3. `src/ListingSearch.Web`: Blazor Web App (`dotnet new blazor --interactivity None --empty`, then adjusted):
   - References `ListingSearch.Contract`. No NuGet package yet (EF Core arrives in L1).
   - `Program.cs`: loads optional `appsettings.Local.json` last; `AddRazorComponents()` with no interactive mode; `AddHealthChecks()`; `MapStaticAssets()`; `MapHealthChecks("/healthz")`; `MapRazorComponents<App>()`; ends with `public partial class Program;`.
   - `App.razor` does **not** reference `blazor.web.js`.
   - One page at `/`: an `<h1>` "Listing search" and a line "URL contract version 1" taken from `ContractVersion.Value`. It is replaced in L1; no other copy.
   - `appsettings.json`: `AllowedHosts` `*`; `ConnectionStrings:Default` = `Server=(localdb)\\MSSQLLocalDB;Database=ListingSearch;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true` (unused until L1). `appsettings.Development.json`: logging only.
   - Project file: a `UserSecretsId`; `appsettings.Local.json` never copied to publish; `App_Data/**` removed from every item group (the brokerage project file shows the proven form).
   - `Properties/launchSettings.json`: one profile, `https`, `https://localhost:7102`, environment Development.
   - `wwwroot/css/search.css`: a minimal reset only (box-sizing, margin 0, system font). B1 writes the real stylesheet.
4. `tests/ListingSearch.Contract.Tests` (xunit 2.9.3, xunit.runner.visualstudio 3.1.4, Microsoft.NET.Test.Sdk 17.14.1; references the Contract project only).
5. `tests/ListingSearch.Tests` (the same three packages plus `Microsoft.AspNetCore.Mvc.Testing` 10.* and `AngleSharp` 1.*; references both source projects), with a `SearchFactory : WebApplicationFactory<Program>` running as Development and a `RepoRoot` helper that finds the repository root from the test assembly's location.

Acceptance:

- From the repo root, `dotnet build` finishes with 0 warnings and 0 errors, and `dotnet test` passes.
- `dotnet run --project src/ListingSearch.Web` serves `https://localhost:7102/` (200, the heading) and `https://localhost:7102/healthz` (200, `Healthy`). Integration tests assert the same through `SearchFactory`.
- The HTML of `/` contains no `<script` element (test).
- Contract test: `ContractVersion.Value` is `"1"` and the file `docs/SEARCH_URL_CONTRACT.md` contains `**Contract version: 1**`.
- Architecture test: fails if the `ListingSearch.Contract` assembly references any assembly whose name starts with `Microsoft.EntityFrameworkCore`, `Microsoft.AspNetCore` or `ListingSearch.Web`.
- Guard tests (in `ListingSearch.Tests`, walking the source tree from `RepoRoot`):
  - no `.razor` file under `src/` contains `blazor.web.js`, a `<style` element, a `style="` attribute, or a `<script` element without a `src` attribute;
  - no tracked `appsettings*.json` under `src/` contains `Password=`, `User Id=`, `databaseasp.net` or `REPLACE`, and `appsettings.json` names `(localdb)`;
  - `.gitignore` contains `appsettings.Local.json`, `App_Data/`, `.local/` and `*.pubxml.user`.
- `dotnet publish src/ListingSearch.Web -c Release -o .local/publish-s0` produces no `App_Data` folder and no `appsettings.Local.json` (recorded in the report; nothing is uploaded).
- `git status` shows only new files outside `docs/`; nothing in `docs/` changed; no file from the brokerage repository is present.

Out of scope: EF Core, any entity, tenancy, styling beyond the reset, the tool manifest, a publish profile, any deploy.

---

## L1. Tenancy core and seeding

Scope: packages `Microsoft.EntityFrameworkCore.SqlServer` and `.Design` (10.*); a local tool manifest with `dotnet-ef` (the version the brokerage repository pins is proven on this machine); `SearchDbContext`; `Tenant`, `TenantDomain` (with `IsPrimary`), `SeedSet`; migration `InitialTenancy`; tenancy options; resolver + middleware (LS 2.2, all nine steps, both kinds of 404); `TenantUrls` helper; 503 response; platform page at `/` on platform hosts; `Seeder` with the rules of LS 2.4 (tenants `beautifulday` and, under `Seed:DemoTenant`, `demo`; set `beautifulday-domains-1`); Development `Migrate()` then seed; `/healthz` gains a database check (hand-written, no package); a minimal tenant layout showing the tenant name and a home page stub ("Listings are being set up.").

Acceptance (integration tests unless noted):

- A host with a `TenantDomain` row resolves its tenant and ignores `?account=`. With two domains for one tenant, both serve and both render the canonical link on the primary host.
- Platform host + `?account=key` resolves; platform host with no key serves the platform page at `/` and a plain-text `Not found` 404 elsewhere.
- A `TenantDomain` row naming a platform host is ignored.
- An unknown host gets the plain-text 404 (body exactly `Not found`, no `<html>`). A resolved tenant with an unknown path gets the branded 404 with a link to its search home.
- `/admin` and `/account` are 404 on a host that is not in `Admin:Hosts`. On a host that is only an admin host, `/` and `/search` are plain 404 and `/healthz` is 200.
- A host that is both an admin host and a tenant host (path mode) serves the tenant site at `/`.
- Draft, Suspended (503 + `Retry-After`, no tenant name) and Closed/unknown key (404) behave per the design.
- When resolved by query, every rendered internal link and form carries `account=key`; when resolved by domain, none does.
- Seeder: running twice changes nothing; an edited tenant name survives a further run; with `Seed:TenantDomains:beautifulday` set, the domain row is created once and, after it is deleted, does not come back; without the setting no `SeedSet` row named `beautifulday-domains-1` is written; `demo` exists only when `Seed:DemoTenant` is true.
- Seeded `beautifulday` has blank phone, email, address and license text, and the layout renders none of their elements.
- `/healthz` is 200 with the database up and 503 when it cannot connect.
- Guard test: `Migrate` / `MigrateAsync` is called only inside the Development branch.

## B1. Tenant theme: the brokerage look as tenant data

Design: LS section 9 (all of it). Purpose: from here on every page is built in the first tenant's real look, so the owner reviews real pages.

Scope:

- Branding columns on `Tenant` (LS 9 table) + migration; `Media` entity + migration; `MediaStore` (save bytes under `Media:Path` with a random name, read back) and `GET /media/{name}` (long cache headers, 404 for unknown names, never serves a path outside the folder). No upload UI.
- `BrandColor` / `BrandPalette` ported from `Storefront.Design/Branding.cs` into `ListingSearch.Web/Common` with Storefront's unit tests, extended with the optional colours, derivations and contrast rules of LS 9.
- Font catalogue with `system` and `cormorant-dm-sans`. Copy `cormorant-garamond.woff2`, `dm-sans.woff2`, `OFL-CormorantGaramond.txt` and `OFL-DMSans.txt` from `BeautifulDayRealty/src/BeautifulDay.Web/wwwroot/fonts/` to `src/ListingSearch.Web/wwwroot/fonts/`. Do not copy the italic file.
- `GET /theme.css` (tenant-resolved; LS 9).
- `wwwroot/css/search.css`: the fixed scale and base rules (read `BeautifulDayRealty/src/BeautifulDay.Web/wwwroot/css/site.css` for the values; write this file fresh, using only the custom properties of LS 9 for colour and font), header band, footer band, buttons, links, focus ring, card, form controls, skip link, the branded not-found page.
- Public layout per LS 9: skip link, header (logo or name, **Search**, parent-site link), main, footer (logo or name, contact block, license text, "Powered by" only when configured).
- Copy `BeautifulDayRealty/src/BeautifulDay.Web/wwwroot/images/BeautifulDayRealty_logo.webp` to `src/ListingSearch.Web/Data/Seed/tenants/beautifulday/logo.webp`, unmodified; seed sets `beautifulday-brand-1` (colours, `FontPair`, logo media with its pixel dimensions read from the file once and recorded in the seed, `LogoAlt`) and `demo-brand-1` (LS 9 table).

Acceptance:

- `BrandPalette` unit tests: Storefront's; strict parsing (`#RGB`, names, `rgb()`, trailing text all rejected); each derivation; each contrast rule with a passing and a failing value; a failing stored value falls back and the page still renders.
- The copied logo's SHA-256 is `a8716b68f7be2c327e0488ea4d9cedf9e0555d536049107772ba3becbe047272`, and the bytes served at the seeded `/media/{name}` hash to the same value (test). The two font files hash to `d80df8ff5aecd299a61549f9e29ab1ed0b9b05f4ea71d50fe978e07d5240b235` (Cormorant Garamond) and `9fea608a947e67020c33cad9a6fe3d60c54119dfb8cff87768a8117a15ed7543` (DM Sans) (test).
- `/theme.css` for `beautifulday` contains exactly the LS 9 values (`--bg: #F8F5EF`, `--text: #292929`, `--primary: #000000`, `--header-bg: #000000`, `--footer-bg: #000000`, `--surface-alt: #D6CEC3`, `--heading: #171717`, `--muted: #57534E`, `--border: #807970`, `--on-header: #F8F5EF`), the two `@font-face` rules and both font-family properties. For `demo` it contains the demo colours, derived optional values, no `@font-face`, and the system stacks (tests).
- `/theme.css` with the current `v` is `immutable`; with a stale or missing `v` it is `no-cache`; it is tenant-resolved (the two tenants get different bodies; an unknown host gets the plain 404).
- The `beautifulday` header renders one `<img>` with the seeded media URL, alt "Beautiful Day Realty", `width` and `height` attributes, inside a link to the search home; the `demo` header renders the name as text and no `<img>`. The footer repeats the same rule.
- Header shows the parent-site link "Beautiful Day Realty" → `https://www.beautifuldayrealty.com` for `beautifulday`, and none for `demo`.
- No colour literal appears in `search.css` outside the platform-default `:root` block and the fixed error/success values (test over the file); no `.razor` file contains a colour literal.
- Seeding: the brand set applies once; after changing `BrandPrimary` in the database a further run leaves it; after nulling `LogoMedia` a further run does not restore it.
- Screenshots in the report, 1440 px and 390 px: the `beautifulday` home stub and not-found page beside the header and footer of `https://www.beautifuldayrealty.com` (or the brokerage site run locally). Expected to match: black bands, logo size, heading and body typefaces, ivory page, button shape. Expected to differ: navigation items, page content.
- If the logo shows a visible box edge against the black band, stop and report; do not alter the file.

## L2. Listing schema, provider abstraction, sample sync

Scope: `ListingSource` (with the compliance columns needed now: `IsSample`, `DisplayableStatuses`, `MaxDataAgeHours`, `MaxResultsPerSearch`; the rest arrive in L5), `TenantSource`, `Listing`, `ListingMedia`, `OpenHouse`, `SyncRun`; `IListingProvider` and DTOs exactly as LS 5.2; `ListingSyncService` (incremental with window and cursor rule, open houses, reconcile, lock; LS 5.3) using an injected `TimeProvider`; `SampleListingProvider` (LS 5.4); `scripts/make-sample-photos.ps1` and its 24 committed SVG files under `wwwroot/sample/`; seeded source `sample-houma` and sets `beautifulday-sources-1`, `demo-sources-1`; background service (first pass 15 seconds after start, then by interval); `POST /internal/run/sync` with the token rule of architecture section 3.

Acceptance:

- First sync on an empty database loads between 280 and 320 listings with media and open houses. A second sync at the same instant fetches and changes nothing. After the test clock advances one day, a sync changes only that day's listings (asserted via `SyncRun` counts) and the total is still between 280 and 320; after 400 simulated days it still is.
- The cursor moves only after a fully drained pass: a provider double that throws on its second page leaves the cursor unchanged, and the next pass completes and sets it to pass start minus five minutes.
- Open houses: replaced as a set; a failing open-house stream leaves the previous rows; a record for an unknown `ListingKey` is skipped.
- Reconcile marks a dropped key `Removed`; a key stream returning under half the known keys removes nothing; a removed key that returns is restored.
- Two concurrent sync calls for one source: one runs, one exits.
- Every sample listing has a `SAMPLE-` number, a fictional office name, a media URL that exists under `wwwroot/sample/`, and coordinates inside its community's bounding box (unit test over the generator, for day 0 and day 400).
- The 24 SVG files exist, each under 4 KB, each containing the word "Sample", none containing a `<script` or an external reference (test).
- Upsert mapping unit tests cover derived columns (`TypeBucket`, `PriceReduced`, `AddressSlug`).
- `POST /internal/run/sync`: 404 without the header, with a wrong token, or with a configured token shorter than 32 characters; 200 with the right one.

## L3. Search results + sample marking

Scope: `SearchQuery` in `ListingSearch.Contract` (parse, clamp, canonicalize, serialize; `SEARCH_URL_CONTRACT.md`), with the contract's section 7 test vectors as data-driven tests; `ListingSearchService` with the core filters (`q`, `city`, `zip`, price, beds, baths, `type`, `status`), sorts, paging; `/` search home (heading "Search homes for sale", the search form, a link per city present in the tenant's listings) and `/search` with filter bar, list and grid views, cards, pager; `SampleBanner`; the robots meta driven by a first, simple `IndexingPolicy` that always answers "not indexable" (D1 completes it); the "Listings are being set up." state.

Pages are built in `search.css` with the B1 properties: cards are white with the card radius and shadow, photo 4:3 on top, price in the heading face, then address, then beds / baths / square feet, then a status badge; the grid is one column below 48rem, two from 48rem, three from 64rem.

Acceptance:

- `SearchQuery` round-trip, clamping, inverted-range and unknown-parameter unit tests; every contract vector that does not need `SearchLinks` passes.
- On completion the contract document's status line is changed from draft to frozen at version 1.
- Each core filter and each sort has an integration test against seeded data; paging totals are correct; page size is 24.
- Changing any filter produces a URL that reproduces the same results when opened fresh; `rel=canonical` is the canonical serialization on the tenant's canonical origin.
- The sample banner and exactly one robots meta (`noindex, nofollow`) are on every page of a tenant with a sample source.
- A tenant not subscribed to a source sees none of its listings.
- With JavaScript disabled the search form, filters, sort and pager all work (they are plain GET forms and links).
- Screenshots, 1440 px and 390 px: search home, results in list view, results in grid view, an empty result.

## L4. Listing detail

Scope: `/listing/{listingId}/{slug?}`: gallery ES module (`wwwroot/js/gallery.js`) with a no-JS fallback of plain images, price and status, address, key facts, remarks, details sections, open houses, a "View on map" link to OpenStreetMap by coordinates when the address may be shown (replaced by the inline map in L9), back-to-results, Open Graph tags; MLS-number shortcut from `q`.

Acceptance:

- Detail resolves by MLS number within the tenant's sources only; other tenants' sources and `Removed` listings are the branded 404 with a link to search.
- `InternetAddressDisplayYN = false` shows "Address withheld", no address slug and no map link; `InternetEntireListingDisplayYN = false` is 404 and absent from results.
- Gallery is keyboard-operable; images have alt text; with JavaScript disabled every photo is visible.
- Typing an exact MLS number in the search box lands on the detail page.
- The sample banner and robots meta are present; the canonical link has no slug-dependent variation (one canonical URL per listing).
- Screenshots, 1440 px and 390 px: a house with photos, a lot, an address-withheld listing.

**Checkpoint for the owner:** after L4 the search can be seen at `https://localhost:7102/`. Nothing is online until D1 is built and the runbook is followed.

---

## D1. Deploy readiness

Purpose: make the L4 application safe to run on the production host (monsterasp IIS in-process, behind Cloudflare proxied, SSL mode Full (strict), database reachable only from the host) showing **sample data, unlaunched**, and keep it safe across every later redeploy. This slice does not deploy and adds no package. It is the search service's counterpart of the brokerage repository's D1, which was built and proven on the same host; copy that slice's helpers (list in architecture 1.2) from `BeautifulDayRealty/src/BeautifulDay.Web/Common` at commit `342e38c`, each with a comment naming its origin, and adapt them as written here. Decisions and reasons: `DESIGN_DECISIONS.md`, "Hosting" and "Early deploy". Hosting facts: `DEPLOYMENT_RUNBOOK.md`. If a fact there contradicts what you observe, stop and ask.

The slice can be built before the owner has created the monsterasp site and database. Identifiers that are not known yet stay out of tracked files (never as `REPLACE` text in `appsettings*.json`); the runbook says where each goes once known.

### D1.1 Production start-up

- Development: `Migrate()`, seed (unchanged).
- Any other environment: never `Migrate()`. Run the startup checks; then the same seed; then start. The background sync then loads the sample listings into the production database by itself (LS 5.3).
- `appsettings.Production.json` (tracked, no secrets): logging at Warning; `AllowedHosts` `*`; `Tenancy:PlatformHosts` `[]`; `Admin:Hosts` `["search-admin.beautifuldayrealty.com"]`; `Seed:TenantDomains:beautifulday` `["search.beautifuldayrealty.com"]`; `Indexing:LaunchApproved` `false`; `ForwardedHeaders:KnownNetworks` = the 22 Cloudflare ranges copied from the brokerage repository's `appsettings.Production.json` (read from cloudflare.com on 2026-12-08; no new download), `KnownProxies` `[]`; `DataProtection:KeyPath` `App_Data/keys`; `Media:Path` `App_Data/media`.

### D1.2 Proxy trust, HTTPS, HSTS, headers

- `TrustedProxies`, `ClientAddress` and the forwarded-headers set-up exactly as the brokerage originals: `XForwardedProto` only, `ForwardLimit` 1, `KnownIPNetworks` (not the obsolete `KnownNetworks`), framework defaults cleared, used only when the list is not empty.
- HTTPS redirection (308, port 443) and HSTS (30 days, no `includeSubDomains`, no preload) outside Development, behind `Security:HttpsRedirect` and `Security:Hsts`.
- Three static response headers on every response: `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `X-Frame-Options: DENY`. The Content-Security-Policy and the further headers arrived with L16.
- Middleware order (the indexing header is registered early so redirects carry it, and decided when the response starts, by which time the tenant is known or known to be absent): forwarded headers → indexing header → HTTPS redirection → HSTS → static response headers → exception handler and status pages → tenant resolution (which contains the admin-path and host rules of LS 2.2) → antiforgery → endpoints.

### D1.3 Data protection, paths, startup checks, health, diagnostics

- Data protection persisted to `DataProtection:KeyPath` when set, application name `ListingSearch.Web`, no encryption at rest. `SitePaths` resolves both folders (absolute or relative to the content root).
- `StartupChecks`, outside Development, before the app accepts requests; collects every failure, logs one Critical entry, throws `InvalidOperationException` beginning `Startup checks failed:` with one line per failure; never contains a connection string, password or token. Checks:
  1. `ConnectionStrings:Default` is present, does not contain `REPLACE`, does not name `(localdb)`.
  2. `Admin:Hosts` has at least one entry; every entry of `Admin:Hosts`, `Tenancy:PlatformHosts` and `Seed:TenantDomains:*` is a bare lower-case DNS host name (no scheme, port, path or space); no host appears in both `Tenancy:PlatformHosts` and `Seed:TenantDomains:*`.
  3. `Tenancy:AllowAccountQuery` is not true and `Tenancy:DefaultAccountKey` is blank (development-only switches must be off).
  4. `DataProtection:KeyPath` and `Media:Path` are set, resolve to two different folders, neither inside the web root; each is created if missing and passes a write probe.
  5. Every `ForwardedHeaders` entry parses.
  6. The database answers and has no pending migration; otherwise the message lists the pending names and says to import `schema.sql`.
  A blank `Internal:JobToken` is a warning, not a failure. A `Sources:{code}:AccessToken` shorter than 20 characters is a warning naming the source code only.
- `/healthz`: 200 `Healthy` or 503, database check.
- `GET /internal/diag` (token rule of architecture section 3; plain text; `Cache-Control: no-store`). Lines, with these exact labels: `environment: …`, `scheme: https`, `host: …`, `host kind: tenant|platform|admin|unknown` (several may be listed), `tenant: {key}|none`, `canonical origin: …`, `remote: … `, `remote trusted: yes|no`, `X-Forwarded-Proto: …|absent`, `X-Forwarded-For: …|absent`, `CF-Connecting-IP: …|absent`, `client address: …`, `launch approved: true|false`, `indexable: yes|no`, `key folder: … (writable|not writable)`, `media folder: … (writable|not writable)`, `migrations applied: N`, `pending: N`, then one line per source: `source {code}: listings N, last success {UTC time|never}, last error {yes|no}`. No other configuration value.

### D1.4 Indexing policy

`IndexingPolicy` completed per LS 8.1 (four conditions), the `X-Robots-Tag` middleware, the layout's robots meta driven by it, and `GET /robots.txt` (answers on every host, the admin-only host included). `IsSample` makes a tenant non-indexable even with the switch on.

### D1.5 Schema script and publish

- `scripts/make-schema.ps1`: copied from the brokerage repository, paths changed; writes `.local/schema.sql`, idempotent, UTF-8 without BOM.
- `src/ListingSearch.Web/Properties/PublishProfiles/ListingSearch-WebDeploy.pubxml`: the brokerage profile's settings (`MSDeploy`, `WMSVC`, Release, `ExcludeApp_Data` true, `SkipExtraFilesOnServer` true, `EnableMSDeployBackup` true, `EnableMsDeployAppOffline` true, framework-dependent, `_SavePWD` false). `MSDeployServiceURL`, `DeployIisAppPath` and `UserName` hold the token `SITE_ID_NOT_SET` until the owner supplies the site id; the password is never saved.
- `DEPLOYMENT_RUNBOOK.md`: replace the skeleton's "(D1 fills in)" notes with what was built; keep every **(verify)** that could not be checked from the repository.

### Tests

`ProductionSearchFactory` per architecture section 6.

### Acceptance

Start-up and seeding

- Production factory on an empty, migrated database: `GET https://search.beautifuldayrealty.com/` is 200, shows the Beautiful Day Realty header with the logo, and (after the test triggers a sync) lists sample listings with the sample banner. `/search`, a listing detail, `/theme.css`, the logo's `/media/…` URL and a sample SVG are 200.
- The production database has one tenant (`beautifulday`), one primary domain row, one source, no `demo` tenant.
- Production start against a database with a pending migration, and against one that does not answer: the host fails to start; the message begins `Startup checks failed:`, names the pending migration, and contains no part of the connection string.
- For each of checks 1 to 5, a Production factory with that one fault fails to start and the message names the faulty key; with two faults both are listed. A key or media folder that does not exist is created.
- Running the seed twice changes nothing; an edited tenant value survives a restart.
- With `DataProtection:KeyPath` set, a second host started on the same folder can read an antiforgery token issued by the first.

Hosts

- Production, host `search.beautifuldayrealty.com`: `/admin` and `/account/login` are 404; `?account=demo` is ignored.
- Production, host `search-admin.beautifuldayrealty.com`: `/`, `/search` and `/listing/SAMPLE-000001` are plain 404 (`Not found`, no `<html>`); `/healthz` is 200; `/robots.txt` is `Disallow: /`.
- Production, an unknown host and the bare IP address: plain 404.
- Production with `Tenancy:PlatformHosts` = `["site000000.siteasp.net"]`: `https://site000000.siteasp.net/?account=beautifulday` is 200 with canonical links on `https://search.beautifuldayrealty.com`; `/` with no key is the platform page; nothing is redirected by host name.
- Production with `Admin:Hosts` = `["search.beautifuldayrealty.com"]` (path mode): the tenant site still serves `/`, and `/admin` is no longer blocked by the host rule (it is an ordinary 404 until L10).

Proxy, HTTPS, HSTS, headers

- `TrustedProxies`: `104.16.0.1`, its IPv4-mapped IPv6 form and `2606:4700::1` are trusted with the Production settings; `8.8.8.8`, `127.0.0.1` and `::1` are not.
- `ClientAddress`: trusted remote + valid header → header address; untrusted remote + header → remote; trusted remote + missing, malformed or multi-valued header → remote; `X-Forwarded-For` alone never changes the result.
- Plain-HTTP request from an untrusted address: 308 to the same URL on `https`, no port. From a trusted address with `X-Forwarded-Proto: https`: 200. From an untrusted address with that header: still 308. HTTPS from a trusted address with `X-Forwarded-Proto: http`: 308 once.
- HTTPS responses carry `Strict-Transport-Security: max-age=2592000` with no `includeSubDomains`, and the three static headers. With both `Security` switches false neither the redirect nor HSTS occurs.

Indexing

- Production, switch absent or false: `/`, `/search`, a detail page, a 404, `/theme.css`, a sample SVG and `/healthz` carry `X-Robots-Tag: noindex, nofollow`; each page has exactly one robots meta; `/robots.txt` is exactly `User-agent: *` and `Disallow: /`.
- Production, `Indexing:LaunchApproved=true`, tenant on the sample source: still not indexable (header, meta and robots unchanged).
- Production, switch true, a test tenant whose only source is not sample, on its primary host: no `X-Robots-Tag`, no robots meta on `/search`, `robots.txt` lists the five disallowed prefixes. The same tenant on a secondary domain, on a platform host and on the admin host: not indexable.
- Development with the switch true: not indexable.

Diagnostics, hygiene, publish

- `/internal/diag`: 404 with no header, a wrong header, or a token shorter than 32 characters; 200 `text/plain` with the right header, containing `scheme:`, `tenant: beautifulday`, `client address:`, `pending: 0` and the `source sample-houma:` line, and not containing the connection string, the token, `Password` or `User Id`.
- Guard tests extended: no tracked settings file contains a non-empty `AccessToken`; `appsettings.Production.json` contains no `REPLACE`, no `Password` and no `AllowAccountQuery`.
- `dotnet publish -c Release -o .local/publish-d1` (no profile, nothing uploaded): the output has `appsettings.Production.json`, `web.config`, `wwwroot/sample/` with 24 files, `wwwroot/fonts/` with the two fonts, the seed logo, no `appsettings.Local.json`, no `App_Data` folder.
- `scripts\make-schema.ps1` output names every migration and contains no `INSERT` into a table other than `__EFMigrationsHistory`.
- Zero warnings; all earlier tests pass. The report lists anything that contradicts the runbook and confirms no secret was written to any tracked file or to the report.

Out of scope: Identity and admin pages, CSP, rate limiting, sitemap, any deploy, any change in the brokerage repository.

**After D1 (owner):** create the site and database, follow `DEPLOYMENT_RUNBOOK.md`, approve the deploy. When `https://search.beautifuldayrealty.com` answers, the brokerage repository's S8 (Search links) can be built and its gate G8 is met. The **Back to …** link on the search side needs L6.

---

## L6. Back to site

Scope: `ReturnLink` ported into `ListingSearch.Contract` with Storefront's tests; return cookie and the **Back to …** bar above the header (LS section 3); the header's parent-site link gives way to it when a return link is active. (Branding moved to B1.)

Acceptance:

- `ReturnLink` unit tests: https only; rejects http, credentials, IPs, localhost/.local/.internal, control characters, over-long input; output rebuilt from the parsed URI.
- Allowlist: empty accepts any; listed host accepts itself and subdomains only. Seeded `beautifulday` accepts `https://www.beautifuldayrealty.com/buy` and refuses `https://example.com/`.
- The link persists across pages in the session, is replaced by a newer valid value, survives an invalid one, and never appears for a cookie issued under another tenant.
- No code path redirects to the return URL.
- Canonical links and Open Graph URLs never contain `returnUrl`.
- End to end with the brokerage site run locally (or the deployed pair): brokerage page → search → **Back to Beautiful Day Realty** returns to the page left.

## L5. Compliance profile

Scope: the remaining compliance fields on `ListingSource` (LS section 8, `SoldDisplayMonths` included); `ComplianceFooter`, `ListingAttribution` components wired into results cards and detail; last-updated timestamp; staleness rule (off when `MaxDataAgeHours` is null); `DisplayableStatuses` and `MaxResultsPerSearch` enforcement; seeded sample disclaimer.

Acceptance:

- Changing each attribution setting changes card and detail output accordingly (component tests).
- Disclaimer tokens are substituted; the last-updated time is `LastSuccessfulSyncUtc` in Central time.
- With data older than `MaxDataAgeHours`, results and detail show the unavailable notice and no listings; with it null they never do.
- A status not in `DisplayableStatuses` cannot be reached by query or by direct detail URL.
- A test enumerates listing-rendering pages and asserts the compliance components appear.

## L7. Advanced filters + presets

Scope: remaining filters (`subdivision`, `parish`, sqft, lot, year, `stories`, `garage`, `features`, `open`, `days`, `reduced`, `ours`), **More filters** panel (a `<details>` element; no script), `SearchPreset` and `/homes/{slug}`, presets on the search home, the header's **Communities** item, own-listings-first ordering gated by the compliance flag; seed set `beautifulday-presets-1` (city presets for the sample communities).

Acceptance:

- Integration test per new filter.
- `/homes/bayou-cane` equals its canonical query; extra parameters refine it; unknown slug is 404; presets are tenant-scoped.
- `ours=1` returns only listings whose `ListOfficeMlsId` is in the tenant's `OfficeMlsIds`.
- Deleting a seeded preset and restarting does not bring it back.

## L8. Inquiry and leads

Design: `L8_L16_INQUIRY_HARDENING_DESIGN.md`. Supersedes the earlier plan (own SMTP, outbox and inbox on the search site): a listing inquiry becomes a lead in the Beautiful Day Realty inbox (BDR slice S16), delivered server to server (D-1). Wire format: `LEAD_INTAKE_CONTRACT.md`.

Scope: `Lead` table (migration `Leads`), `LeadGuard` and `LeadFormToken` (owned copies from the brokerage site), `InquiryValidator`, `LeadDelivery` settings, `HttpLeadSender` and `LogLeadSender`, `LeadDrainer` and worker (signal on save, every 60 seconds, backoff 1 minute to 24 hours, eight attempts), `POST /internal/run/leads`, `leads {tenant}` lines in `/internal/diag`; `InquiryForm` on the listing page ("Ask about this property"), `/inquiry/sent`; rate limit of 5 inquiry posts per client address per 10 minutes; 64 KB body cap; friendly 400 on a failed antiforgery check. Forms exist only while the tenant has an https `Leads:{tenant}:IntakeUrl` and a `Leads:{tenant}:Token` of at least 32 characters (D-2 to D-6 in `DESIGN_DECISIONS.md`).

Acceptance:

- A valid inquiry is saved first (tenant, snapshot taken from the server's own listing model, canonical URL, consent line), then delivered with the token header; a 503, 404 or timeout retries with backoff; a 400 gives up at once; the lead is never lost.
- Honeypot, too-fast and bad-token posts look like success, are saved with a spam reason and delivered flagged.
- A withheld address is never in the lead. The form says the request goes to the brokerage, not the listing brokerage, and never pushes the listing attribution down (ROAM IDX 18.2.12, 18.3.4, 18.3.16).
- Tenant A's lead is invisible to tenant B's queries and is never delivered with B's settings. With no URL or token there is no form and a direct POST is 404.

## L9. Map search

Precondition: the owner approves downloading Leaflet and Leaflet.markercluster (exact versions and file list named in the slice report before the download), and Q5 (tile provider) is answered.

Scope: vendored Leaflet + clustering under `wwwroot/lib`, `Map:*` config, `view=map` split layout, `/api/pins`, `bbox` handling with URL updates, single-pin map on detail (replacing the L4 link).

Acceptance:

- `/api/pins` honours the full query contract and tenant resolution, returns at most 500 pins, excludes address-withheld and coordinate-less listings, and is rate limited.
- Panning updates `bbox` in the URL; reloading that URL restores the same view and list.
- With JavaScript disabled the page still shows the result list.

## L10. Admin: platform

Scope: Identity with roles `PlatformAdmin` / `TenantAdmin` (tenant claim), bootstrap admin, sign-in pages under `/account`, the admin-only host's `/` → `/admin` redirect, authorization handlers; platform pages (static SSR forms) for tenants (CRUD, status, domains with primary selection, source subscriptions, tenant admin users) and sources (settings, compliance profile editor, **Sync now**, run history with request counts, staleness alert). Admin uses its own plain stylesheet (`admin.css`), platform colours, no tenant theme.

Acceptance:

- A tenant admin cannot open platform pages or another tenant's data by URL or id tampering (authorization tests).
- Creating a tenant with a domain and a source subscription makes its site resolve without a restart.
- Suspending a tenant yields 503 within the cache window.
- Editing a compliance field changes public output.
- Works in both admin host modes: dedicated host (`search-admin…`) and path mode (admin host equal to a tenant host).
- Sign-in survives a redeploy (key ring persisted); five wrong passwords lock the account for 15 minutes.

## L11. Admin: tenant

Scope: dashboard and setup checklist, branding editor (the LS 9 columns, font-pair picker, contrast feedback, logo upload into the media store), site details (contact, license, parent site, return-link websites, mortgage defaults, own-office ids, extra disclaimer, accounts toggle), presets editor (paste-a-URL and filter picker, city suggestions), leads inbox with CSV export, Draft preview.

Acceptance:

- Every setting takes effect publicly without a restart; `/theme.css` gets a new `v`.
- Low-contrast or malformed colours are refused with a reason; nothing unvalidated reaches CSS.
- Uploads: jpg, png, webp only, by magic bytes; 4 MB cap; stored under `Media:Path` with a random name.
- Pasting a public search URL into the preset editor stores its canonical query without `account`, `returnUrl`, `page`.
- Leads list shows only the signed-in tenant's leads.

## L12. Links for your website

Scope: `SearchLinks` in `ListingSearch.Contract` (search home, results, presets and listing links; platform-host `account` form; return URL), the admin page per LS section 11, CSV download, HTML snippets, `docs/ATTACH_SEARCH_TO_WEBSITE.md` (owner-facing, modelled on Storefront's attach guide).

Acceptance:

- `SearchLinks` unit tests, including every remaining contract vector: custom domain vs platform host with `account`; correct `?`/`&` joining; return URL percent-encoding; invalid site address yields the validation message, not a link.
- Links use the tenant's primary domain.
- A site address outside the allowlist shows the warning; links still copy.
- The listing finder returns a working detail link for an MLS number or address fragment within the tenant's sources only.
- CSV columns are `Type, Name, Slug, Url, Notes`; every URL in it returns 200 on the tenant site.
- The static HTML search-form snippet, saved as a local file, submits to the tenant's `/search` and shows filtered results.

## L13. Mortgage estimate + share

Scope: calculator ES module driven by tenant defaults and "rate as of" label; share controls (copy, mailto, Web Share); canonical share URL.

Acceptance:

- Calculator math matches a unit-tested reference implementation for several cases, including zero interest and zero down payment.
- Blank tenant rate hides the estimator.
- Shared links contain no `returnUrl` and keep `account` only when required.

## L14. Consumer accounts: favorites and saved searches

Scope: `Consumer`, `SignInToken`, `Favorite`, `SavedSearch`; `Consumer` cookie scheme; sign-in by emailed link; heart toggle; save-search; `/my/*` pages; registration lead (configurable); all hidden when `AccountsEnabled` is false.

Acceptance:

- Tokens are single-use, stored hashed, expire in 20 minutes; request rate limits enforced.
- The same email under two tenants creates two unrelated consumers; a cookie from one tenant is signed-out on the other.
- With accounts disabled, no heart, save, or `/my` route is reachable.
- A favorite whose listing was removed shows as "no longer available".

## L15. Saved-search email alerts (optional; confirm with owner first)

Scope: daily/weekly job (timer + `/internal/run/alerts`), new and price-changed matches since `LastAlertUtc`, email with compliance footer and one-click unsubscribe.

Acceptance:

- An alert contains only listings displayable for that tenant; no email when there are no matches; unsubscribe works without sign-in; no alerts for sample sources unless explicitly enabled.

## L16. Hardening and SEO

Design: `L8_L16_INQUIRY_HARDENING_DESIGN.md` section 4. `Tenant.IndexingApproved` is deferred to L10 (D-7), and tenant and source lookup caching too (D-8; only the city list, 60 seconds, and the sitemap, 15 minutes, are cached here).

Scope: Content-Security-Policy on every response (`default-src 'self'`; images from `self` plus each source's `MediaHosts`, or `https:` when a source lists none; `Security:CspMode` enforce, report or off), `Permissions-Policy`, `Cross-Origin-Opener-Policy`, `no-transform` on HTML, `Security:HstsDays`; GET rate limits for `/search` (60 a minute), `/listing/*` (120) and `/sitemap.xml` (10); per-tenant `sitemap.xml` and the `Sitemap:` line and `Disallow: /inquiry/` in `robots.txt`, only while indexable; `noindex, follow` on filtered search pages, not-found, gone and thank-you pages; titles and descriptions; JSON-LD on the listing page; 410 for a listing the tenant once had; first-photo priority and preconnect; leak sweep and `IgnoreQueryFilters` grep tests.

Acceptance:

- Every public page passes with the CSP enforced (no inline script or style; browser console clean, including the gallery and remote listing photos); the production header is exact.
- A sample tenant has no sitemap and stays non-indexable; a real, launched tenant on its primary host is indexable and its sitemap lists only displayable listings on the canonical origin.
- The 61st search page in a minute is a 429; assets are never limited.

## L17. Spark RESO Web API provider (ROAM MLS)

**Blocked** until all three hold: the ROAM IDX data plan is approved and the key issued; FBS confirms the key has the replication role (LS Q2a); the owner has ROAM's IDX rules in hand (LS Q3 checklist). Design: LS section 5.5. Needs L2 and L5; needs L10 for the admin switch-over (without L10 the switch-over is a seed set written for the purpose; ask first). The switch-over without admin is built as slice L10-S (below).

Step 1, probe (may be released early by the owner, with the public demo token placed in user-secrets by the owner; nothing is committed from it):

- A development-only console command or test-explicit harness that, with `Sources:roam:AccessToken` from user-secrets, fetches `$metadata`, one page of `Property` with the section 5.5 request, one page of the key stream and one page of `OpenHouse`, and writes them under `.local/` (git-ignored).
- The slice report answers every **(confirm)** in LS 5.5: next-link form, `Media` expansion and its fields, resized photo variants, open-house field names and time zone, masked-value form, whether office and agent names arrive on `Property`, the photo host names. A contradiction with LS 5.5 stops the slice for a design update.

Step 2, provider:

- `ResoWebApiProvider`, `ResoVendorProfile` (`Spark`), named `HttpClient`, bearer header, request budget and spacing, retry and backoff, `MaxRequestsPerDay`, the `$select` constant, the status filter, mapping to `ListingRecord`, masked values, open houses, `SyncRun.Requests`; seeded source `roam` (disabled); `ListingMedia.ThumbUrl` only if step 1 found variants.
- Hand-scrubbed fixtures (fictional data, real shapes, no token) and a fake `HttpMessageHandler`.

Acceptance:

- Against the fixtures: paging by next link until exhausted; a two-ended time window on every incremental request; no `$orderby`; the `$select` list equals the constant and contains none of the forbidden fields of LS 5.1; media and open-house mapping; masked values become null; a listing with a masked price is skipped and counted; removal detection through the key stream.
- 429 with `Retry-After` is honoured; three failures fail the pass and leave the cursor; the daily request cap stops a pass cleanly.
- The token never appears in a log line, an exception message, `SyncRun.Error` or `/internal/diag` (test with a recognisable fake token).
- No test makes a network call (the handler fails any unexpected request).
- Switching the tenant from `sample-houma` to `roam` requires no change outside the provider, configuration and the source's compliance profile; after the switch no sample banner renders and indexing is still closed.
- Guard test: no fixture file contains `Bearer `, `access_token` or an `Authorization` header, and no tracked settings file has a non-empty `AccessToken`.

Out of scope: the native Spark API, OAuth sign-in flows, saved-search or contact syncing with Flexmls, sold-data (VOW) features.

## L10-S. Feed switch-over (sample data to the ROAM MLS feed)

Design: `L10_SWITCHOVER_DESIGN.md`. The "switch-over without admin" that L17 allows, built as a small configuration-driven switch (`Cutover:Tenant`, `Cutover:Source`, `Cutover:MinListings`) so it can wait for the first load and be reversed. No schema change.

**Scope.** `SourceCutover` applied on every sync cycle; first load in-process; 30-minute stale lock and 15-minute retry after a failed pass; per-source `MediaHosts` allowlist and `ExcludePropertyTypes` (ingest rules; roam excludes nothing, rentals are kept); default search shows for-sale listings only and `type=rental` shows rentals with a monthly price; diagnostics lines for enabled, running, errors and cutover; `wake.yml`; `make-server-settings.ps1`, `watch-cutover.ps1`; schema check in `publish-prod.ps1`.

**Acceptance.** The tests of design section 7 pass offline (`SourceCutoverTests`, `ProductionCutoverTests`, `SourceRuleTests`, `SyncRetryTests`, `RentalTests`, guards); with no token nothing visible changes; with the token the tenant switches after the first successful pass; pointing `Cutover:Source` back at `sample-houma` reverses it. When L10 lands it removes the `Cutover` section and this mechanism.

## L10-A. Listing area (parish filter) for the ROAM feed

Design: `L10A_LISTING_AREA_DESIGN.md` (search service half, section 2; the BDR admin page is section 4). Builds on L10-S.

**Scope.** `ListingSource.CountyOrParishFilter` and `SyncedCountyOrParishFilter` (migration `SourceAreaFilter`); `AreaFilter`; a `CountyOrParish eq` clause joined to the status filter in changed-listing and key requests (`ResoVendorProfile.FiltersByCounty`); an ingest guard that drops records outside the area; a changed area makes the next pass a full load of the new area, deletes stored listings outside it and forces a reconcile; `GET/POST /internal/sources/{code}/area` behind `Internal:SettingsToken` (or the job token); seeded default of four parishes (`roam-area-1`); diagnostics `area` text; startup warning; `make-server-settings.ps1` adds the settings key and writes `bdr-search-settings.json`.

**Acceptance.** `AreaFilterTests`, the new `ResoProviderTests`, `ResoSyncTests`, `SyncTests`, `InternalEndpointTests`, `SeederTests`, `DiagnosticsTests` and `GuardTests` cases pass offline; 0 build warnings.

## L10-R. Own-office rentals and rent display (search service half)

Design: `L10R_OWN_RENTALS_DESIGN.md` (section 2). Builds on L10-A; the BDR half is S15.

**Scope.** Migration `TenantOfficeAndLeaseFrequency` (`Tenant.OfficeMlsIds`, `Listing.LeaseAmountFrequency`); `OfficeIds`; `ours=1` filters on the tenant's recorded office IDs and is ignored while none are recorded; rentals wording on the search page; `GET/POST /internal/tenants/{key}/offices` (settings or job token); `Sources:{code}:LeaseFrequencyField` read by the Spark provider; `ListingText.DisplayPrice`; the sync updates a record whose lease frequency changed; seed set `roam-refetch-1`; a lease-frequency diagnostics line.

**Acceptance.** `OfficeIdsTests`, `OursTests`, `ListingTextTests`, `RentDisplayTests`, `OfficeEndpointTests` and the new `ResoProviderTests`, `ResoSyncTests`, `SeederTests`, `DiagnosticsTests` cases pass offline; 0 build warnings.

## B2. Search follows the brokerage's Appearance choice

Design: `B2_S17_APPEARANCE_SYNC_DESIGN.md` (Search section). The brokerage half is S17. Contract: `APPEARANCE_SYNC_CONTRACT.md`.

**Scope.** Migration `TenantThemeKey` (`Tenant.ThemeKey`); `TenantThemes` catalogue (Beautiful Day Realty: `signature`); font pair `playfair-dm-sans`; vendored logos and icons under `wwwroot/brand/beautifulday/signature/`; `TenantLogo` carries a source path; `ThemeCss.For` and the shape tokens; `GET`/`POST /internal/tenants/{key}/appearance`; the diagnostics line `appearance {tenant}: {theme}`.

**Acceptance.** `AppearanceEndpointTests`, `TenantThemeTests`; `ThemeTests`, `LayoutTests`, `BrandSeedTests` and `StylesheetTests` unchanged. With no look chosen (or `classic`) every page and `/theme.css` is byte-identical to before.
