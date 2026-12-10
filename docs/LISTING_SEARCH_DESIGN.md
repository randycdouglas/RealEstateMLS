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
| D11 | **A tenant's look is data**: colours, a font pair chosen from a vendored catalogue, and a logo, applied to one platform stylesheet through CSS custom properties served by `/theme.css`. The first tenant's values reproduce the brokerage site's approved look; no tenant has its own CSS file or Razor (section 9). |
| D12 | **Deployed is not launched.** Indexing is closed until a global switch is on, and is never open for a tenant showing sample data (section 8.1). Seeding runs at every start in every environment and only inserts what is missing (section 2.4). |
| D13 | The first real feed is **ROAM MLS through the FBS Spark Platform's RESO Web API**, replicated into local tables with a bearer token, photos served from Spark's media hosts (section 5.5). Built only when the key arrives. |
| D14 | Production hosts for now: tenant site `search.beautifuldayrealty.com`; admin on `search-admin.beautifuldayrealty.com` (same application, same monsterasp site); no public platform host (section 2.2, `DESIGN_DECISIONS.md` H-1 to H-3). |

Revised 2026-12-08 (second revision); reasons and rejected options are in `DESIGN_DECISIONS.md`.

## 2. Tenancy

### 2.1 Entities

- **`Tenant`**: `Id`, `Key` (unique, lowercase, used in `?account=`), `Name`, `Status` (`Draft` | `Active` | `Suspended` | `Closed`), `ReturnHosts` (comma list; empty = any https site), `ParentSiteUrl`, `ParentSiteName`, contact block (`Phone`, `Email`, `Street`, `City`, `State`, `Postal`), `LicenseText`, `LeadNotifyEmails`, `OfficeMlsIds` (comma list; marks the tenant's own listings), `FeatureOwnListingsFirst` (bool), branding (section 9: `LogoMedia`, `LogoAlt`, `FontPair`, `BrandBackground`, `BrandText`, `BrandPrimary`, `BrandHeader`, `BrandFooter`, and the optional `BrandSurfaceAlt`, `BrandHeading`, `BrandMuted`, `BrandBorder`), `AccountsEnabled`, mortgage defaults (`MortgageRatePercent`, `MortgageRateAsOf`, `MortgageDownPercent`, `MortgageTermYears`, `MortgageTaxRatePercent`, `MortgageInsuranceAnnual`; blank rate hides the estimator), `DefaultSearchQuery`, `ExtraDisclaimer`.
- **`TenantDomain`**: `TenantId`, `Host` (unique, lowercase), `IsPrimary` (exactly one per tenant that has any domain; the first row added becomes primary). Platform hosts can never be claimed by a row. The primary host is the tenant's **canonical origin** (`https://{host}`): every `rel=canonical`, Open Graph URL, sitemap entry and "Links for your website" link uses it. A tenant's other domains serve the same site and point their canonical links at the primary; nothing is redirected by host name in v1.
- **`TenantSource`**: `TenantId`, `SourceId`, `Priority`.
- **`Tenant.ThemeKey`** (B2): nullable, 50; the chosen look, see section 9.x.
- **`Media`** (B1): `Id`, `FileName` (unique, random), `ContentType`, `Bytes`, `Width`, `Height`, `TenantId?` (null = platform-owned), `CreatedUtc`. Files live under `Media:Path`.
- **`SeedSet`** (L1): `Name` (unique, max 64), `AppliedUtc`. See section 2.4.

### 2.2 Resolution (middleware, once per request; port of Storefront `TenantResolver` / `TenantMiddleware`)

A host (case-insensitive, port ignored) is one or more of three kinds: a **tenant host** (a `TenantDomain` row), a **platform host** (`Tenancy:PlatformHosts`), an **admin host** (`Admin:Hosts`). One host may be both admin and tenant (the path-mode fallback of decision H-2) or all three (`localhost` in development).

1. Skip framework paths (`/_*`), real static asset files, `/healthz`, `/internal`, `/media`. These answer on any host.
2. `/admin` and `/account` (and anything under them): passed on, with no tenant, only when the host is an admin host; on any other host, 404.
3. Host matches a `TenantDomain` (and is not a platform host): that tenant. `?account=` is ignored.
4. Else on a platform host: `?account=key` selects an `Active` tenant. No key and path `/` is the platform page; any other path is 404.
5. Else on a host that is **only** an admin host: `/` redirects to `/admin` (from L10; before L10 it is 404); `/robots.txt` and `/favicon.ico` answer; every other path is a plain 404.
6. Development only (`Tenancy:AllowAccountQuery`): `?account=` works on any host, falling back to `Tenancy:DefaultAccountKey`.
7. `Draft`: visible only to a signed-in admin of that tenant via `?account=` on the admin host (preview, L11). `Suspended`: 503 with `Retry-After`, `noindex`, no tenant name. `Closed` or unknown key: 404.
8. Any other host: 404. `AllowedHosts` is `*`, so this step is the application's host filter.
9. Store the result (tenant, how it was resolved, canonical origin) in `HttpContext.Items`; resolve the return link (section 3).

Two kinds of 404: where **no tenant is known** (steps 2, 4, 5, 7, 8) the response is `text/plain` with the body `Not found` and no layout, because there is no brand to render and every link on a branded page would be dead. Where a tenant is resolved and the path or listing does not exist, the response is that tenant's branded not-found page with a link to its search home.

Canonical origin stored in step 9: `https://` + the tenant's primary domain when it has one, whichever of its hosts the request used; otherwise `https://` + the first platform host, and canonical URLs then carry `account=key`. In development the request's own origin is used.

When the tenant was chosen by `?account=`, every internal link and form the site renders carries `account=key` (one `TenantUrls` helper builds all internal hrefs; no Razor file concatenates URLs).

### 2.3 Isolation rules

- Tenant-owned tables (`Lead`, `Consumer`, `Favorite`, `SavedSearch`, `SearchPreset`, `TenantDomain`, `TenantSource`) carry `TenantId`, have an EF global query filter on a context-level `TenantScope`, **and** are filtered explicitly in every service. `IgnoreQueryFilters()` is forbidden in service code (grep test).
- Listing visibility for a request = listings whose `SourceId` is in the tenant's `TenantSource` set and that pass the compliance display rules (section 8). A listing in a source the tenant does not subscribe to is 404 for that tenant.
- A leak-sweep integration test creates two tenants with different sources and asserts no cross-visibility on every public route and admin page.

### 2.4 Seeding (every environment, every start)

One `Seeder`, one transaction per run, after `Migrate()` in Development and after the startup checks elsewhere. It only ever inserts.

- **Keyed rows**: `Tenant` by `Key`, `ListingSource` by `Code`. Inserted when the key is absent. A row that exists is never touched, whatever it now contains.
- **Seed sets** (rows an administrator may later remove or replace): each set has a name. When no `SeedSet` row has that name, the set's rows are inserted and the `SeedSet` row recorded in the same save. When the row exists, nothing happens, ever. Sets so far:

  | Set | Slice | Rows |
  | --- | --- | --- |
  | `beautifulday-domains-1` | L1 | One `TenantDomain` per host in `Seed:TenantDomains:beautifulday`, first one primary. Recorded only when the list is non-empty, so development (no list) never consumes it |
  | `beautifulday-brand-1`, `demo-brand-1` | B1 | The tenant's branding column values and, for `beautifulday`, the logo `Media` row and file |
  | `beautifulday-sources-1`, `demo-sources-1` | L2 | `TenantSource` rows subscribing the tenant to `sample-houma` |
  | `beautifulday-presets-1` | L7 | City presets for the sample communities |

- A brand seed set is the one place the seeder writes to an existing row: it sets the branding columns of its tenant once, when the set is first applied. That lets B1 land after L1 has created the tenant.
- The tenant `demo` and its sets are seeded only when `Seed:DemoTenant` is true (development and tests). Production has one tenant.
- A unique-key failure caused by a second instance starting at the same moment is logged as a warning and ignored.
- After the first production deploy, a change to a value that has already been seeded does not reach production by editing the seed. It travels as a new, versioned seed set that applies only where the stored value still equals the old seeded value (so an administrator's edit is never overwritten), or, once L10/L11 exist, it is simply edited in admin.
- Listings, media rows for listings and open houses are never seeded. They come from the sync pipeline (section 5.3), in every environment.

Seed values for `beautifulday` (L1): `Name` "Beautiful Day Realty", `Status` Active, `ParentSiteName` "Beautiful Day Realty", `ParentSiteUrl` `https://www.beautifuldayrealty.com`, `ReturnHosts` `beautifuldayrealty.com`. Phone, email, address, license text, mortgage rate, notification addresses and office ids are seeded **blank** (none is confirmed), so their UI is hidden. Seed values for `demo`: `Name` "Demo Realty", Active, everything else blank.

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
- **`ListingMedia`**: `ListingId`, `Order`, `Url`, `Caption`, `Width`, `Height`. `Url` is root-relative for `LocalFile` sources (`/sample/house-03-b.svg`) and absolute https for `RemoteUrl` sources.
- **`OpenHouse`**: `ListingId`, `OpenHouseKey`, `StartUtc`, `EndUtc`, `Remarks`.
- **`SyncRun`**: `SourceId`, `StartedUtc`, `FinishedUtc`, `Outcome`, `Fetched`, `Inserted`, `Updated`, `Removed`, `Requests` (HTTP requests made to the feed; 0 for the sample provider), `Error`.

Fields that are **never** requested, stored or shown, whatever a feed offers: private or agent-only remarks, showing instructions, lockbox and access details, owner names, and any offer of compensation to buyer brokers. The Spark provider enforces this with an explicit `$select` list (section 5.5); a new display field means adding it to that list on purpose.

Location and geo search use plain indexed columns and bounding-box comparisons. SQL Server spatial types and full-text search are not needed at this scale (one regional MLS is tens of thousands of rows).

### 5.2 Provider abstraction

```csharp
public interface IListingProvider
{
    ListingProviderKind Kind { get; }

    /// Listings whose ModificationTimestamp lies in [modifiedFromUtc, modifiedToUtc] (no lower bound when null:
    /// the whole feed), in pages, in NO guaranteed order. Each record is already mapped to the RESO-shaped DTO, media included.
    IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? modifiedFromUtc, DateTime modifiedToUtc, CancellationToken ct);

    /// Every ListingKey the feed currently exposes for display. Used to detect removals.
    IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, CancellationToken ct);

    /// Every open house that has not ended yet, for the whole source.
    IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, CancellationToken ct);
}

public sealed record ListingBatch(IReadOnlyList<ListingRecord> Listings, int Requests);
public sealed record ListingRecord(/* RESO fields */, IReadOnlyList<MediaRecord> Media);
public sealed record OpenHouseRecord(string OpenHouseKey, string ListingKey, DateTime StartUtc, DateTime EndUtc, string? Remarks);
```

Providers know nothing about EF, tenants or pages. They are registered by `Kind`; `ListingSource.ProviderKind` picks one.

Three things changed from the first design, all because of how replication feeds behave (decision F-4): a provider does not promise oldest-first order; a poll always names both ends of its time window (Spark's replication guide requires it); and open houses are their own stream instead of travelling inside each listing (a feed can add an open house without touching the listing's `ModificationTimestamp`, and some feeds cannot expand them).

### 5.3 Sync pipeline (`ListingSyncService`)

1. Per enabled source whose interval has elapsed (or on **Sync now**, or `POST /internal/run/sync`), take a per-source lock (a `LastSyncStartedUtc` compare-and-set, so two instances cannot overlap) and open a `SyncRun`.
2. **Incremental:** note the pass start time `T0` (UTC). Stream `FetchChangedAsync(cursor, T0)`; upsert by (`SourceId`, `ListingKey`) in batches of 200, each batch its own transaction; replace that listing's media rows. A listing that was `Removed` and appears again is restored. **Only when the stream has been drained without error** set `ModificationCursorUtc = T0 − 5 minutes`. A pass that fails part-way keeps the old cursor; the next pass fetches the same window again, which is harmless because the upsert is idempotent. The five-minute overlap covers clock difference and records committed at the feed while the pass ran; the cursor never depends on the order records arrive in.
3. **Open houses:** stream `FetchUpcomingOpenHousesAsync`; in one transaction delete the source's `OpenHouse` rows whose `EndUtc` is in the future and insert the stream (rows whose `ListingKey` is unknown are skipped). Skipped, leaving the old rows, when the stream fails. Past open houses are deleted by the same step once they are a day old.
4. **Reconcile** (at most daily): stream `FetchCurrentKeysAsync`; listings not present are marked `Removed`. Skipped when the key stream fails or returns fewer than half the known keys (guards against wiping the table on a bad response).
5. On success set `LastSuccessfulSyncUtc` and close the `SyncRun` with its counts, `Requests` included. On failure record `LastError`; the previous data stays served, and the staleness rule in section 8 applies.
6. A source's **first** pass (cursor null) is the same code with no lower bound. It must be allowed to run long (tens of thousands of listings); the per-source lock is released by a timeout only after 30 minutes without a heartbeat (L10-S; a recycle during the first load costs minutes, not hours). A source whose last started pass did not succeed is retried after 15 minutes instead of the full interval, except after a daily-cap stop.

7. **Listing area (L10-A).** A source may be limited to a list of parishes (`ListingSource.CountyOrParishFilter`; null means everywhere). The area is sent to a feed as `(CountyOrParish eq ... or ...)` joined with `and` to the status filter in both the changed-listing and the key requests, and an ingest guard drops any record whose parish is not in the list. `SyncedCountyOrParishFilter` records the area the cursor and stored listings are valid for; when the two differ the next pass ignores the cursor, loads the new area in full, deletes stored listings outside it and forces a reconcile. Maximum 20 parishes.

Upsert mapping (record → entity, derived columns) is a pure function with unit tests.

The background service starts its first pass 15 seconds after the application starts, so a freshly deployed or freshly woken site fills itself without anyone calling `/internal/run/sync`.

### 5.4 Sample provider (`SampleListingProvider`)

- Deterministic generator (fixed seed) producing about 300 listings: Houma, Bayou Cane, Gray, Schriever, Bourg, Chauvin, Thibodaux, Raceland, Lockport, with real city/ZIP/parish pairs and coordinates jittered inside each community's bounding box.
- **Fictional street names** (not real streets), listing numbers `SAMPLE-000123`, fictional offices ("Sample Bayou Realty") and agents, plausible local price/size distributions, a mix of types and statuses, some open houses in the next 14 days relative to sync time, some price reductions.
- Photos: generated SVG placeholders with a visible "Sample" stamp: **24 files** (six scenes: four houses, a lot, a camp on pilings; each in four tints), each under 4 KB, 4:3, written to `wwwroot/sample/` by `scripts/make-sample-photos.ps1` and **committed**, so a publish carries them. Each listing gets 3 to 8 media rows chosen from the 24 by a hash of its key. `MediaMode = LocalFile`. No stock, scraped or AI-generated photographs: a sample listing must not be mistaken for a real house.
- The data set is a **pure function of (fixed seed, UTC day number)**, so it changes a little every day but never grows: each day about 5 listings change price, 3 change status, 3 appear and 3 leave, and the total stays between 280 and 320 however long the site runs. Those daily changes carry a `ModificationTimestamp` of that day, which is what exercises incremental sync, the cursor and removals. Open houses fall in the 14 days after the current day.
- One listing office id (`SAMPLE-OFFICE-1`) is used on roughly 10 listings so "our listings" can be demonstrated once a tenant lists that id.
- The seeded source `sample-houma`: `Name` "Sample listings", `IsSample` true, `SyncIntervalMinutes` 60, `MaxDataAgeHours` null (the staleness rule is off for sample data: an idle app pool must not blank the site), `DisplayableStatuses` Active and Pending.
- This is the data the first production deploy shows (slice D1). It reaches the production database the same way real data will: the sync runs there.

### 5.5 RESO Web API provider: ROAM MLS on the FBS Spark Platform (slice L17, blocked until the key arrives)

**The feed.** The Bayou Board of REALTORS' listings are in ROAM MLS, served by FBS's Spark Platform. The owner has requested the "ROAM IDX - Internet Data Exchange" data plan ($10 per licensee per month plus FBS API charges; $0.0004 per request over the plan's allowance); approval is pending. One Spark key works for both the native Spark API and the RESO Web API. This service uses the **RESO Web API only** (decision F-1), because the local schema already uses RESO names (D6) and a second MLS on another vendor then reuses the same provider.

Facts below marked **(docs)** were read from sparkplatform.com on 2026-12-08. Facts marked **(confirm)** must be confirmed by the probe in L17 or by FBS/ROAM before the provider is trusted with them. A public demo token for example data exists in Spark's documentation; it is supplied through user-secrets when L17 starts and is **never written into any file in this repository, any test fixture, any log or any report**.

**Source row.** `Code` `roam`, `Name` "ROAM MLS", `ProviderKind` `ResoWebApi`, `IsSample` false, `MediaMode` `RemoteUrl`, `SyncIntervalMinutes` 60, compliance profile per section 8 filled from ROAM's rules. Seeded disabled (`Enabled` false) by L17; switched on in admin when the token is on the server.

**Configuration** (`Sources:roam:*`; never in the database):

| Key | Value |
| --- | --- |
| `Vendor` | `Spark` (selects the `ResoVendorProfile`) |
| `BaseUrl` | `https://replication.sparkapi.com/Version/3/Reso/OData/` (docs) |
| `AccessToken` | **secret**: user-secrets in development, the server's `appsettings.Local.json` in production. Spark access tokens do not expire (docs); rotating one is a file edit, no redeploy |
| `PageSize` | 200 for listing pages with media expanded; the key stream always uses 1000 |
| `MaxRequestsPerDay` | 2000. A pass that would exceed it stops, records the reason in `SyncRun.Error`, and resumes the next day |
| `MediaHosts` | Host names the feed's photo URLs use, for the CSP `img-src` (confirm; learned in the probe) |
| (database) `CountyOrParishFilter` | The listing area, a comma list of parishes, on the source row (L10-A); sent as `CountyOrParish eq` clauses in the status filter, unless `ResoVendorProfile.FiltersByCounty` is false (then only the ingest guard applies). Set through `/internal/sources/{code}/area` |

**Requests.** Every request: `Authorization: Bearer {AccessToken}`, `Accept: application/json` (docs), over HTTPS, through one named `HttpClient` with a 100-second timeout and a descriptive `User-Agent` (`ListingSearch/1.0`; no personal or brokerage details in it). The token is never logged; request logging records the path and the query with nothing from the headers.

| Purpose | Request |
| --- | --- |
| Changed listings | `Property?$filter=ModificationTimestamp ge {from} and ModificationTimestamp le {to}{ and status filter}&$select={field list}&$expand=Media($select=MediaKey,MediaURL,Order,ShortDescription,ImageWidth,ImageHeight;$orderby=Order)&$top={PageSize}` then follow `@odata.nextLink` until absent (confirm the next-link form). No `$orderby`: the replication endpoint's default key order is what makes paging stable (docs) |
| First load | The same with no lower bound |
| Current keys | `Property?$select=ListingKey{&status filter}&$top=1000`, following next links |
| Upcoming open houses | `OpenHouse?$filter=OpenHouseDate ge {today}&$select=OpenHouseKey,ListingKey,OpenHouseDate,OpenHouseStartTime,OpenHouseEndTime,OpenHouseRemarks&$top=200` (confirm field names and whether times are UTC or local; local times are converted from `America/Chicago`) |
| Metadata (probe only) | `$metadata` with `Accept: application/xml` |

- **Replication role.** `$top` is limited to 25 for ordinary keys and 1000 for keys with the replication role, and replication keys must use the `replication.sparkapi.com` host (docs). **This design requires a replication-enabled key**: decision D5 keeps a local copy, which is what replication means, and 25 records per request makes a full copy impractical. Whether the ROAM IDX plan's key carries the role is the first thing to confirm with FBS (open question Q2a). If it does not, stop: L17 needs a design change, not a workaround.
- **Status filter.** Only statuses in the source's `DisplayableStatuses` are requested, and closed listings only within `SoldDisplayMonths` when sold display is allowed. This bounds database size and request count.
- **`$select` field list** = exactly the `Listing` columns of section 5.1 plus `PhotosChangeTimestamp` and `PhotosCount`, held in one constant. Nothing outside it is requested (section 5.1, last paragraph).
- **Polling window.** Always both ends (docs: "always use two timestamps"), which is what section 5.3 step 2 passes. Spark caches a key's result index for about ten minutes (docs); the five-minute overlap and the daily reconcile cover that.
- **Frequency.** FBS recommends polling hourly (docs) and purging at least daily; `SyncIntervalMinutes` 60 and the daily reconcile match. ROAM's rules may require a shorter maximum age (confirm; NAR's model IDX rules say at least every 12 hours).
- **Removals.** A listing that leaves the IDX set (status change, seller opt-out, office leaves IDX) simply stops being returned; there is no delete signal (docs). The daily reconcile is therefore mandatory for this source, and its "fewer than half the known keys" guard stays.
- **Rate limit.** IDX keys: 1,500 requests per five-minute window, every page counted; over the limit is HTTP 429 (docs). The provider keeps under 600 per five minutes with a simple spacing delay, retries 429 and 5xx three times with backoff honouring `Retry-After`, then fails the pass (which keeps the old cursor). Hand-written; no resilience package.
- **Cost.** An idle hourly poll is 1 request; the daily key stream for 20,000 listings is 20; a first load of 20,000 listings at 200 per page is 100. A normal month is roughly 2,000 to 4,000 requests, about a dollar and a half at the overage rate even if none were included. `SyncRun.Requests` and the admin run history (L10) show the real number; `MaxRequestsPerDay` caps a runaway loop.
- **Masked values.** Spark replaces values a key may not see with asterisks (confirm). The mapper treats a string made only of `*` as null, and a listing whose `ListPrice`, `StandardStatus` or `ListingId` is masked or missing is skipped and counted.
- **Office and agent names.** FBS advises taking displayed office and agent details from the `Office` and `Member` resources, because a change there does not touch a listing's `ModificationTimestamp` (docs). If the probe shows `ListOfficeName` and `ListAgentFullName` present on `Property`, they are used as delivered and refreshed whenever the listing changes. If they are absent or unreliable, the provider replicates `Office` and `Member` (a few thousand rows, daily) into an in-memory lookup and fills the same `ListingRecord` fields. Either way nothing outside the provider changes.
- **Photos.** `MediaMode = RemoteUrl`: `ListingMedia.Url` is the feed's `MediaURL` and the browser loads it from Spark's media hosts. Nothing is downloaded or re-hosted, so no photo traffic or storage lands on the shared host and a withdrawn photo disappears at the source. Cards request the first photo with `loading="lazy"` and explicit dimensions. If the probe shows resized variants, the smallest that covers a card is stored in a new nullable `ListingMedia.ThumbUrl` (a migration in L17). Whether ROAM permits display straight from the vendor's hosts, requires a watermark, or caps the number of photos is on the rules checklist (Q3).
- **Mapping.** RESO names map one to one to section 5.1. `StandardStatus` is used for filtering; `MlsStatus` is kept in `Details` for display. Timestamps are UTC. Coordinates of `0,0` are treated as absent. The mapper is a pure function with unit tests over recorded payloads.
- **`ResoVendorProfile`** carries what differs by vendor: base URL shape, page sizes, whether a time window needs both bounds, whether `Media` expands, the open-house query, the masked-value rule, the rate budget. `Spark` is the only profile built; Bridge and Trestle are added the same way when a second MLS needs them.
- **Fixtures.** Tests run against recorded responses only. Fixtures are hand-trimmed and scrubbed: fictional addresses, names, keys and photo URLs on `example.com`, keeping the real shapes. No response is committed verbatim, and no fixture contains a token.
- **Going live (L10-S, before admin exists)** is configuration: `Cutover:Tenant` and `Cutover:Source` name the target; `SourceCutover` enables the source once its token is on the server, waits for the first successful pass and at least `Cutover:MinListings` listings, then swaps the subscription in one transaction. Rollback is the same key pointed at `sample-houma`. `Sources:{code}:MediaHosts` limits photo hosts at ingest and `Sources:{code}:ExcludePropertyTypes` leaves property types out.
- **Going live** is a platform-admin action, not a deploy: enable the `roam` source, wait for the first pass, subscribe the tenant to `roam` and unsubscribe it from `sample-houma` in one save. The sample banner disappears because no sample source remains; indexing still waits for `Indexing:LaunchApproved`.
- **Other brokerages.** The data plan is priced per licensee. Whether one key may serve several participant brokerages through this service, or each needs its own approval and key, is a question for ROAM (Q2b). Until answered, the `roam` source is subscribed by `beautifulday` only.

## 6. Search behaviour

- `ListingSearchService.SearchAsync(tenantSources, SearchQuery)` builds one EF query: source filter → compliance filter → user filters → sort → page. Returns items, total count and the echo of the canonical query.
- Free-text `q`: an exact MLS-number match goes straight to the listing; otherwise it matches city, ZIP, subdivision, or address prefix. A typeahead endpoint is out of v1; the search box is a plain text field with city and preset suggestions rendered as links.
- `FeatureOwnListingsFirst`: the tenant's own listings (by `OfficeMlsIds`) sort first within the default sort only, where the source's rules permit (compliance flag).
- Results page: filter bar (location, price, beds, baths, type, **More filters** panel), result count, sort select, list/grid/map toggle, cards (photo, price, status badge, address, beds/baths/sqft, listing office attribution when required), numbered pager with `rel=prev/next`. An empty result shows the nearest preset links and a "clear filters" link.
- Hard caps: `page` × 24 limited to the source's `MaxResultsPerSearch` (default 500); beyond it the page asks the visitor to refine.

## 7. Public features

### 7.1 Listing detail

Photo gallery (keyboard and swipe; plain image list without JS), price and status, address (or "Address withheld" when `InternetAddressDisplayYN` is false), key facts, remarks, details from the JSON bag grouped into sections, open houses, map with a single pin, mortgage estimate, share, inquiry form, listing attribution and disclaimer block, **Back to results** (the referring search URL when it is this site's own, else the default search). Removed or non-displayable listings return 404 with links back to search; sold listings display only where the source allows.

Head: canonical URL on the tenant's canonical origin, Open Graph title/description/primary photo, robots meta per section 8.1.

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

One form on the listing detail page: "Ask about this property", with a choice of question or showing request and an optional preferred day and time. There is no contact form on the search home. The inquiry is saved as a **`Lead`** row (tenant, request, contact fields, message, consent text, a snapshot of the listing: MLS number, address when displayable, price text, status, canonical URL, source code) and delivered with retry to the tenant brokerage's own website, where it appears in that site's inbox (L8 design D-1; wire format `LEAD_INTAKE_CONTRACT.md`). Spam verdicts are saved and delivered flagged. Leads go only to the tenant brokerage whose site was used, never to the listing agent; the form says so and never moves the listing attribution.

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
| `IsSample` | Site-wide "Sample data. These are not real listings." banner on every page of a tenant that subscribes to the source; that tenant is never indexable (section 8.1) |
| `MlsDisplayName`, `MlsLogoMedia` | Named in the disclaimer; logo shown where set |
| `DisclaimerText` | Shown under results and on detail. Tokens: `{MlsName}`, `{Year}`, `{LastUpdated}`, `{BrokerageName}` |
| `CopyrightText` | Copyright line |
| `ShowLastUpdated`, `MaxDataAgeHours` | "Listing data last updated {time}" from `LastSuccessfulSyncUtc`. When data is older than the maximum, public listing pages show a "temporarily unavailable" notice instead of listings and the admin dashboard raises an alert |
| `AttributionOnResults`, `AttributionOnDetail` | `None`, `Office`, `OfficeAndAgent` or `OfficeAgentAndPhone`; detail placement is adjacent to the primary photo/price |
| `DisplayableStatuses`, `SoldDisplayMonths` | Which statuses may be shown (for example, sold only where permitted), and how far back closed listings may go. Also the filter a real feed is synced with, so nothing that may not be shown is stored. A null `MaxDataAgeHours` (above) switches the staleness rule off; the sample source uses that |
| `MaxResultsPerSearch` | Result cap |
| `AllowFeatureOwnListingsFirst` | Gates the tenant option in section 6 |
| `ShowListingIdLabel` | Label used for the MLS number |
| `RequireBrokerageNameOnEveryPage` | Tenant brokerage name and contact in the header/footer (on by default) |
| `ShowFairHousingMark` | Equal Housing Opportunity mark in the footer |

Per-listing flags are always honored: `InternetEntireListingDisplayYN = false` hides the listing entirely; `InternetAddressDisplayYN = false` hides address, map pin and address slug.

`Tenant.ExtraDisclaimer` is appended after the source disclaimer. When a tenant has several sources, each source's disclaimer is shown once, and each card/detail uses its own source's attribution rule.

The seeded sample source carries a plainly-worded sample disclaimer. Real wording comes from the MLS's IDX rules (open question Q3); the fields above cover the common rule set, and the profile is the single place to extend.

### 8.1 Indexing policy (`IndexingPolicy`, slice D1; the banner and meta arrive in L3)

A response is **indexable** only when all of these hold:

1. the environment is Production;
2. `Indexing:LaunchApproved` is true (a configuration value, changed by a recorded commit and redeploy);
3. a tenant is resolved, and the request host is that tenant's primary domain;
4. none of the tenant's sources has `IsSample` true.

So development, the unlaunched production site, any site showing sample data, the admin host, platform hosts (the `siteasp.net` test address included) and a tenant's secondary domains are never indexable.

- Not indexable: every response (pages, redirects, 404s, static files, `/theme.css`) carries `X-Robots-Tag: noindex, nofollow`; every page has exactly one `<meta name="robots" content="noindex, nofollow">`; `GET /robots.txt` is `User-agent: *` and `Disallow: /`.
- Indexable: no `X-Robots-Tag`; no robots meta except `noindex, follow` on pages that ask for it: not-found, gone, `/inquiry/sent`, the data-unavailable state and every search page other than the default search narrowed by at most one city and one type (default sort, page 1; `SearchIndexing`); `robots.txt` disallows `/admin`, `/account`, `/internal`, `/api/`, `/my/`, `/inquiry/` and names `Sitemap: {canonical origin}/sitemap.xml`. `/sitemap.xml` (home, search, rentals when present, one search per city, every displayable listing with its modification date, newest 40,000) is served only when indexable.
- Known trade-off, accepted (same as the brokerage site): with `Disallow: /` a compliant crawler never fetches a page and so never reads its `noindex`; a URL linked from elsewhere can still be listed by address alone. Keeping sample listings from being fetched matters more before launch.
- A per-tenant approval flag is not needed while there is one tenant. `Tenant.IndexingApproved` as a fifth condition is deferred to L10, before a second real tenant goes live (D-7).

## 9. Branding (slice B1; admin editing in L11)

**Principle.** One platform stylesheet, `wwwroot/css/search.css`, defines every layout and component rule in terms of CSS custom properties. A tenant supplies values, never rules. The first tenant's values reproduce the Beautiful Day Realty website's approved look ("Timeless Elegance": black header and footer with the logo, ivory page, taupe alternate surface, Cormorant Garamond headings, DM Sans text), so a visitor who clicks "Find Your Home" on the brokerage site lands on a page that plainly belongs to the same firm. The search site does not copy the brokerage site's pages, navigation, hero or photography; it is a search tool in the same dress.

**What is fixed for every tenant** (in `search.css`, an owned copy of the brokerage stylesheet's scale, read once from `BeautifulDayRealty/src/BeautifulDay.Web/wwwroot/css/site.css`): the type scale (`--text-xs` .875rem to `--text-h1`; the search site caps `h1` at `clamp(2.25rem,4vw,3.5rem)` because its pages are tools, not landing pages), spacing steps, radii (2 px controls, 6 px cards), the card shadow, container width 80rem, gutter, breakpoints 48rem / 64rem / 90rem, base element rules (18 px body at line-height 1.65, headings weight 600 at line-height 1.08, `font-synthesis: none`), button shape (min-height 48 px, 600 weight, 2 px radius), focus ring (3 px outline, offset 4 px, inverted on dark bands), error `#A12626` and success `#245B38`, white cards.

**What a tenant supplies** (columns on `Tenant`; hex colours `#RRGGBB`):

| Column | CSS property | `beautifulday` | `demo` |
| --- | --- | --- | --- |
| `BrandBackground` | `--bg` | `#F8F5EF` | `#FFFFFF` |
| `BrandText` | `--text` | `#292929` | `#1F2933` |
| `BrandPrimary` | `--primary` (buttons, links' accent, active states) | `#000000` | `#0B5CAD` |
| `BrandHeader` | `--header-bg` | `#000000` | `#0B5CAD` |
| `BrandFooter` | `--footer-bg` | `#000000` | `#1F2933` |
| `BrandSurfaceAlt` (optional) | `--surface-alt` | `#D6CEC3` | null |
| `BrandHeading` (optional) | `--heading` | `#171717` | null |
| `BrandMuted` (optional) | `--muted` | `#57534E` | null |
| `BrandBorder` (optional) | `--border` | `#807970` | null |
| `FontPair` | `--font-heading`, `--font-body` | `cormorant-dm-sans` | `system` |
| `LogoMedia`, `LogoAlt` | header and footer logo | the brokerage logo; "Beautiful Day Realty" | null (the tenant name is shown as text) |

`BrandPalette` (ported from Storefront `Branding.cs` with its tests, extended) turns the stored values into the final set and is the only thing that writes colours into CSS:

- Parses strictly (`#RRGGBB` only); anything else is rejected.
- Derives what is not stored: `--on-primary`, `--on-header`, `--on-footer` (the tenant's `--bg` when it has at least 4.5:1 against the band, else whichever of white and black contrasts more); `--surface-alt` (background mixed 12 % toward text), `--heading` (= text), `--muted` (text mixed 30 % toward background, then darkened until 4.5:1 on the background), `--border` (text mixed 50 % toward background, at least 3:1 on the background).
- Enforces contrast: text and heading on background 4.5:1; muted on background 4.5:1; primary against background 3:1 and against its on-colour 4.5:1. A stored value that fails falls back to the platform default for that property (black on white family) and the fallback is logged; admin (L11) refuses such a value with the reason before it is stored.
- Output is hex bytes only, formatted by code. No tenant string ever reaches CSS.

**Font pairs** are a platform catalogue, vendored under `wwwroot/fonts`, not uploads:

| Key | Heading | Body | Files |
| --- | --- | --- | --- |
| `system` | `Georgia, 'Times New Roman', serif` | `system-ui, -apple-system, 'Segoe UI', Roboto, Arial, sans-serif` | none |
| `cormorant-dm-sans` | `'Cormorant Garamond', Georgia, serif` | `'DM Sans', Arial, sans-serif` | `cormorant-garamond.woff2` (variable 300 to 700), `dm-sans.woff2` (variable), both SIL OFL, copied with their licence texts from the brokerage repository (the files the owner already approved there). `font-display: swap`. No italic file: the search site sets no italic headings |

An unknown key behaves as `system`. Adding a pair is a platform change (files plus a catalogue entry), never a tenant upload.

**`GET /theme.css`** is a tenant-resolved endpoint returning `text/css`: the `@font-face` rules of the tenant's font pair followed by one `:root { ... }` block of the properties above. The layout links it after `search.css` as `/theme.css?v={hash of the output}` (plus `account=` when resolved by query), with `Cache-Control: public, max-age=31536000, immutable` when the `v` matches and `no-cache` otherwise. Reasons for an endpoint over an inline `<style>`: the L16 content-security policy can forbid inline style outright, and the browser caches it across pages.

**Logo.** A tenant's logo is a `Media` file rendered unaltered, never recoloured, cropped or traced, and only inside the header and footer bands (so a logo made for a dark ground sits on the tenant's dark band). For `beautifulday` the file is a byte-identical copy of the brokerage site's `wwwroot/images/BeautifulDayRealty_logo.webp` (27,652 bytes, SHA-256 `a8716b68f7be2c327e0488ea4d9cedf9e0555d536049107772ba3becbe047272`), kept in this repository at `src/ListingSearch.Web/Data/Seed/tenants/beautifulday/logo.webp` and loaded into the media store once by seed set `beautifulday-brand-1`. Width 140 px, 168 px from 48rem, 120 px below 22.5rem, with intrinsic `width` and `height` attributes, matching the brokerage header.

**Public layout** (every tenant page):

- Skip link. Then, when present, the sample banner (L3) and the Back-to-site bar (L6), above the header.
- **Header band** (`--header-bg`, min-height 5rem, hairline bottom border): logo or tenant name on the left, linking to the search home. On the right: **Search** (the search home; from L7 a second item **Communities** when presets exist) and, when `ParentSiteUrl` is set and no return link is active, a link labelled with `ParentSiteName`. At most three items, so there is no collapsing menu: below 48rem they wrap under the logo.
- **Main** on `--bg`.
- **Footer band** (`--footer-bg`): logo or name; the contact block (each line only when its value is stored); `LicenseText` when stored; then the compliance footer (L5: disclaimers, last updated, Equal Housing mark); then "Powered by {Platform:Name}" only when the name is configured.
- The brokerage name appears in the header (logo alt text or text) and footer on every page, which is also what `RequireBrokerageNameOnEveryPage` needs.

The plain no-tenant responses (section 2.2) and the platform page use `search.css` with the platform defaults (`system` fonts, black on white) and no tenant theme.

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

- Search and detail queries are single indexed queries with projection to card/detail DTOs; counts are a second query. In L16 only the city list (60 seconds per tenant) and the sitemap (15 minutes) are cached; tenant and source lookup caching waits for L10 (D-8).
- Rate limits (per client address; GET only except inquiries): `/search` 60/min, `/listing/*` 120/min, `/sitemap.xml` 10/min, inquiry posts 5 per 10 minutes; `/api/pins` 120/min and sign-in link requests 3 per 15 minutes per email and per IP arrive with their slices.
- Output caching is not used in v1 (pages vary by tenant, query and cookie). Listing photos are served with long cache headers so Cloudflare carries them.

## 13. Failure and edge cases (required behaviour)

- Unknown host or tenant: plain-text 404 `Not found`, no layout (section 2.2). Suspended: 503.
- A tenant whose first sync has not finished: search pages show "Listings are being set up." (the same state as a tenant with no sources); this is what a freshly deployed site shows for its first seconds.
- `?account=` on a custom domain is ignored; a `TenantDomain` row naming a platform host is ignored.
- Bad `returnUrl` (http, IP, localhost, credentials, not allowlisted): silently no button; never an error page, never a redirect.
- Listing removed between results and click: a listing the tenant once had answers 410 "This listing is no longer available" with a link back to the search; an unknown number, or another tenant's, is a 404.
- Sync failure: old data stays up until `MaxDataAgeHours`, then the unavailable notice.
- Tenant with no sources: search pages show "Listings are being set up."
- A consumer cookie from tenant A presented on tenant B: treated as signed out.

## 14. Open questions (listing search)

- Q1. Platform name and neutral platform domain. Not needed for the first tenant (decisions H-2, H-3); `Platform:Name` stays blank and the "Powered by" line hidden until named.
- Q2. **Answered in part:** the MLS is ROAM MLS on the FBS Spark Platform; the ROAM IDX data plan has been requested and is pending. Still open, for FBS/ROAM:
  - Q2a. Does the IDX plan's key carry the **replication** role (local copy, `$top` up to 1000, `replication.sparkapi.com`)? Section 5.5 depends on it.
  - Q2b. May one key serve several participant brokerages through this service, or does each brokerage need its own approval and key? Is a vendor or technology-provider agreement needed for the person operating this service?
  - Q2c. How many requests does the plan include before the $0.0004 overage applies?
- Q3. ROAM's IDX display rules, to fill the section 8 profile. The checklist to get answered from ROAM's rules and regulations (a rule the profile cannot express means a design update first):
  1. Required disclaimer and copyright wording; whether the MLS name or an IDX logo must appear on results, on detail, or on every thumbnail.
  2. Listing brokerage attribution: where, how prominent, and whether the listing agent, a phone number or an email must accompany the office name.
  3. Maximum age of displayed data (refresh interval) and whether a "last updated" time is required.
  4. Whether pending, sold and coming-soon listings may be displayed, and how far back sold may go.
  5. A cap on results per search, and any rule about featuring the tenant's own listings first.
  6. Photos: may they be displayed straight from the vendor's media hosts; any cap on photo count; watermark or alteration rules.
  7. Fields that must not be displayed (and confirmation that the list at the end of section 5.1 covers them).
  8. Seller opt-outs: confirm `InternetEntireListingDisplayYN` and `InternetAddressDisplayYN` are the delivered flags, and whether comment or automated-valuation opt-outs matter (this service has neither feature).
  9. Rules on co-mingling with other sources, on the site's domain or branding (participant's name and licence on every page), and on lead forms attached to other brokers' listings.
  10. Any required approval of the site by ROAM before or after launch.
- Q4. **Answered for the first tenant:** `search.beautifuldayrealty.com`, added by hand as the monsterasp site's domain with a proxied Cloudflare record. Still open for later tenants: by hand per host, or Cloudflare for SaaS.
- Q5. Production map tile provider (needed by L9; OpenStreetMap's own tile servers are for development only).
- Q6. Are consumer accounts and email alerts wanted for the first launch, or deferred? (They are the last slices either way.)
- Q7. Tenant billing/subscriptions for other brokerages: out of scope here; Storefront's tenant billing design is the reference when wanted.

### 5.5 addendum (L10-R): lease frequency

`Sources:{code}:LeaseFrequencyField` names one extra field added to the `$select` list; its value is stored in `Listing.LeaseAmountFrequency` and decides how a rental's price reads (`ListingText.DisplayPrice`). The seeded `roam-refetch-1` set clears the ROAM cursor once so stored rows gain the value. See `L10R_OWN_RENTALS_DESIGN.md` section 2.6.

### 9.x Looks (B2: appearance sync)

A tenant may choose a named look from the platform catalogue `TenantThemes` (`Tenant.ThemeKey`, section 2.1; first preset `beautifulday` / `signature`). Null, `classic` or an unknown key uses the Brand* columns exactly as above. A known look overrides palette, font pair, logos and icons at resolve time and adds shape tokens to `/theme.css` (`--rule`, `--footer-accent`, `--radius-sm`, `--radius-md`, `--heading-weight`, `--heading-tracking`, `--logo-scale`, `--footer-logo-offset`; defaults for all of them live in the first `:root` of `search.css`). Look logos and icons are static files under `wwwroot/brand/{tenant}/{look}/`, so the CSP stays `'self'`. The key is set by `POST /internal/tenants/{key}/appearance` (`APPEARANCE_SYNC_CONTRACT.md`).
