# Build slices: RealEstateMLS (listing search service)

Ordered vertical slices for the implementer (Sonnet), built **one at a time**. The design is in `ARCHITECTURE.md`, `LISTING_SEARCH_DESIGN.md` (LS) and `SEARCH_URL_CONTRACT.md` (the versioned public link contract). If a slice needs a decision those docs do not make, stop and ask the architect; do not design in the build pass.

The Beautiful Day Realty brokerage website is a separate repository (`BeautifulDayRealty`) with its own slices. Nothing here depends on it, and nothing here may reference its code.

## Rules for every slice

- Done means: solution builds with zero warnings, all tests pass, any schema change has an EF migration, development startup migrates and seeds cleanly on an empty LocalDB, and the acceptance criteria below are demonstrated (test or manual check noted in the slice report).
- Stay inside the slice. No speculative features, no extra packages beyond those named in the architecture.
- No hardcoded phone numbers, hours, rates, license numbers or MLS wording in code or Razor. Blank data hides its element.
- Public pages are static SSR; admin pages are InteractiveServer on the admin host.
- The public URL contract is frozen once `L3` ships. Any change to paths, parameter names, canonical form or a test vector is a contract change: update `SEARCH_URL_CONTRACT.md` (version rules in its section 1) in the same slice, and tell the architect.
- Reference source for ported code (read-only): `C:\Users\rdouglas\source\repos\Storefront.Design` (`ReturnLink.cs`, `WebsiteLinks.cs`, `Branding.cs`, `Tenancy.cs`).
- End each slice with a short report: what was built, how each criterion was verified, anything deferred.

## Order

`S0` → `L1`–`L7` (search MVP with sample data; a brokerage site can link in from here) → `L8`–`L16` → `L17` only when a real feed is licensed.

---

## S0. Repository scaffold

Scope: in `C:\Users\rdouglas\source\repos\RealEstateMLS`: `git init` with remote `https://github.com/randycdouglas/RealEstateMLS`, `.gitignore`, `RealEstateMLS.slnx`, `Directory.Build.props`, `src/ListingSearch.Contract` (empty class library with `ContractVersion`), `src/ListingSearch.Web` (Blazor Web App with a placeholder home page), `tests/ListingSearch.Contract.Tests`, `tests/ListingSearch.Tests` per architecture section 1, `/healthz`, user-secrets id, LocalDB connection string, launch profile on port 7102. Precondition: the brokerage docs and `assets/brand` have been moved out to the `BeautifulDayRealty` folder (the list is in that repo's architecture, section 8); only `ARCHITECTURE.md`, `LISTING_SEARCH_DESIGN.md`, `SEARCH_URL_CONTRACT.md` and `BUILD_SLICES.md` remain in `docs/`.

Acceptance:
- `dotnet build` and `dotnet test` succeed from the repo root.
- The app starts and serves `/` and `/healthz`.
- An architecture test fails if `ListingSearch.Contract` references EF Core, ASP.NET Core or `ListingSearch.Web`.
- No brokerage-site file remains in the repository.
## Slices

### L1. Tenancy core

Scope: `SearchDbContext`, `Tenant`, `TenantDomain`, tenancy options, resolver + middleware (LS section 2.2), `TenantUrls` helper, 404 and 503 responses, platform page at `/` on platform hosts, seed tenant `beautifulday` (Active) and a second `demo` tenant, minimal tenant-branded layout showing the tenant name.

Acceptance (integration tests):
- Custom-domain host resolves its tenant and ignores `?account=`.
- Platform host + `?account=key` resolves; platform host with no key serves the platform page at `/` and 404 elsewhere.
- A `TenantDomain` row naming a platform host is ignored.
- Draft, Suspended (503 + `Retry-After`) and Closed/unknown (404) behave per the design.
- When resolved by query, every rendered internal link carries `account=key`.

### L2. Listing schema, provider abstraction, sample sync

Scope: `ListingSource`, `TenantSource`, `Listing`, `ListingMedia`, `OpenHouse`, `SyncRun`; `IListingProvider` and DTOs; `ListingSyncService` (incremental + reconcile + lock, LS 5.3); `SampleListingProvider` (LS 5.4) and the placeholder-photo generator script; seed source `sample-houma` subscribed by both seed tenants; background timer and `POST /internal/run/sync` with token.

Acceptance:
- First sync on an empty database loads about 300 listings with media and open houses; a second sync changes only the nudged listings and advances the cursor (asserted via `SyncRun` counts).
- Reconcile marks a dropped key `Removed`; a key stream returning under half the known keys removes nothing.
- Two concurrent sync calls for one source: one runs, one exits.
- Every sample listing has a `SAMPLE-` number, a fictional office name, and coordinates inside its community's bounding box (unit test over the generator).
- Upsert mapping unit tests cover derived columns (`TypeBucket`, `PriceReduced`, `AddressSlug`).

### L3. Search results + sample marking

Scope: `SearchQuery` in `ListingSearch.Contract` (parse, clamp, canonicalize, serialize; `SEARCH_URL_CONTRACT.md`), with the contract's section 7 test vectors as data-driven tests; `ListingSearchService` with the core filters (`q`, `city`, `zip`, price, beds, baths, `type`, `status`), sorts, paging; `/` search home and `/search` with filter bar, list and grid views, cards, pager; `SampleBanner` and `noindex` driven by `IsSample`.

Acceptance:
- `SearchQuery` round-trip, clamping, inverted-range and unknown-parameter unit tests; every contract vector that does not need `SearchLinks` passes.
- On completion the contract document's status line is changed from draft to frozen at version 1.
- Each core filter and each sort has an integration test against seeded data; paging totals are correct; page size is 24.
- Changing any filter produces a URL that reproduces the same results when opened fresh.
- The sample banner and `noindex` are on every listing-bearing page.
- A tenant not subscribed to a source sees none of its listings.

### L4. Listing detail

Scope: `/listing/{listingId}/{slug?}`: gallery JS module with no-JS fallback, facts, remarks, details sections, open houses, single-pin map placeholder (static link until L9), back-to-results, Open Graph tags; MLS-number shortcut from `q`.

Acceptance:
- Detail resolves by MLS number within the tenant's sources only; other tenants' sources and `Removed` listings are 404 with a link to search.
- `InternetAddressDisplayYN = false` shows "Address withheld" and no address slug; `InternetEntireListingDisplayYN = false` is 404 and absent from results.
- Gallery is keyboard-operable; images have alt text.
- Typing an exact MLS number in the search box lands on the detail page.

### L5. Compliance profile

Scope: compliance fields on `ListingSource` (LS section 8); `ComplianceFooter`, `ListingAttribution` components wired into results cards and detail; last-updated timestamp; staleness rule; `DisplayableStatuses` and `MaxResultsPerSearch` enforcement; seeded sample disclaimer.

Acceptance:
- Changing each attribution setting changes card and detail output accordingly (component tests).
- Disclaimer tokens are substituted; the last-updated time is `LastSuccessfulSyncUtc` in Central time.
- With data older than `MaxDataAgeHours`, results and detail show the unavailable notice and no listings.
- A status not in `DisplayableStatuses` cannot be reached by query or by direct detail URL.
- A test enumerates listing-rendering pages and asserts the compliance components appear.

### L6. Branding + Back to site

Scope: tenant branding fields and palette CSS, logo, header/footer with brokerage contact and license text; `ReturnLink` ported into `ListingSearch.Contract` with Storefront's tests; `BrandColor`/`BrandPalette` ported into `ListingSearch.Web/Common` with Storefront's tests; return cookie and **Back to …** link (LS section 3); parent-site link fallback. Values come from seed data until L10.

Acceptance:
- `ReturnLink` unit tests: https only; rejects http, credentials, IPs, localhost/.local/.internal, control characters, over-long input; output rebuilt from the parsed URI.
- Allowlist: empty accepts any; listed host accepts itself and subdomains only.
- The link persists across pages in the session, is replaced by a newer valid value, survives an invalid one, and never appears for a cookie issued under another tenant.
- No code path redirects to the return URL.
- Two seed tenants render visibly different palettes; a stored low-contrast color falls back safely.

### L7. Advanced filters + presets

Scope: remaining filters (`subdivision`, `parish`, sqft, lot, year, `stories`, `garage`, `features`, `open`, `days`, `reduced`, `ours`), **More filters** panel, `SearchPreset` and `/homes/{slug}`, presets on the search home, own-listings-first ordering gated by the compliance flag; seed city presets for the sample communities.

Acceptance:
- Integration test per new filter.
- `/homes/bayou-cane` equals its canonical query; extra parameters refine it; unknown slug is 404; presets are tenant-scoped.
- `ours=1` returns only listings whose `ListOfficeMlsId` is in the tenant's `OfficeMlsIds`.

### L8. Inquiry and leads

Scope: `LeadGuard`, `IEmailSender` with SMTP (MailKit) and log senders in `ListingSearch.Web/Common`; `Lead`, `OutboxEmail`, outbox service; "Ask about this property" and "Request a tour" on detail, contact form on search home; protection and rate limits per architecture; notification email with listing snapshot and compliance-safe content.

Acceptance:
- A valid inquiry stores a lead with tenant, listing snapshot and originating URL, and queues mail to that tenant's `LeadNotifyEmails` only.
- Honeypot or too-fast posts get the thank-you page, are stored as `Spam`, and send no email; the sixth post from one IP within 10 minutes gets 429; with the mail sender failing, the lead is still saved and the outbox row retries.
- A lead created on tenant A is invisible to tenant B's queries (leak test).

### L9. Map search

Scope: vendored Leaflet + clustering, `Map:*` config, CSP allowance for the tile host, `view=map` split layout, `/api/pins`, `bbox` handling with URL updates, single-pin map on detail.

Acceptance:
- `/api/pins` honours the full query contract and tenant resolution, returns at most 500 pins, excludes address-withheld and coordinate-less listings, and is rate limited.
- Panning updates `bbox` in the URL; reloading that URL restores the same view and list.
- With JavaScript disabled the page still shows the result list.

### L10. Admin: platform

Scope: Identity with roles `PlatformAdmin` / `TenantAdmin` (tenant claim), bootstrap admin, admin-host restriction, authorization handlers; platform pages for tenants (CRUD, status, domains, source subscriptions, tenant admin users) and sources (settings, compliance profile editor, **Sync now**, run history, staleness alert).

Acceptance:
- A tenant admin cannot open platform pages or another tenant's data by URL or id tampering (authorization tests).
- Creating a tenant with a domain and a source subscription makes its site resolve without a restart.
- Suspending a tenant yields 503 within the cache window.
- Editing a compliance field changes public output.

### L11. Admin: tenant

Scope: dashboard and setup checklist, branding editor with contrast feedback and logo upload, site details (contact, license, parent site, return-link websites, mortgage defaults, own-office ids, extra disclaimer, accounts toggle), presets editor (paste-a-URL and filter picker, city suggestions), leads inbox with CSV export, Draft preview.

Acceptance:
- Every setting takes effect publicly without a restart.
- Low-contrast or malformed colors are refused with a reason; nothing unvalidated reaches CSS.
- Pasting a public search URL into the preset editor stores its canonical query without `account`, `returnUrl`, `page`.
- Leads list shows only the signed-in tenant's leads.

### L12. Links for your website

Scope: `SearchLinks` in `ListingSearch.Contract` (search home, results, presets and listing links; platform-host `account` form; return URL), the admin page per LS section 11, CSV download, HTML snippets, `docs/ATTACH_SEARCH_TO_WEBSITE.md` (owner-facing, modelled on Storefront's attach guide).

Acceptance:
- `SearchLinks` unit tests, including every remaining contract vector: custom domain vs platform host with `account`; correct `?`/`&` joining; return URL percent-encoding; invalid site address yields the validation message, not a link.
- A site address outside the allowlist shows the warning; links still copy.
- The listing finder returns a working detail link for an MLS number or address fragment within the tenant's sources only.
- CSV columns are `Type, Name, Slug, Url, Notes`; every URL in it returns 200 on the tenant site.
- The static HTML search-form snippet, saved as a local file, submits to the tenant's `/search` and shows filtered results.

### L13. Mortgage estimate + share

Scope: calculator JS module driven by tenant defaults and "rate as of" label; share controls (copy, mailto, Web Share); canonical share URL.

Acceptance:
- Calculator math matches a unit-tested reference implementation for several cases, including zero interest and zero down payment.
- Blank tenant rate hides the estimator.
- Shared links contain no `returnUrl` and keep `account` only when required.

### L14. Consumer accounts: favorites and saved searches

Scope: `Consumer`, `SignInToken`, `Favorite`, `SavedSearch`; `Consumer` cookie scheme; sign-in by emailed link; heart toggle; save-search; `/my/*` pages; registration lead (configurable); all hidden when `AccountsEnabled` is false.

Acceptance:
- Tokens are single-use, stored hashed, expire in 20 minutes; request rate limits enforced.
- The same email under two tenants creates two unrelated consumers; a cookie from one tenant is signed-out on the other.
- With accounts disabled, no heart, save, or `/my` route is reachable.
- A favorite whose listing was removed shows as "no longer available".

### L15. Saved-search email alerts (optional; confirm with owner first)

Scope: daily/weekly job (timer + `/internal/run/alerts`), new and price-changed matches since `LastAlertUtc`, email with compliance footer and one-click unsubscribe.

Acceptance:
- An alert contains only listings displayable for that tenant; no email when there are no matches; unsubscribe works without sign-in; no alerts for sample sources unless explicitly enabled.

### L16. Hardening, SEO, deploy

Scope: security headers and CSP, rate limits (LS section 12), per-tenant `robots.txt` and `sitemap.xml` (presets and displayable listings; none for sample sources), full tenant leak-sweep test over all public and admin routes, `IgnoreQueryFilters` grep test, `web.config`, `scripts/publish-search.ps1`, `docs/DEPLOY_SEARCH.md` including the custom-subdomain DNS steps.

Acceptance:
- Leak sweep and grep tests pass.
- Sample tenants are disallowed in robots and carry `noindex`.
- Publish output runs under IIS; a tenant custom hostname resolves end to end behind Cloudflare in a staging check.

### L17. RESO Web API provider (blocked until a feed is licensed; needs a design addendum for the specific MLS and vendor)

Scope: `ResoWebApiProvider`, `ResoVendorProfile`, credentials from configuration, retry/backoff, field mapping to `ListingRecord`, media mode per vendor rules, a recorded-response test suite.

Acceptance:
- Against recorded OData responses: paging via next links, cursor advance, media and open-house mapping, removal detection.
- Switching a source from `Sample` to `ResoWebApi` requires no change outside the provider, configuration and the source's compliance profile.
