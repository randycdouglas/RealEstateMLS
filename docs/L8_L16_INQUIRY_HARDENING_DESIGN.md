# L8 (Inquiry and leads) and L16 (Hardening and SEO): design

Design by Fable, 2026-12-10. Two build passes: BeautifulDayRealty first (small), then RealEstateMLS (L8, then L16).

## 0. Decisions
| # | Decision |
|---|---|
| D-1 | A listing inquiry on the search site becomes a lead in the existing BDR inbox: search posts server-to-server to a token-protected BDR intake endpoint. No MailKit/SMTP/inbox on search. Supersedes option (b) in BUILD_SLICES L8, ARCHITECTURE 1.2/2/3/4/6, LS 7.6 (written before BDR S6); the search pass updates those docs. |
| D-2 | Search saves the inquiry locally first, then delivers with retry (queue table). A failure never loses a lead. |
| D-3 | New dedicated secret: search `Leads:beautifulday:Token`, BDR `Leads:IntakeToken` (same value). Header `X-Internal-Token`, ≥ 32 chars, fixed-time compare. |
| D-4 | Route to the office only (BDR LeadNotifyEmails); AgentId null; no Agent mail row. |
| D-5 | Spam verdicts (honeypot, fast, token) are delivered flagged; BDR stores as Spam, no mail (owner can rescue). |
| D-6 | One form on the listing detail page with question/showing choice. No contact form on search home. |
| D-7 | `Tenant.IndexingApproved` deferred to L10. |
| D-8 | Tenant/source lookup caching deferred to L10; L16 caches only city list and sitemap. |

IDX (ROAM_IDX_RULES.md): form says the request goes to Beautiful Day Realty, not the listing brokerage (18.3.16); form never replaces/pushes down ListingAttribution (18.2.12/18.3.4); nothing about the seller (18.3.13); lead carries only a minimal snapshot (MLS number, address if displayable, price text, status, URL); withheld address never sent.

## 1. Wire contract (both repos)
Canonical: `RealEstateMLS/docs/LEAD_INTAKE_CONTRACT.md` (new); verbatim copy `BeautifulDayRealty/docs/contracts/LEAD_INTAKE_CONTRACT.md`. Both repos commit the same sample payload fixture `lead-intake-v1.json` and test against it.

`POST {IntakeUrl}`, `application/json`, header `X-Internal-Token`, body ≤ 16 KB:
```json
{
  "version": 1,
  "submissionId": "0f8fad5b-d9cb-469f-a165-70867728950e",
  "createdUtc": "2026-12-10T18:22:05Z",
  "tenant": "beautifulday",
  "request": "question",
  "name": "Jane Example",
  "email": "jane@example.com",
  "phone": "985 555 0100",
  "preferredTime": "",
  "message": "Is the roof new?",
  "consentText": "…the line the visitor saw…",
  "spamReason": "",
  "listing": {
    "mlsNumber": "2024001",
    "address": "106 Oak St, Houma, LA 70360",
    "price": "$106,000",
    "status": "Active",
    "rental": false,
    "url": "https://search.beautifuldayrealty.com/listing/2024001"
  }
}
```
`request`: question|showing. `spamReason`: blank|honeypot|fast|token. `listing.address` blank when withheld.

| Answer | Meaning | Sender does |
|---|---|---|
| 200 `{ "id": 123, "duplicate": false }` | Stored (or already stored for this submissionId) | Mark delivered |
| 400 `{ "error": "…" }` | Payload refused | Give up now, record error |
| 404 | Token wrong or not configured | Retry with backoff |
| 5xx / 503 / timeout | Not ready | Retry with backoff |

## 2. BeautifulDayRealty (build and deploy first; no migration; inert until `Leads:IntakeToken` set)
1. `Data/Entities.cs`: add `Listing` to `LeadKind`.
2. `Common/LeadForms.cs`: fifth spec `new(LeadKind.Listing, "listing", "", "lead-listing", [...], "")`. Core: Name (required), Email, Phone, Message ("Message", 4000). Non-core in order: Request ("Request"), ListingAddress ("Property address", 300), ListingNumber ("MLS number", 40), ListingPrice ("Price", 40), ListingStatus ("Status", 24), ListingUrl ("Listing page", 500), PreferredTime ("Preferred day and time", 200). Add `public bool Public => Path.Length > 0;` and `LeadForms.PublicSpecs`. `ForSlug` searches public specs only (`/thanks/listing` stays 404). `Specs` stays all (inbox Type filter gains "Listing inquiry"). `KindLabel(Listing)` = "Listing inquiry".
3. New `Common/LeadIntake.cs`: `MapLeadIntake()` maps `POST /internal/leads/listing`.
   - Token `Leads:IntakeToken` ≥ 32, fixed-time compare vs `SiteEndpoints.InternalTokenHeader`; else 404. `Cache-Control: no-store`.
   - `LeadSchema.IsReadyAsync` false → 503.
   - Read body with 16 KB cap (loop like SearchOfficeClient.ReadLimitedAsync); `JsonDocument`. Not object or version != 1 → 400.
   - Build dictionary keyed by spec field ids through `LeadValidator.NormalizeValue`, cut to max length. Request → "Question about the property" / "Showing request"; other → 400.
   - ListingUrl kept only when absolute https, no user info, host equals host of `Settings.SearchBaseUrl` (or `Search:ApiBaseUrl` when blank); else stored blank.
   - `LeadValidator.Validate(spec, values, snap)`; first message → 400. Skip validation when spamReason not blank.
   - submissionId must parse as Guid (else 400). Existing lead with it → 200 `{id, duplicate: true}`.
   - `LeadFactory.Build(spec, values, agent: null, meta, status, spamReason)`: Status Spam when spamReason is a known value, else New. meta: submission id, ReferrerHost = listing URL host, blank UTM, payload consentText, current `snap.Settings.PrivacyVersion`. `lead.SourcePath = "search: /listing/" + mlsNumber` (200). `lead.Interest = LeadInterest.Buy` unless rental (then None).
   - `LeadMail.Plan(lead, null, snap, Mail.IsConfigured, now, includeAck: true)`, save, catch SQL 2601/2627 as duplicate, `Drainer.Signal()`, 200 `{id, duplicate:false}`. Log `Inquiry {Id} stored: Listing, {Status}`, no personal data.
4. `Program.cs`: `app.MapLeadIntake();` next to `MapOutboxJob()`. No antiforgery.
5. `Common/Email/LeadMail.cs`: Listing subject `New listing inquiry from {name}: {ListingAddress or "MLS " + ListingNumber}` (OneLine, 200).
6. `Components/Admin/LeadDetail.razor`: render "Listing page" as a link when https on the search host (same test as 3); add `LeadForms.ExtraEntriesWithIds` or overload.
7. `/internal/diag`: line `lead intake: configured|not configured`.
8. `scripts/make-server-settings.ps1`: if file has a Leads section, check `Leads:IntakeToken` ≥ 32.
9. Docs: copy contract; `docs/S16_LISTING_INQUIRY_INTAKE.md`; runbook "2.6 Listing inquiries from the search site" and smoke line.

Tests: theories enumerating `Enum.GetValues<LeadKind>()` (LeadIntegrationTests.cs:43, LeadUnitTests.cs:102, ThemeIntegrationTests.cs:201) become `LeadForms.PublicSpecs.Select(s => s.Kind)`. New `LeadIntakeTests.cs` on `MailOnLeadSiteFactory` + 40-char fake token: (1) no/wrong header or configured token < 32 → 404, nothing stored; (2) fixture → 200, Lead Kind Listing, Status New, AgentId null, SourcePath, Extra holds listing values, consent stored, Notify + Ack rows, after DrainAsync office mail has reply-to visitor and listing lines; (3) same submissionId twice → duplicate, one row; (4) honeypot → Spam, no outbox, "Not spam" then "Send notification" works; (5) missing name, no email/phone, bad version, > 16 KB, request other → 400 with error; (6) url on other host or http stored blank; on search host stored and rendered as link; (7) admin filter "Listing inquiry", CSV Details filled, `/thanks/listing` 404; (8) GatedSiteFactory → 503. Guard: no tracked appsettings has non-empty `Leads:IntakeToken`.

## 3. RealEstateMLS part 1: L8
### 3.1 Config
| Key | Where | Meaning |
|---|---|---|
| `Leads:{tenant}:IntakeUrl` | appsettings.Production.json: beautifulday = `https://www.beautifuldayrealty.com/internal/leads/listing` | Absolute https. Development only: `log` selects a logging sender. |
| `Leads:{tenant}:Token` | secret, server appsettings.Local.json | ≥ 32 |
| `Leads:{tenant}:PrivacyUrl` | Production: `https://www.beautifuldayrealty.com/privacy` | Optional consent link |
| `Leads:RateLimit:Permits`, `:WindowMinutes` | default 5, 10 | Inquiry posts per client address |
| `Leads:Worker:Enabled` | default true; tests false | |
Forms exist only when URL and token valid (`LeadDelivery.IsConfigured(tenantKey)`, read per request). Otherwise no form; POST 404. Startup warning (not failure) when URL set without valid token or not https.

### 3.2 Migration `Leads`
`Data/LeadEntities.cs`; `DbSet<Lead> Leads`; tenant-owned query filter `Scope.All || x.TenantId == Scope.TenantId`, FK cascade. Columns: Id, TenantId, SubmissionId (Guid, unique), CreatedUtc; Status (New|Spam, 8), SpamReason (20), Request (Question|Showing, 12); Name 200, Email 200, Phone 50, PreferredTime 200, Message max, ConsentText 1000; ListingId 40, ListingAddress 300, ListingPrice 40, ListingStatus 24, ListingUrl 500, IsRental, SourceCode 64; Attempts, NextAttemptUtc, DeliveredUtc?, FailedUtc?, LastError 500, RemoteId 40. Index (DeliveredUtc, FailedUtc, NextAttemptUtc). No IP column.

### 3.3 Code (`Common/Leads/`)
- `LeadGuard.cs`, `LeadFormToken.cs`: owned copies of BDR files with origin comment. Protector purpose `ListingSearch.InquiryForm.v1`; payload `tenantId|listingId|ticks|guid`; reject token for other tenant/listing (reason token). Min 3 s, max 2 h.
- `InquiryValidator.cs` (pure): trim, strip control chars, single-line fields lose line breaks. Name required ≤ 200; Email format; Phone ≥ 7 digits, only `0-9 + - ( ) . x` and space; at least one of email/phone; Message required for question, optional for showing, ≤ 4000; PreferredTime ≤ 200; Request one of two. Copy BDR wording.
- `LeadDelivery.cs`: settings reader; `ILeadSender` with `HttpLeadSender` (named client `lead-intake`, 30 s, AllowAutoRedirect false, UA `ListingSearch/1.0`, read ≤ 8 KB, never log token or URL query) and `LogLeadSender`. `LeadDrainer` + `LeadDeliveryWorker` ported from BDR `Outbox.cs`: signal on save and every 60 s; lease = compare-and-set on NextAttemptUtc; backoff 1m,5m,15m,1h,3h,6h,12h,24h; give up after 8 (FailedUtc, one LogCritical with lead id only); 400 gives up at once; unconfigured tenant skipped without counting. Uses `CreateUnscopedAsync`. Daily cleanup: delivered rows after 30 days, gave-up rows after 90.
- `InternalEndpoints.cs`: `POST /internal/run/leads` (job token; drains ≤ 50; `sent: n, failed: n, remaining: n`).
- `Diagnostics.cs`: `leads {tenant}: configured yes|no, waiting N, gave up N, last delivered {UTC|never}`.

### 3.4 Pages
- New `Components/Listings/InquiryForm.razor` modeled on BDR `LeadForm.razor` (static SSR, reads Request.Form, `@formname="inquiry"`, `<AntiforgeryToken />`, novalidate). Params: ListingDetailModel, tenant. Renders nothing when not configured. action = `Urls.Listing(id, slug) + "#inquiry"`. Fields: Name, Email, Phone, Request (radios "Ask a question" preselected / "Schedule a showing"), Preferred day and time (optional, hint), Message. Hidden `t`. Honeypot `reference_code` in `<div class="hp" aria-hidden="true">`, tabindex -1, autocomplete off. Labels, no placeholders, no `required`; error summary with links, inline messages, values kept; autocomplete name/email/tel. Heading `Ask {tenant.Name} about this property`. Line `Your request goes to {tenant.Name}.` plus ` It does not go to the listing brokerage.` unless own listing (add `IsOwnListing` to ListingDetailModel: ListOfficeMlsId in tenant.OfficeMlsIds). Consent under button, stored on lead: `{tenant.Name} uses the information you send to respond to your request.` + "Privacy Policy" link when PrivacyUrl set.
  Submit: (1) guard; spam → save Status Spam and redirect as success; (2) expired → new token, "This form was open for a long time. Please send it again."; (3) validate, errors 200 with summary and title prefixed "Error:"; (4) save via `CreateForTenantAsync` (snapshot from server model, never posted values; ListingUrl = `Urls.CanonicalListing(id)`; address blank when withheld); duplicate SubmissionId no-op; (5) `Drainer.Signal()`; (6) redirect `/inquiry/sent?listing={id}`. Failed save: "We could not send your request. Please try again.", values kept.
- `Listing.razor`: secondary button under price "Ask about this property" → `#inquiry` (only when form renders); `<InquiryForm>` in `<section id="inquiry">` after "About this home", before details. Not in unavailable state. ListingAttribution stays above the gallery.
- New `Components/Pages/InquirySent.razor` at `/inquiry/sent`: "Thank you", `{tenant.Name} has your request and will be in touch.`, link back to the listing when visible, "Search homes". Always noindex. No visitor value in any URL.
- `search.css`: `.hp` (off-screen, not display:none), `.error-summary`, `.field__hint`, `.choice`, `.form-consent`, section layout. No color literals.

### 3.5 Program.cs
Register LeadFormToken, LeadDelivery, ILeadSender, LeadDrainer, hosted worker, named client. `AddRateLimiter` global partitioned (as BDR): POST under `/listing/` partition `"inq:" + ClientAddress`, fixed window; OnRejected 429 text, `Retry-After: 600`, no-store. Order: UseStatusCodePagesWithReExecute → TenantMiddleware → 64 KB body cap for inquiry posts → UseRateLimiter → UseAntiforgery → BDR "failed antiforgery on a lead post becomes bare 400 re-executed as GET" middleware → endpoints. `NotFound.razor` reads `IStatusCodeReExecuteFeature.OriginalStatusCode`; for 400 shows "That form could not be sent. Go back, reload the page and try again." and keeps 400.

### 3.6 Script
`scripts/make-server-settings.ps1`: keep existing `Sources:roam:AccessToken` (≥ 20) when `-Prompt` not given; keep or generate 48-char `Leads:beautifulday:Token`; add `Leads = @{ IntakeToken = <same> }` to `bdr-search-settings.json`; print key names only.

### 3.7 Tests
SearchFactory.Settings and ProductionSearchFactory: `Leads:Worker:Enabled=false`, `Leads:RateLimit:Permits=1000`. `LeadFactories.cs`: clock, `RecordingIntakeHandler`, `PostInquiryAsync` helper (GET page, advance clock 5 s, post with antiforgery cookie).
- InquiryUnitTests: guard verdicts; token round trip/tamper/other listing/tenant; validator; payload equals shared fixture `Fixtures/lead-intake-v1.json`.
- InquiryTests: valid post 302 to `/inquiry/sent?listing=…`, one Lead with snapshot and canonical URL; drain posts to URL with token header and contract body, row delivered with RemoteId; honeypot/fast/bad token same redirect, Spam, delivered with spamReason; > 2 h asks again; invalid 200 summary; withheld address blank; no token → no form and POST 404; missing antiforgery → 400 friendly; markup checks; own-listing variant.
- InquiryDeliveryTests: 503 then 200 → Attempts 2 delivered; 400 gives up; eight failures give up; 404 retried; token never in logs/LastError/diag; `/internal/run/leads` token rules; cleanup by age.
- InquiryRateLimitTests (permits 5): sixth post 429; GETs unaffected.
- Leak: tenant A's lead invisible to tenant B scope; B's delivery never sends it.
- Guards: no tracked settings with non-empty `Leads:*:Token`; fixture holds no token.

## 4. RealEstateMLS part 2: L16
### 4.1 Headers and CSP
`SiteEndpoints.UseStaticResponseHeaders` → `UseSecurityHeaders` (same position). Every response:
- CSP `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' {hosts}; font-src 'self'; connect-src 'self'; form-action 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'`. `{hosts}` = `https://` + each distinct `Sources:*:MediaHosts` entry, validated bare host. A `Sources:{code}` with BaseUrl or Vendor and no MediaHosts adds `https:`. Pure `ContentSecurityPolicy.Build(IConfiguration, bool development)`; development adds `ws: wss:` to connect-src. Recompute on config change. Site has one same-origin module `wwwroot/js/gallery.js`.
- `Security:CspMode` = enforce (default) | report (Report-Only header) | off; settable in server appsettings.Local.json.
- Keep X-Content-Type-Options, Referrer-Policy, X-Frame-Options DENY. Add `Permissions-Policy: camera=(), geolocation=(), microphone=(), payment=(), usb=()` and `Cross-Origin-Opener-Policy: same-origin`.
- HTML responses: Cache-Control gains `no-transform` (`no-cache, no-transform` when absent).
- HSTS `Security:HstsDays` (default 30; startup check 1–730).
- Startup fails on a MediaHosts entry that is not a bare host.
- Flip `ProxyTests.cs:136` (currently asserts no CSP).
### 4.2 Rate limits
GET only, by ClientAddress: `/search` 60/min, `/listing/*` 120/min, `/sitemap.xml` 10/min; everything else unlimited. Keys `RateLimit:SearchPerMinute`, `RateLimit:ListingPerMinute`. **Both test factories default these to 100000.**
### 4.3 Indexing
New `RobotsMeta.razor` (NoIndex param) writes `<meta name="robots" content="noindex, follow">` via HeadContent only when `IndexingPolicy.IsIndexable` true. Used by NotFound, gone page, InquirySent, unavailable state (always) and Search when pure `SearchIndexing.IsIndexable(SearchQuery)` is false (indexable only with no filter other than ≤ 1 city and/or ≤ 1 type, default sort, page 1). Search canonical drops `view` only. robots.txt when indexable: existing five prefixes + `Disallow: /inquiry/` + `Sitemap: {canonical origin}/sitemap.xml`. Update IndexingTests.cs:156.
### 4.4 sitemap.xml
`Common/SiteMap.cs`, `GET /sitemap.xml` in SiteEndpoints. 404 unless `IndexingPolicy.IsIndexable(ctx)`. Entries on canonical origin: `/`, `/search`, `/search?type=rental` when tenant has rentals, one `/search?city=` per city (via `Urls.CanonicalSearch`), one `/listing/{ListingId}` per displayable listing with `<lastmod>` = ModificationTimestamp UTC date. Listings via `ListingVisibility.Visible(...)` over `GetDisplayableAsync()` projecting two columns. Cap 40,000 newest with warning. XmlWriter; memory cache per tenant 15 min (`AddMemoryCache`); `Cache-Control: public, max-age=3600`. `CitiesAsync` 60-second per-tenant cache.
### 4.5 Titles, descriptions, JSON-LD
Each page adds `<meta name="description">` via HeadContent. Home description `Search {N} homes for sale in {top three cities} and nearby with {tenant.Name}.` Search title/h1 `Homes for sale in {City}` / `Rentals in {City}` when exactly one city; ` · page {n}` from page 2; description `Browse {total} {homes for sale|rentals}{ in City} with {tenant.Name}.` Listing title `{TitleText} · {PriceText} · {tenant.Name}`; description existing `Description(l)`; `twitter:card` summary_large_image.
JSON-LD (last, cuttable): pure `ListingJsonLd.Build(model, canonicalUrl, tenantName)`, emitted by `JsonLd.razor` with MarkupString (as BDR `Components/Shared/JsonLd.razor`). RealEstateListing (url, name, datePosted, image); mainEntity Residence (address/geo only when not withheld, bedrooms, bathrooms, floor size); offers Offer (price, USD, offeredBy = listing office name). Escape `<` as `<`. Only fields shown on page.
### 4.6 Removed listings
`ListingDetailService.WasKnownAsync(listingId)`: row exists in tenant's sources but not visible → 410; unknown 404; other tenant's 404. Branded page "This listing is no longer available" / "It may have sold or been taken off the market." + "Search homes"; no listing data. Via NotFound.razor on OriginalStatusCode 410; verify by test first; if not re-executed, render inline in Listing.razor with 410.
### 4.7 Performance
Gallery first image `fetchpriority="high"`, rest `decoding="async"`. ListingCard `Eager` param; first two cards eager. `<link rel="preconnect">` to first photo host on listing/results pages with remote photos. No compression middleware, no output caching. robots.txt stays uncached.
### 4.8 Tests
SecurityHeaderTests (exact CSP on /, listing, 404, 308, /healthz, /theme.css; no MediaHosts → https:; bad host fails startup; report/off; no-transform HTML only; HSTS). CspPageTests (all img/script/link same-origin or allowed; no inline style/handlers; no script without src except ld+json). SitemapTests (404 unlaunched/sample/admin/platform/secondary; launched 200 application/xml with visible listing and lastmod, excluding removed/opted-out/non-displayable/other tenant; robots Sitemap line and /inquiry/). SeoTests (SearchIndexing truth table; robots meta count; canonical drops view; titles/descriptions; JSON-LD). GoneTests. RateLimitTests (61st /search 429; assets unlimited). LeakSweepTests (two tenants, every public route incl. sitemap and leads). Guard: no `IgnoreQueryFilters(` under src.
### 4.9 Docs
BUILD_SLICES L8/L16 rewritten, D-7/D-8; ARCHITECTURE 1.2, stack, 3, 4, 6 (remove Email:*); LISTING_SEARCH_DESIGN 7.6, 8.1, 12; DESIGN_DECISIONS "Leads" table D-1..D-6; LEAD_INTAKE_CONTRACT.md; DEPLOYMENT_RUNBOOK 2.2, 3, 5.

## 5. Release
A. Publish BDR. B. Search: back up DB, make-schema + import (Leads table), publish. C. Connect: search make-server-settings on search server file, upload; BDR make-server-settings on main server file, upload; check both diag lines. D. Test a lead end to end. E. Publish L16; check console and gallery; fallback `Security:CspMode=report`.

Launch checklist: diag source roam ~2,300, last success < 12 h, no error; listing page attribution; ROAM notice sent and agreement signed; D and E passed; CSP header present; no sample banner. Launch commit: `Indexing:LaunchApproved: true` and `Security:HstsDays: 365`; test, publish; verify headers, robots, sitemap, 404, filtered noindex, diag; admin host and siteasp.net still blocked; submit sitemap to Google Search Console and Bing. Emergency close: `Indexing:LaunchApproved: false` in server appsettings.Local.json.

## 6. Risks
410 mechanism; Cloudflare in front of intake URL (fallback `https://site115684.siteasp.net`); stuck leads visible only in diag; search pass size (cut JSON-LD and perf tweaks first).
