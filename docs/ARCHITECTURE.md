# RealEstateMLS architecture (listing search service)

This repository, `github.com/randycdouglas/RealEstateMLS`, holds **one** application: `ListingSearch.Web`, a standalone, multi-tenant, hosted IDX-style listing search. Any brokerage website attaches to it by plain links. Beautiful Day Realty is tenant number one, with no special treatment in code: everything that makes its search site look and behave like its own is tenant data.

The Beautiful Day Realty marketing website is a **separate application in a separate repository**, `github.com/randycdouglas/BeautifulDayRealty`, with its own solution, database, docs and deployment. The two share no code, no database and no build. They meet only at the public URL contract in `SEARCH_URL_CONTRACT.md`.

Revised 2026-12-08 (second revision) for the first production host, the early deploy and the ROAM/Spark feed. `DESIGN_DECISIONS.md` lists what changed and why.

Docs in this repository:

| Document | Owns |
| --- | --- |
| `ARCHITECTURE.md` (this file) | Stack, repository layout, conventions, hosting, configuration, testing |
| `LISTING_SEARCH_DESIGN.md` (LS) | Tenancy, data model, sync, search behaviour, compliance, branding, admin |
| `SEARCH_URL_CONTRACT.md` | The versioned public link contract; the canonical copy lives here |
| `BUILD_SLICES.md` | Build order and acceptance criteria |
| `DESIGN_DECISIONS.md` | Decisions taken after the first design, with reasons and rejected options; the list of things that need the owner |
| `DEPLOYMENT_RUNBOOK.md` | How the service is put on the production host. Completed by slice D1 |

Working agreement: design comes from Fable (these docs), implementation from Sonnet, one slice at a time from `BUILD_SLICES.md`. A slice that needs a design decision not written here stops and asks; it does not invent one.

## 1. Decision: two repositories, two solutions, no shared library

```text
C:\Users\rdouglas\source\repos\
  RealEstateMLS\                   this repo (listing search service)
    RealEstateMLS.slnx
    Directory.Build.props          net10.0, Nullable, ImplicitUsings, TreatWarningsAsErrors
    global.json                    SDK 10.0.100, rollForward latestFeature
    docs\                          the six documents listed above
    scripts\                       make-schema.ps1 (D1); make-sample-photos.ps1 (L2)
    .local\                        git-ignored scratch output (schema.sql, local publish folders)
    src\
      ListingSearch.Contract\      class library; pure; no EF, no ASP.NET hosting
      ListingSearch.Web\           Blazor Web App, own DbContext, own migrations
    tests\
      ListingSearch.Contract.Tests\
      ListingSearch.Tests\
  BeautifulDayRealty\              sibling folder, the other repo (brokerage site)
```

Why two repositories (this supersedes the earlier one-solution design with a `RealEstate.Shared` library):

- The search service is a product for many brokerages; the brokerage site is one client's website. Separate repositories give each its own history, issues, access control, release cadence and deployment, and mean the search service can be sold, moved or opened to other developers without carrying a client's site with it.
- Run-time independence was already the rule (separate databases, hosts, cookies, Identity stores). Source independence now matches it.
- The cost is a handful of small helpers existing twice. That is accepted deliberately; see section 1.2.

### 1.1 `ListingSearch.Contract`

A small class library that is the executable form of `SEARCH_URL_CONTRACT.md`. It references nothing but the base class library.

| Type | Origin | Purpose |
| --- | --- | --- |
| `SearchQuery` | new | The typed public query contract: parse from a query string, clamp, canonicalize, serialize |
| `SearchLinks` | Storefront `WebsiteLinks.cs`, adapted | Build search-service URLs from a base origin, optional `account` key, a `SearchQuery`, and an optional return URL. Used by the admin "Links for your website" page |
| `ReturnLink` | Storefront `ReturnLink.cs`, copied | Parse and validate `?returnUrl=` (https only, DNS host, no credentials, no local/IP hosts, rebuilt from the parsed `Uri`), allowlist check with subdomain match |
| `ContractVersion` | new | The constant `"1"`, matching the contract document |

`ListingSearch.Contract.Tests` runs the test vectors from `SEARCH_URL_CONTRACT.md` section 7 as data-driven tests. A change that alters any vector's output is a contract change and follows the versioning rules in that document.

### 1.2 Code that also exists in the brokerage repository (owned copies, no shared package)

| Piece | In this repo | In `BeautifulDayRealty` | Kept in step by |
| --- | --- | --- | --- |
| Search URL building | `ListingSearch.Contract` (`SearchQuery` full parse and serialize; `SearchLinks`) | Its own small link builder written against the contract document (it builds links, and canonicalizes a pasted search link; it does nothing else) | The **contract document and its test vectors**, implemented as tests in both repos. Not by sharing source |
| `ReturnLink` | `ListingSearch.Contract` | Not needed (only the search service validates return URLs) | n/a |
| `BrandColor` / `BrandPalette` | `ListingSearch.Web/Common` (tenant colours, slice B1) | Removed there (its tokens are fixed) | n/a |
| `LeadGuard`, `LeadFormToken` (honeypot, timing, signed form token) | `ListingSearch.Web/Common/Leads` | Its own copy (tenant and listing in the token instead of a form slug) | Nothing |
| Lead delivery: `LeadDrainer` (the outbox pattern, applied to leads), `HttpLeadSender`, `LogLeadSender`. No mail code on the search site (D-1) | `ListingSearch.Web/Common/Leads` | The inbox and `/internal/leads/listing` intake (S16) | The **lead intake contract** `LEAD_INTAKE_CONTRACT.md` and its fixture, tested in both repos |
| `Slug` | `ListingSearch.Web/Common` | Its own copy | Nothing |
| Deploy helpers: `TrustedProxies`, `ClientAddress`, `StartupChecks`, `SitePaths`, `DatabaseHealthCheck`, the `/internal/diag` endpoint, `scripts/make-schema.ps1`, the Web Deploy profile | `ListingSearch.Web/Common` and `scripts` (slice D1), adapted for tenancy | The originals (`src/BeautifulDay.Web/Common`), proven on the same host | Nothing. Copied once from brokerage commit `342e38c`, each file with a comment naming its origin |
| Scale tokens and base element rules of the stylesheet | `wwwroot/css/search.css` (slice B1) | `wwwroot/css/site.css` | Nothing. The brokerage look reaches a tenant site as **tenant data** (colours, font pair, logo), never as shared CSS; see LS section 9 |

Rules:

- **No shared NuGet package, git submodule, or cross-repo project reference.** Each helper is under 200 lines; a private feed or submodule would cost more than the duplication and would couple two release schedules that should be free.
- The **only** cross-repo obligation is the URL contract. Everything else may diverge.
- When a helper is first written in one repo and later needed in the other, it is copied once with a comment naming its origin, then owned locally.
- Reference source for ported code (read-only): `C:\Users\rdouglas\source\repos\Storefront.Design` (`ReturnLink.cs`, `WebsiteLinks.cs`, `Branding.cs`, `Tenancy.cs`) and `C:\Users\rdouglas\source\repos\BeautifulDayRealty` (the deploy helpers above, the stylesheet, the logo and font files). Nothing in either folder is ever modified by work on this repository.

## 2. Stack and rendering model

- .NET 10, Blazor Web App template, EF Core 10, SQL Server (LocalDB in development), ASP.NET Core Identity (from L10). Listing inquiries are delivered to the brokerage site over HTTPS (L8), so there is no mail library here. xUnit, `Microsoft.AspNetCore.Mvc.Testing` and AngleSharp for tests. No other package without an architect decision.
- **The whole application is static server-side rendered Razor components, admin included** (changed 2026-12-08, decision A-1). No interactive render mode, no SignalR circuit, and `blazor.web.js` is not referenced anywhere. Reasons: crawlable HTML, every page state is a shareable URL (the whole point of a link-out search), no circuit memory per visitor on shared hosting, nothing depends on WebSockets passing through Cloudflare and IIS, and the sibling brokerage site runs its admin this way on the same host.
  - Search and filter forms are `<form method="get">`. Lead forms and admin forms are POST with antiforgery (`[SupplyParameterFromForm]`), Post/Redirect/Get.
  - Small client behaviours (photo gallery, mortgage calculator, map, copy-link, favorite toggle, admin conveniences such as a colour preview) are vendored ES modules in `wwwroot/js`, loaded per page with `<script type="module" src>`. No inline script, no inline style, no CDN, no npm build step. Every page works without JavaScript.
- Because pages are static SSR, the tenant is resolved per HTTP request by middleware and read from `HttpContext.Items`. Admin pages derive their tenant from the signed-in user's claims, never from a URL.

## 3. Conventions

- **Data access:** `IDbContextFactory<T>`; a short-lived context per operation. `AsNoTracking` for reads.
- **Schema:** Development calls `Migrate()` at startup. No other environment ever does. Production schema comes only from `scripts/make-schema.ps1` (`dotnet ef migrations script --idempotent`, UTF-8 without BOM), imported by hand in the hosting panel before the build that needs it is published. A production database that is behind stops the start (startup checks).
- **Seeding runs at startup in every environment**, insert-missing-only (LS section 2.4). It never updates or deletes a row. Seeded rows an administrator may later delete are guarded by a `SeedSet` marker so they do not come back. Listings are never seeded: they arrive through the sync pipeline, sample data included.
- **Unconfirmed facts are data, not code.** Phone, hours, license numbers, mortgage rates, MLS names and disclaimers are stored rows edited in admin. A blank value hides its UI element. No placeholder numbers are ever rendered.
- **Hosts.** `AllowedHosts` is `*`; the tenant resolver is the host filter and answers an unknown host with a plain 404. Three kinds of host exist (LS section 2.2): tenant hosts (`TenantDomain` rows), platform hosts (`Tenancy:PlatformHosts`), admin hosts (`Admin:Hosts`). `/admin` and `/account` answer only on admin hosts; elsewhere they are 404.
- **Canonical origin is per tenant**: `https://` + the tenant's primary `TenantDomain` host. There is no site-wide canonical setting. A tenant without a domain is canonical on the first platform host with `account=key`.
- **Identity (from L10):** cookie auth, lockout on, no public registration. First admin is created at startup from `Admin:Email` / `Admin:Password` when no admin exists. Passwords, keys and feed tokens never live in the repository.
- **Secrets** live in user-secrets in development and in an untracked `appsettings.Local.json` beside the binaries in production (loaded last, excluded from publish, git-ignored). Guard tests fail the build when a tracked `appsettings*.json` contains `Password=`, `User Id=`, `databaseasp.net`, a non-empty `AccessToken`, or `REPLACE`.
- **Media:** files under `Media:Path` (default `App_Data/media`, outside the web root, never part of a publish) with random names, a `Media` row each, served by `/media/{name}` with long cache headers. From B1 the store holds seeded tenant logos; uploads (images only: jpg, png, webp; magic-byte check; 4 MB cap) arrive with L11.
- **Data protection keys** persist to `DataProtection:KeyPath` (default `App_Data/keys` in Production), application name `ListingSearch.Web`, no encryption at rest.
- **Proxy trust:** nothing is trusted by default. From addresses in `ForwardedHeaders:KnownNetworks` / `KnownProxies` only (Cloudflare's published ranges in Production): `X-Forwarded-Proto` sets the scheme and `CF-Connecting-IP` gives the client address. `X-Forwarded-For` and `X-Forwarded-Host` are never read. The `Host` header is passed through by Cloudflare and is what tenant resolution reads.
- **HTTPS:** redirect (308, port 443) and HSTS (30 days, no `includeSubDomains`, no preload) outside Development, each with a switch (`Security:HttpsRedirect`, `Security:Hsts`) so a redirect loop can be stopped from the server's `appsettings.Local.json` without a redeploy.
- **Startup checks:** outside Development the app validates configuration, folders and database before serving and refuses to start with one message that begins `Startup checks failed:` and lists every failure, with no secret in it.
- **Indexing is closed by default** (LS section 8.1): a response is indexable only in Production, with `Indexing:LaunchApproved` true, on a tenant's primary host, for a tenant with no sample source. Everything else carries `X-Robots-Tag: noindex, nofollow`, a `noindex` meta and a `robots.txt` of `Disallow: /`.
- **Public form protection (from L8):** antiforgery, `LeadGuard`, and the ASP.NET rate limiter partitioned by `ClientAddress`. Cloudflare Turnstile is a later option, not a v1 dependency.
- **Leads (from L8):** an inquiry is saved first (`Lead` table), then delivered to the brokerage site by a background worker with retry (1 minute to 24 hours, eight attempts); a delivery failure never loses a lead. No email is sent from the search site (D-1).
- **Security headers:** D1 sends `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin` and `X-Frame-Options: DENY` (link-out, never framed). L16 adds the CSP: self only, plus the configured map tile host and each source's configured media hosts in `img-src`. Nothing built before L16 may need an inline script or inline style.
- **Hosting:** one monsterasp.net site (IIS, in-process, the `web.config` the SDK generates), one SQL Server database reachable only from the hosted site, Cloudflare in front (proxied, SSL mode Full (strict)). `/healthz` checks the database. `GET /internal/diag` (token-protected) reports what the host really does.
- **Background work on IIS:** the app pool can idle. Timed jobs run in a `BackgroundService` and also behind token-protected `POST /internal/run/{job}` endpoints (header `X-Internal-Token` equal to `Internal:JobToken`, at least 32 characters, fixed-time comparison; otherwise the ordinary 404), so an external scheduler can wake the app and trigger them.
- **Deployment:** no slice deploys. Putting a build online is a runbook step the owner approves each time. Deployed is not launched: see indexing above.
- **Time:** UTC in the database; displayed in `America/Chicago`.
- **Accessibility:** WCAG 2.2 AA; contrast enforced for tenant colours by `BrandPalette`; labelled inputs; keyboard-usable gallery and map list fallback; 48 px touch targets.

## 4. Configuration keys

| Key | Meaning | Development | Production (`appsettings.Production.json` unless marked secret) |
| --- | --- | --- | --- |
| `ConnectionStrings:Default` | Database | LocalDB database `ListingSearch` | **secret**: server `appsettings.Local.json` only |
| `Tenancy:PlatformHosts` | Hosts that serve any active tenant through `?account=key`; `/` with no key is the platform page | `["localhost"]` | `[]` until the site exists, then the site's `siteNNNNNN.siteasp.net` test address (runbook 1.2) |
| `Tenancy:AllowAccountQuery`, `Tenancy:DefaultAccountKey` | Development only: allow `?account=` on any host, and a default tenant when absent | `true`, `beautifulday` | absent |
| `Admin:Hosts` | Hosts that serve `/admin` and `/account` | `["localhost"]` | `["search-admin.beautifuldayrealty.com"]` (decision H-2) |
| `Admin:Email`, `Admin:Password` | First admin bootstrap (L10) | user-secrets | **secret**; removed after first sign-in |
| `Seed:DemoTenant` | Seed the second tenant `demo` | `true` | absent (false) |
| `Seed:TenantDomains:{key}` | Host names given to a seeded tenant; the first is primary | absent | `beautifulday`: `["search.beautifuldayrealty.com"]` |
| `Indexing:LaunchApproved` | Global launch switch (LS 8.1) | absent | `false` |
| `ForwardedHeaders:KnownNetworks`, `ForwardedHeaders:KnownProxies` | Trusted proxies | empty | Cloudflare's ranges; empty |
| `Security:HttpsRedirect`, `Security:Hsts` | Switches, default `true` | not used | default |
| `DataProtection:KeyPath`, `Media:Path` | Folders, absolute or relative to the content root | unset; `App_Data/media` | `App_Data/keys`; `App_Data/media` |
| `Internal:JobToken` | Token for `/internal/*` | user-secrets | **secret** |
| `Internal:SettingsToken` | Token for the listing-area endpoints `/internal/sources/{code}/area` (L10-A) and the tenant endpoints `/internal/tenants/{key}/offices` (L10-R) and `/internal/tenants/{key}/appearance` (B2; `APPEARANCE_SYNC_CONTRACT.md`); at least 32 characters; the job token is accepted too | user-secrets | **secret** (generated by `make-server-settings.ps1`) |
| `Platform:Name` | Product name on the platform page, in admin and in the "Powered by" line. Blank hides the line | blank | blank until named |
| `Map:TileUrl`, `Map:Attribution` | Map tile source (L9; LS 7.3) | OpenStreetMap | open question Q5 |
| `Sources:{code}:*` | Per listing source: `Vendor`, `BaseUrl`, `AccessToken` (**secret**), `PageSize`, `MaxRequestsPerDay`, `MediaHosts` (LS 5.5). Never stored in the database | absent | set when the feed is licensed |
| `Cutover:Tenant`, `Cutover:Source`, `Cutover:MinListings` | The feed switch-over (L10-S): tenant key and the source code it should be subscribed to (both blank: off), and the stored listings a non-sample target needs before the swap | absent (`MinListings` 1) | `beautifulday`, `roam`, 500 |
| `Sources:{code}:LeaseFrequencyField` | The feed field that says how a rental price is quoted (L10-R); blank turns it off; a bad name is refused naming the key | `roam`: `Lease_sp_Details_co_Lease_sp_Amount_sp_Frequency` | blank it in the server file to roll back |
| `Sources:{code}:MediaHosts`, `Sources:{code}:ExcludePropertyTypes` | Exact host names a photo URL may use (empty: any https host); `PropertyType` values not stored | absent | `roam`: the two Spark photo hosts; no excluded types |
| `Seed:TenantContact:{key}:Phone`, `:Email` | Footer contact for a seeded tenant; fills blank columns once | absent | `beautifulday`: the brokerage office phone and email |
| `Leads:{tenant}:IntakeUrl`, `Leads:{tenant}:Token`, `Leads:{tenant}:PrivacyUrl` | Where a tenant's listing inquiries go (L8): an absolute https intake address, the shared token (**secret**, 32 characters or more, `X-Internal-Token`) and the optional privacy page. Inquiry forms exist only while the first two are valid. In Development the URL `log` selects a logging sender | absent | `beautifulday`: `https://www.beautifuldayrealty.com/internal/leads/listing`; the token only in the server file |
| `Leads:RateLimit:Permits`, `:WindowMinutes`, `Leads:Worker:Enabled` | Inquiry posts per client address (5 per 10 minutes) and the delivery worker switch | 5, 10, true | same |
| `Security:CspMode`, `Security:HstsDays` | `enforce` (default), `report` or `off` for the Content-Security-Policy; the HSTS lifetime in days (1 to 730) | `enforce`, 30 | `enforce`; 365 at launch |
| `RateLimit:SearchPerMinute`, `:ListingPerMinute`, `:SitemapPerMinute` | GET limits per client address (L16) | 60, 120, 10 | same |

## 5. Environments and domains

| | Development | Production |
| --- | --- | --- |
| First tenant's search site | `https://localhost:7102/` (default account `beautifulday`; `?account=demo` for the second tenant) | **`https://search.beautifuldayrealty.com`**, a `TenantDomain` row of tenant `beautifulday`. Its own monsterasp site (one of the owner's free subdomain slots), behind Cloudflare, proxied, Full (strict) |
| Admin (from L10) | `https://localhost:7102/admin` | `https://search-admin.beautifuldayrealty.com/admin`, a second binding on the **same** monsterasp site. Fallback when the panel refuses a second binding on a subdomain site: `https://search.beautifuldayrealty.com/admin`, by configuration only (decision H-2) |
| Platform host | `localhost` | None public yet (there is no neutral platform domain). The site's `siteNNNNNN.siteasp.net` address is listed as a platform host so a deploy can be checked without Cloudflare: `https://siteNNNNNN.siteasp.net/?account=beautifulday` |
| Database | LocalDB `ListingSearch` | A second monsterasp MSSQL database (`db86xxx`), local access only, separate from the brokerage site's |
| The brokerage site that links in (other repo) | `https://localhost:7101` | `https://www.beautifuldayrealty.com` |

When a neutral platform domain exists it is added to `Tenancy:PlatformHosts` and `Admin:Hosts`; nothing else changes. Tenants on other domains are `TenantDomain` rows plus a binding and a DNS record per host (LS open question Q4).

To try the two applications together locally, run each from its own folder; the brokerage site's `SearchBaseUrl` setting is `https://localhost:7102` and its `SearchAccountKey` is `beautifulday`. Neither needs the other to build, test or start.

## 6. Testing

- Unit tests for everything pure: `ReturnLink`, `SearchQuery`, `SearchLinks` (including the contract vectors), `BrandPalette`, `LeadGuard`, sync upsert logic, compliance rendering decisions, `TrustedProxies`, `ClientAddress`, `IndexingPolicy`.
- Integration tests with `WebApplicationFactory` against a throwaway LocalDB database per test class: tenant resolution, tenant leak sweep, search filters, lead capture, admin authorization. `SearchFactory` runs as Development. From D1 a `ProductionSearchFactory` runs as Production (database migrated by the test before the host starts, key and media folders in a temporary directory, a known `Internal:JobToken`, base address `https://search.beautifuldayrealty.com`). TestServer has no remote address, so the test project (not the app) supplies one through a startup filter driven by a test-only header.
- HTML assertions use AngleSharp, not string matching.
- An architecture test asserts that `ListingSearch.Contract` references no EF Core, ASP.NET Core or `ListingSearch.Web` assembly.
- Guard tests over the source tree: no `Migrate` call outside the Development branch; no secrets in tracked settings; no `blazor.web.js`, inline `<script>` body, `<style>` element or `style=` attribute in any `.razor` file; no `IgnoreQueryFilters()` in service code.
- No test calls a real feed. The Spark provider is tested against recorded, scrubbed responses (L17).

## 7. Non-goals (v1)

iframe or JavaScript embeds; VOW (registration-gated sold data); agent-to-agent MLS functions; AVM/home valuation; online payments or booking; tenant billing; multi-language; native apps; anything that belongs on a tenant's own marketing website.
