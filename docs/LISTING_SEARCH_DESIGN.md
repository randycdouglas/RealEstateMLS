# Listing search design (`ListingSearch.Web`)

A standalone, multi-tenant, hosted IDX-style listing search. A brokerage (tenant) keeps its own website and links out to a branded search site on its own subdomain. Same attach model as mywebstorefront (`Storefront.Design/docs/ATTACH_STORE_TO_WEBSITE.md`): **link-out, never iframe or script embed**. Read `ARCHITECTURE.md` first.

## 1. Decisions (summary)

| # | Decision |
| --- | --- |
| D1 | **Tenant = one brokerage = one search site.** No store level under the tenant (simpler than Storefront's Tenant → Store). |
| D2 | Host resolution by a `TenantDomains` table; `?account=key` fallback only on platform hosts (and anywhere in development). A domain row always wins and ignores the query. |
| D3 | **Listings belong to a listing source (an MLS feed), not to a tenant.** Tenants subscribe to sources. That is how IDX works: every participant shows the same MLS pool. Tenant-owned data is branding, settings, presets, leads, consumers, favorites and saved searches. |
| D4 | Public pages are static SSR with the **URL as the only search state**. Every search, preset and listing is a stable, copyable link. |
| D5 | Listing data reaches the site only through a **sync pipeline into local tables**. Search never calls a feed live. The sample provider goes through the same pipeline as a real feed will. |
| D6 | The local listing schema uses **RESO Data Dictionary names** so a RESO Web API provider is a mapping exercise, not a redesign. |
| D7 | IDX display rules are a **per-source compliance profile** (data), rendered by one shared component set. Nothing about a specific MLS is hardcoded. |
| D8 | Sample data is unmistakably sample: a source flag drives a banner on every page, `noindex`, `SAMPLE-` listing numbers, fictional streets and fictional listing offices, and generated placeholder photos stamped "Sample". |
| D9 | Admin users use ASP.NET Core Identity. **Public consumer accounts do not**: they are per-tenant rows with passwordless email sign-in links, so the same email can exist under two brokerages and no consumer passwords are stored. Consumer accounts are optional per tenant. |
| D10 | Map is Leaflet (vendored) with a configurable tile source; pins come from a small JSON endpoint using the same query contract. |

## 2. Tenancy

### 2.1 Entities

- **`Tenant`**: `Id`, `Key` (unique, lowercase, used in `?account=`), `Name`, `Status` (`Draft` | `Active` | `Suspended` | `Closed`), `ReturnHosts` (comma list; empty = any https site), `ParentSiteUrl`, `ParentSiteName`, contact block (`Phone`, `Email`, `Street`, `City`, `State`, `Postal`), `LicenseText`, `LeadNotifyEmails`, `OfficeMlsIds` (comma list; marks the tenant's own listings), `FeatureOwnListingsFirst` (bool), branding (`LogoMedia`, `BrandBackground`, `BrandText`, `BrandPrimary`, `BrandHeader`, `BrandFooter`), `AccountsEnabled`, mortgage defaults (`MortgageRatePercent`, `MortgageRateAsOf`, `MortgageDownPercent`, `MortgageTermYears`, `MortgageTaxRatePercent`, `MortgageInsuranceAnnual`; blank rate hides the estimator), `DefaultSearchQuery`, `ExtraDisclaimer`.
- **`TenantDomain`**: `TenantId`, `Host` (unique, lowercase). Platform hosts can never be claimed by a row.
- **`TenantSource`**: `TenantId`, `SourceId`, `Priority`.

### 2.2 Resolution (middleware, once per request; port of Storefront `TenantResolver` / `TenantMiddleware`)

1. Skip framework paths (`/_*`), real static asset extensions, `/healthz`, `/internal`, `/media`.
2. `/admin` and `/account`: allowed only on `Admin:Hosts`, else 404. No tenant from the URL.
3. Host matches a `TenantDomain` (and is not a platform host): that tenant. `?account=` is ignored.
4. Else on a platform host: `?account=key` selects an `Active` tenant. No key and path `/` is the platform page; any other path is 404.
5. Development only (`Tenancy:AllowAccountQuery`): `?account=` works on any host, falling back to `Tenancy:DefaultAccountKey`.
6. `Draft`: visible only to a signed-in admin of that tenant via `?account=` on the admin host (preview). `Suspended`: 503 with `Retry-After`, `noindex`, no tenant name. `Closed` or unknown: 404.
7. Store the result in `HttpContext.Items`; resolve the return link (section 3).

When the tenant was chosen by `?account=`, every internal link and form the site renders carries `account=key` (one `TenantUrls` helper builds all internal hrefs; no Razor file concatenates URLs).

### 2.3 Isolation rules

- Tenant-owned tables (`Lead`, `Consumer`, `Favorite`, `SavedSearch`, `SearchPreset`, `TenantDomain`, `TenantSource`) carry `TenantId`, have an EF global query filter on a context-level `TenantScope`, **and** are filtered explicitly in every service. `IgnoreQueryFilters()` is forbidden in service code (grep test).
- Listing visibility for a request = listings whose `SourceId` is in the tenant's `TenantSource` set and that pass the compliance display rules (section 8). A listing in a source the tenant does not subscribe to is 404 for that tenant.
- A leak-sweep integration test creates two tenants with different sources and asserts no cross-visibility on every public route and admin page.

## 3. Back to site (`?returnUrl=`)

Exactly the Storefront behaviour, using `ListingSearch.Contract.ReturnLink`:

- Accepted only when it parses as a clean absolute **https** URL with a DNS host, and the host is allowed by `Tenant.ReturnHosts` (empty list = any; a listed host also allows its subdomains).
- A valid value is remembered in a host-only, HttpOnly, SameSite=Lax session cookie bound to the tenant id; a newer valid value replaces it; an invalid or absent value leaves a good cookie alone.
- Rendered as a **Back to {host or ParentSiteName}** link at the top of every page. It is only ever a link the visitor chooses to click. The service never redirects to it.
- Without a return link, the header shows `ParentSiteName` linking to `ParentSiteUrl` when set.

## 4. Public URL contract (stable; parent sites store these links)

Published for client websites as `SEARCH_URL_CONTRACT.md` (versioned; currently version 1), which adds the canonical-form rules and test vectors. That document is the normative text; this section is its summary, and if the two ever differ the contract document wins and this section is corrected.

| Page | Path |
| --- | --- |
| Search home | `/` (search box, presets, featured/own listings) |
| Results | `/search?<query>` |
| Preset (city, neighborhood, named search) | `/homes/{slug}` (extra query parameters refine it) |
| Listing detail | `/listing/{listingId}` or `/listing/{listingId}/{address-slug}` (slug is decorative; `listingId` is the MLS number) |
| Favorites, saved searches, sign-in | `/my/favorites`, `/my/searches`, `/my/sign-in` |
| Map pins (JSON) | `/api/pins?<query>` |

Query parameters, parsed and serialized only by `ListingSearch.Contract.SearchQuery`:

| Parameter | Meaning |
| --- | --- |
| `q` | Free text: city, ZIP, subdivision, street address or MLS number |
| `city`, `zip`, `subdivision`, `parish` | Exact location filters; comma-separated lists allowed |
| `minPrice`, `maxPrice` | Whole dollars |
| `beds`, `baths` | Minimum |
| `type` | `house`, `condo`, `townhouse`, `multi`, `land`, `mobile`, `commercial`, `rental`; comma list |
| `status` | `active` (default), `pending`, `sold`, `coming`; comma list. Values a source may not display are dropped |
| `minSqft`, `maxSqft`, `minLot`, `maxLot` (acres), `minYear`, `maxYear` | Ranges |
| `stories`, `garage` | Minimums |
| `features` | `waterfront`, `pool`, `new`, `fenced`, `elevated`; comma list |
| `open` | `1` = has an upcoming open house |
| `days` | Listed within N days |
| `reduced` | `1` = price reduced |
| `ours` | `1` = the tenant brokerage's own listings |
| `bbox` | `west,south,east,north` map bounds |
| `sort` | `newest` (default), `price-asc`, `price-desc`, `sqft-desc`, `beds-desc`, `updated`, `lot-desc`, `year-desc` |
| `view` | `list` (default), `grid`, `map` |
| `page` | 1-based; page size fixed at 24 |
| `account`, `returnUrl` | Tenancy and Back-to-site |

Rules: unknown parameters are ignored; out-of-range values are clamped; inverted ranges are swapped; the canonical serialization (fixed order, defaults omitted) feeds `rel=canonical` and the links page. Parameter names are never renamed once shipped; new ones are only added.

## 5. Listing data

### 5.1 Entities (RESO names; all in the shared, non-tenant part of the schema)

- **`ListingSource`**: `Id`, `Code` (unique, used for `Sources:{code}` config), `Name` (the MLS display name), `ProviderKind` (`Sample` | `ResoWebApi`), `IsSample`, `Enabled`, `SyncIntervalMinutes`, `ModificationCursorUtc`, `LastSyncStartedUtc`, `LastSuccessfulSyncUtc`, `LastError`, `MediaMode` (`RemoteUrl` | `LocalFile`), plus the compliance profile (section 8).
- **`Listing`**: `Id`, `SourceId`, `ListingKey` (feed unique key; unique with `SourceId`), `ListingId` (MLS number), `StandardStatus`, `PropertyType`, `PropertySubType`, `ListPrice`, `OriginalListPrice`, `ClosePrice`, `CloseDate`, `OnMarketDate`, `ModificationTimestamp`, `StreetNumber`, `StreetName`, `UnitNumber`, `UnparsedAddress`, `City`, `StateOrProvince`, `PostalCode`, `CountyOrParish`, `SubdivisionName`, `Latitude`, `Longitude`, `BedroomsTotal`, `BathroomsFull`, `BathroomsHalf`, `BathroomsTotalDecimal`, `LivingArea`, `LotSizeAcres`, `YearBuilt`, `StoriesTotal`, `GarageSpaces`, `WaterfrontYN`, `PoolPrivateYN`, `NewConstructionYN`, `PublicRemarks`, `Directions`, `ListOfficeName`, `ListOfficeMlsId`, `ListOfficePhone`, `ListAgentFullName`, `ListAgentMlsId`, `CoListOfficeName`, `CoListAgentFullName`, `BuyerOfficeName`, `VirtualTourURLUnbranded`, `InternetEntireListingDisplayYN`, `InternetAddressDisplayYN`, `TaxAnnualAmount`, `AssociationFee`, `AssociationFeeFrequency`, `Details` (JSON bag for display-only fields: heating, cooling, flooring, roof, schools, flood zone, and so on), `PhotoCount`, `PrimaryPhotoUrl`, `Removed` (soft delete), `FirstSeenUtc`, `LastSeenUtc`.
  - Derived, stored on upsert: `TypeBucket` (the `type` filter value), `PriceReduced`, `AddressSlug`.
  - Indexes: (`SourceId`, `ListingKey`) unique; (`SourceId`, `ListingId`); (`SourceId`, `StandardStatus`, `ListPrice`); (`SourceId`, `City`); (`SourceId`, `PostalCode`); (`Latitude`, `Longitude`); `ModificationTimestamp`.
- **`ListingMedia`**: `ListingId`, `Order`, `Url`, `Caption`, `Width`, `Height`.
- **`OpenHouse`**: `ListingId`, `OpenHouseKey`, `StartUtc`, `EndUtc`, `Remarks`.
- **`SyncRun`**: `SourceId`, `StartedUtc`, `FinishedUtc`, `Outcome`, `Fetched`, `Inserted`, `Updated`, `Removed`, `Error`.

Location and geo search use plain indexed columns and bounding-box comparisons. SQL Server spatial types and full-text search are not needed at this scale (one regional MLS is tens of thousands of rows).

### 5.2 Provider abstraction

```csharp
public interface IListingProvider
{
    ListingProviderKind Kind { get; }

    /// Listings changed after the cursor, oldest first, in pages. Each record is already mapped to the RESO-shaped DTO.
    IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? modifiedAfterUtc, CancellationToken ct);

    /// Every ListingKey the feed currently exposes for display. Used to detect removals.
    IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, CancellationToken ct);
}

public sealed record ListingBatch(IReadOnlyList<ListingRecord> Listings, DateTime MaxModificationTimestampUtc);
public sealed record ListingRecord(/* RESO fields */, IReadOnlyList<MediaRecord> Media, IReadOnlyList<OpenHouseRecord> OpenHouses);
```

Providers know nothing about EF, tenants or pages. They are registered by `Kind`; `ListingSource.ProviderKind` picks one.

### 5.3 Sync pipeline (`ListingSyncService`)

1. Per enabled source whose interval has elapsed (or on **Sync now**, or `POST /internal/run/sync`), take a per-source lock (a `LastSyncStartedUtc` compare-and-set, so two instances cannot overlap) and open a `SyncRun`.
2. **Incremental:** stream `FetchChangedAsync(cursor)`; upsert by (`SourceId`, `ListingKey`) in batches of 200; replace that listing's media and open houses; advance `ModificationCursorUtc` only after each batch commits.
3. **Reconcile** (at most daily): stream `FetchCurrentKeysAsync`; listings not present are marked `Removed`. Skipped when the key stream fails or returns fewer than half the known keys (guards against wiping the table on a bad response).
4. On success set `LastSuccessfulSyncUtc`. On failure record `LastError`; the previous data stays served, and the staleness rule in section 8 applies.

Upsert mapping (record → entity, derived columns) is a pure function with unit tests.

### 5.4 Sample provider (`SampleListingProvider`)

- Deterministic generator (fixed seed) producing about 300 listings: Houma, Bayou Cane, Gray, Schriever, Bourg, Chauvin, Thibodaux, Raceland, Lockport, with real city/ZIP/parish pairs and coordinates jittered inside each community's bounding box.
- **Fictional street names** (not real streets), listing numbers `SAMPLE-000123`, fictional offices ("Sample Bayou Realty") and agents, plausible local price/size distributions, a mix of types and statuses, some open houses in the next 14 days relative to sync time, some price reductions.
- Photos: generated SVG placeholders (several house/lot variants, tinted per listing) with a visible "Sample" stamp, written once to `wwwroot/sample/` by a build-time script; `MediaMode = LocalFile`. No stock or scraped photos.
- Each sync nudges a few listings (status change, price change, new listing) so incremental sync, cursor movement and removals are exercised.
- One tenant listing office id is used on roughly 10 listings so "our listings" can be demonstrated.

### 5.5 RESO Web API provider (designed now, built when a feed is licensed)

- `ResoWebApiProvider`: OData over HTTPS with a bearer token; `Property` with `$filter=ModificationTimestamp gt {cursor}`, `$orderby=ModificationTimestamp`, `$expand=Media,OpenHouse` (or separate resource calls where the vendor does not expand), following `@odata.nextLink`; key stream via `$select=ListingKey`.
- Vendor differences (Bridge, Trestle, Spark: base URL shape, auth flow, page size, expand support, replication endpoint, media rules) live in a `ResoVendorProfile` selected by `Sources:{code}:Vendor`. Credentials come only from configuration.
- Retry with backoff on 429/5xx; respect vendor rate limits.
- Which MLS, which vendor, and that MLS's display rules are open questions; nothing in sections 5.1 to 5.3 depends on the answers.

## 6. Search behaviour

- `ListingSearchService.SearchAsync(tenantSources, SearchQuery)` builds one EF query: source filter → compliance filter → user filters → sort → page. Returns items, total count and the echo of the canonical query.
- Free-text `q`: an exact MLS-number match goes straight to the listing; otherwise it matches city, ZIP, subdivision, or address prefix. A typeahead endpoint is out of v1; the search box is a plain text field with city and preset suggestions rendered as links.
- `FeatureOwnListingsFirst`: the tenant's own listings (by `OfficeMlsIds`) sort first within the default sort only, where the source's rules permit (compliance flag).
- Results page: filter bar (location, price, beds, baths, type, **More filters** panel), result count, sort select, list/grid/map toggle, cards (photo, price, status badge, address, beds/baths/sqft, listing office attribution when required), numbered pager with `rel=prev/next`. An empty result shows the nearest preset links and a "clear filters" link.
- Hard caps: `page` × 24 limited to the source's `MaxResultsPerSearch` (default 500); beyond it the page asks the visitor to refine.

## 7. Public features

### 7.1 Listing detail

Photo gallery (keyboard and swipe; plain image list without JS), price and status, address (or "Address withheld" when `InternetAddressDisplayYN` is false), key facts, remarks, details from the JSON bag grouped into sections, open houses, map with a single pin, mortgage estimate, share, inquiry form, listing attribution and disclaimer block, **Back to results** (the referring search URL when it is this site's own, else the default search). Removed or non-displayable listings return 404 with links back to search; sold listings display only where the source allows.

Head: canonical URL, Open Graph title/description/primary photo, `noindex` for sample sources.

### 7.2 Open houses

Shown on the detail page and as a badge on cards; `open=1` filter; times in Central time.

### 7.3 Map search

- `view=map`: split layout, map plus result list; on small screens a Map/List toggle. The list is always present, so the page works without JavaScript.
- Leaflet + marker clustering, vendored under `wwwroot/lib`. Tiles from `Map:TileUrl` with `Map:Attribution`. Development default is the OpenStreetMap tile server; production must use a tile provider whose terms allow it (open question).
- Pins: `GET /api/pins?<same query>` returns up to 500 `{ id, lat, lng, price, status }` for the current `bbox`, tenant-resolved by the same middleware and rate limited. Moving the map updates `bbox` in the URL (History API) and refetches pins and the list fragment. Polygon/draw search is out of v1.
- Listings without coordinates, or with address display off, never appear on the map.

### 7.4 Mortgage estimate

Client-side calculator on the detail page: price, down payment, rate, term, optional tax and insurance, giving principal-and-interest plus the optional escrow items. Defaults come from the tenant's mortgage settings, shown with the tenant's "rate as of" date and a fixed "estimate only, not an offer of credit" note. No rate is hardcoded; a blank tenant rate hides the estimator.

### 7.5 Share

Copy link, email (mailto), and the Web Share API where available. Shared links are canonical and never include `returnUrl`.

### 7.6 Inquiry and leads

Forms: "Ask about this property", "Request a tour" (preferred date/time text), and a general contact form on the search home. Protection and outbox flow per architecture section 3. A **`Lead`** row stores `TenantId`, `Kind`, contact fields, message, a snapshot of the listing (`ListingId`, address, price, source code), the originating search URL, `ConsumerId?`, consent text and status. Notification goes to `Tenant.LeadNotifyEmails`. Leads go only to the tenant brokerage whose site was used, never to the listing agent.

### 7.7 Consumer accounts (optional per tenant, `AccountsEnabled`)

- **`Consumer`**: `TenantId`, `Email` (unique per tenant), `Name?`, `CreatedUtc`, `LastSignInUtc`. **`SignInToken`**: hashed single-use token, 20-minute expiry. **`Favorite`**: `ConsumerId`, `ListingId`. **`SavedSearch`**: `ConsumerId`, `Name`, `CanonicalQuery`, `AlertFrequency` (`None` | `Daily` | `Weekly`), `LastAlertUtc`, `UnsubscribeToken`.
- Sign-in: enter email → emailed link → a tenant-scoped, host-only cookie under its own authentication scheme (`Consumer`), carrying `ConsumerId` and `TenantId`; the cookie is rejected when its tenant is not the request's tenant.
- Heart button on cards and detail; "Save this search" on results. Signed-out visitors are sent to sign-in and returned to where they were.
- Email alerts for saved searches (new or price-changed matches since `LastAlertUtc`, with one-click unsubscribe and the compliance footer) are the last, optional slice.
- Creating a consumer account also creates a `Lead` of kind `Registration` for the tenant (configurable off).

## 8. IDX display compliance (configurable per source)

Stored on `ListingSource`, edited by the platform admin, rendered by `ComplianceFooter`, `ListingAttribution` and `SampleBanner` components that every public listing surface must use (a test enumerates the listing-rendering pages and asserts the components are present in the output):

| Field | Effect |
| --- | --- |
| `IsSample` | Site-wide "Sample data. These are not real listings." banner; `noindex, nofollow`; robots.txt disallow |
| `MlsDisplayName`, `MlsLogoMedia` | Named in the disclaimer; logo shown where set |
| `DisclaimerText` | Shown under results and on detail. Tokens: `{MlsName}`, `{Year}`, `{LastUpdated}`, `{BrokerageName}` |
| `CopyrightText` | Copyright line |
| `ShowLastUpdated`, `MaxDataAgeHours` | "Listing data last updated {time}" from `LastSuccessfulSyncUtc`. When data is older than the maximum, public listing pages show a "temporarily unavailable" notice instead of listings and the admin dashboard raises an alert |
| `AttributionOnResults`, `AttributionOnDetail` | `None`, `Office`, `OfficeAndAgent` or `OfficeAgentAndPhone`; detail placement is adjacent to the primary photo/price |
| `DisplayableStatuses` | Which statuses may be shown (for example, sold only where permitted) |
| `MaxResultsPerSearch` | Result cap |
| `AllowFeatureOwnListingsFirst` | Gates the tenant option in section 6 |
| `ShowListingIdLabel` | Label used for the MLS number |
| `RequireBrokerageNameOnEveryPage` | Tenant brokerage name and contact in the header/footer (on by default) |
| `ShowFairHousingMark` | Equal Housing Opportunity mark in the footer |

Per-listing flags are always honored: `InternetEntireListingDisplayYN = false` hides the listing entirely; `InternetAddressDisplayYN = false` hides address, map pin and address slug.

`Tenant.ExtraDisclaimer` is appended after the source disclaimer. When a tenant has several sources, each source's disclaimer is shown once, and each card/detail uses its own source's attribution rule.

The seeded sample source carries a plainly-worded sample disclaimer. Real wording comes from the MLS's IDX rules (open question); the fields above cover the common rule set, and the profile is the single place to extend.

## 9. Branding

Per tenant: logo, three main colors plus optional header and footer band colors run through `BrandPalette` (invalid or low-contrast input is rejected in admin with the reason; pages only ever receive derived hex bytes as CSS custom properties), brokerage name, contact block, license text, parent-site name and link. The public layout has no platform branding beyond a small "Powered by {Platform:Name}" footer line.

## 10. Admin (admin host only)

Roles: `PlatformAdmin` (everything) and `TenantAdmin` (their tenant only, `TenantId` claim). Authorization handlers check the tenant on every operation; a tenant id from a route or form is never trusted on its own.

Platform admin:

- **Tenants**: create, edit key/name/status, domains, source subscriptions, tenant admin users.
- **Sources**: provider kind, interval, compliance profile, **Sync now**, sync run history, staleness alerts.

Tenant admin:

- **Dashboard**: setup checklist, new leads, data freshness.
- **Branding** and **Site details** (contact, license, parent site, return-link websites, mortgage defaults, own-office ids, accounts on/off, extra disclaimer).
- **Presets**: named searches. `SearchPreset` = `TenantId`, `Name`, `Slug`, `Kind` (`City` | `Neighborhood` | `Custom`), `CanonicalQuery`, `Intro` text, `ShowOnHome`, `SortOrder`. Built by pasting a search URL from the public site or by picking filters. City presets are suggested from the cities present in the tenant's sources.
- **Leads**: inbox, status, notes, CSV export.
- **Links for your website** (section 11).
- **Preview** of a `Draft` site.

## 11. Links for your website

One page, modelled on Storefront's:

- Inputs: "Your website address" (defaults to the first `ReturnHosts` entry) and a tick box **Include a "Back to site" button**. A site not in the allowlist shows the Storefront warning that the button will not appear until it is added.
- Rows with **Copy link**: Search home; each preset (cities, neighborhoods, custom); common quick searches generated from data (each property type, "Open houses", "New this week", "Our listings"); a **listing link finder** (type an MLS number or address, get the detail link); and a **paste-a-search** box that takes any URL from the public search and returns the canonical link with the return URL applied.
- Links use the tenant's first custom domain when one exists; otherwise the platform host with `?account=key`.
- **Download links (CSV)**: `Type, Name, Slug, Url, Notes`.
- A copy-ready HTML snippet section (a Search button, an area tile, a simple search form whose `action` is the tenant's `/search` with `method="get"`, which works on any static site because the query contract is plain GET parameters).
- All URLs are produced by `ListingSearch.Contract.SearchLinks`.

A companion owner-facing guide (`docs/ATTACH_SEARCH_TO_WEBSITE.md`) is written in the same slice.

## 12. Performance and limits

- Search and detail queries are single indexed queries with projection to card/detail DTOs; counts are a second query. Tenant, source and preset lookups are memory-cached for 60 seconds and invalidated on save.
- Rate limits: search pages 60/min per IP, `/api/pins` 120/min, lead posts 5 per 10 minutes, sign-in link requests 3 per 15 minutes per email and per IP.
- Output caching is not used in v1 (pages vary by tenant, query and cookie). Listing photos are served with long cache headers so Cloudflare carries them.

## 13. Failure and edge cases (required behaviour)

- Unknown host or tenant: 404 "We couldn't find that site." Suspended: 503.
- `?account=` on a custom domain is ignored; a `TenantDomain` row naming a platform host is ignored.
- Bad `returnUrl` (http, IP, localhost, credentials, not allowlisted): silently no button; never an error page, never a redirect.
- Listing removed between results and click: 404 page with a link back to the search.
- Sync failure: old data stays up until `MaxDataAgeHours`, then the unavailable notice.
- Tenant with no sources: search pages show "Listings are being set up."
- A consumer cookie from tenant A presented on tenant B: treated as signed out.

## 14. Open questions (listing search)

- Q1. Platform name and platform domain (config placeholders until decided).
- Q2. Which MLS serves the firm (Bayou Board of REALTORS is assumed, unconfirmed), which RESO vendor it uses (Bridge, Trestle, Spark or other), and whether the brokerage can obtain IDX feed credentials as a participant with this service as its vendor. Vendor/technology-provider agreements and fees usually apply.
- Q3. That MLS's IDX display rules (disclaimer wording, attribution placement, sold display, refresh interval, photo hosting rules). They populate the section 8 profile; a rule the profile cannot express means a design update first.
- Q4. The firm's search subdomain (for example `search.<firm domain>`), and whether tenant custom hostnames will be added by hand in the hosting panel or through Cloudflare for SaaS.
- Q5. Production map tile provider.
- Q6. Are consumer accounts and email alerts wanted for the first launch, or deferred? (They are the last slices either way.)
- Q7. Tenant billing/subscriptions for other brokerages: out of scope here; Storefront's tenant billing design is the reference when wanted.
