# L10-A: listing area (parish filter) for the ROAM feed, with an owner control in the BDR admin

Design by Fable, 2026-12-10. Two slices: search (RealEstateMLS) works alone with a seed default of four parishes; BDR adds the owner's control.

## 0. Facts
- `CountyOrParish` is `Edm.String`; values like `Terrebonne`, `Lafourche`, `St. Mary` (with period), `East Baton Rouge`. `Assumption` spelling assumed. Feed is not only Louisiana (e.g. `Pike County`).
- Estimate: ~7.5% of listings are in the local parishes → ~2,500 of 33,688; ~13 listing pages instead of 170.
- `in` not verified on Spark; use an `or` chain of `eq` (the shape proven for StandardStatus). `CountyOrParish eq` itself unverified; rehearsal checks it; fallback 2.4.
- ROAM rule 18.2.4 allows limiting by area.

## 1. Decisions
| # | Decision |
|---|---|
| A1 | Server-side `$filter` `(CountyOrParish eq 'A' or CountyOrParish eq 'B')` joined with `and` to the status filter, in both changed-listings and key (reconcile) requests. |
| A2 | Ingest guard too: mapped record whose parish is not in the list is dropped and counted. |
| A3 | Setting = columns on `ListingSource`: `CountyOrParishFilter` (null = everywhere) and `SyncedCountyOrParishFilter` (area the cursor/stored listings are valid for). |
| A4 | Change detection in the sync pass: if the two differ → ignore cursor (full load of new area), delete stored listings outside the new area, force reconcile, then record synced area. |
| A5 | Out-of-area listings hard-deleted by parish (reconcile's half-guard would refuse; soft removal keeps media). |
| A6 | Pending area change makes the source due on the next poll, unless last pass failed (15-min retry applies). |
| A7 | Owner control in BDR admin `/admin/search-area`, calling two token-protected endpoints on the search service. BDR stores nothing. |
| A8 | Dedicated secret: `Internal:SettingsToken` (search) / `Search:SettingsToken` (BDR). |
| A9 | Seed default four parishes on new `roam` row, and once (seed set `roam-area-1`) on an existing row whose filter is blank. |
| A10 | Max 20 parishes. |

## 2. Search service
### 2.1 Schema
`ListingSource`: `public string? CountyOrParishFilter { get; set; }` (comma list, canonical; null/blank = everything) and `public string? SyncedCountyOrParishFilter { get; set; }`. `HasMaxLength(2000)` both. Migration `SourceAreaFilter`: two nullable nvarchar(2000), no data change.

### 2.2 `Listings/AreaFilter.cs` (new, pure)
```csharp
public static class AreaFilter
{
    public const int MaxNames = 20, MaxNameLength = 80;
    public static IReadOnlyList<string> Parse(string? stored);          // split ',', trim, drop blanks
    public static string? Canonical(string? stored);                    // Parse, sort OrdinalIgnoreCase, join ","; null when empty
    public static bool TryNormalize(IEnumerable<string?> names, out string? stored, out string error);
    public static bool Same(string? a, string? b);                      // Canonical equal, OrdinalIgnoreCase
}
```
TryNormalize: trim, collapse inner spaces, drop blanks, de-dup case-insensitively; each 1–80 chars of letters, digits, space, `.`, `-`, `'`; ≤ 20; empty → null. Errors: "Enter up to 20 parishes." / "'{name}' has a character a parish name cannot have."

### 2.3 Requests and provider
- `ListingSourceInfo` gains trailing `IReadOnlyList<string>? CountiesOrParishes = null`; `ListingBatch` gains `int OutOfArea = 0`.
- `ResoRequests.CountyFilter(IEnumerable<string>?)` → `(CountyOrParish eq 'Lafourche' or CountyOrParish eq 'St. Mary')` or null; drop chars outside the 2.2 set and double `'`. `ResoRequests.And(params string?[])` joins non-null with ` and `. ChangedListings/CurrentKeys receive the combined filter via the existing statusFilter parameter.
- `ResoVendorProfile.FiltersByCounty { get; init; } = true;`
- Provider: private `ListingFilter(feed, source)` = And(StatusFilter, FiltersByCounty ? CountyFilter(source.CountiesOrParishes) : null), used in FetchChangedAsync and FetchCurrentKeysAsync. In FetchChangedAsync after the property-type check: list non-empty and record parish null or not in it (OrdinalIgnoreCase) → count outOfArea, skip. Open houses unchanged.

### 2.4 Fallback
If the feed answers 400 for the parish filter, set `FiltersByCounty = false` on the Spark profile; the ingest guard does the work.

### 2.5 ListingSyncService
In SyncSourceAsync: `area = AreaFilter.Parse(filter)`, `areaStored = Canonical(filter)`, `areaChanged = !Same(filter, synced)`; if changed: `cursor = null; lastReconcile = null`. Pass area in ListingSourceInfo; sum OutOfArea.
After the changed stream drains, before the cursor update: (1) if areaChanged && area.Count > 0 → `RemoveOutsideAreaAsync(sourceId, area, ct)`, add to removed. (2) cursor update = one ExecuteUpdate setting `ModificationCursorUtc = started - CursorOverlap`, `SyncedCountyOrParishFilter = areaStored`, and when areaChanged `LastReconcileUtc = null`. A failure in (1) fails the pass with cursor/synced untouched.
RemoveOutsideAreaAsync: loop select up to 200 ids where SourceId == id && (CountyOrParish == null || !names.Contains(CountyOrParish)); ExecuteDeleteAsync on those ids (DB cascades media/open houses); HeartbeatAsync; until none. Command timeout 120 s.
Notes: "The listing area changed; the new area was loaded in full." / "{n} listing(s) outside the area were deleted." / "{n} listing(s) outside the chosen parishes were left out."
SyncAllAsync: also select both columns; `areaDue = !Same(filter, synced) && started is not null && succeeded is not null && succeeded >= started`; `due = force || started is null || intervalElapsed || failedLast || areaDue`.

### 2.6 Endpoints (InternalEndpoints.cs)
Refactor `HasValidToken(ctx, params string[] keys)` (≥ 32 chars, fixed-time compare per key). Existing endpoints keep `Internal:JobToken`. New ones accept `Internal:SettingsToken` or `Internal:JobToken`, else ordinary 404:
- `GET /internal/sources/{code}/area`
- `POST /internal/sources/{code}/area`, body `{"parishes":[...]}` (empty = everywhere), DisableAntiforgery, body ≤ 8 KB.
Both `Cache-Control: no-store`, JSON camelCase:
```json
{ "source": "roam", "everywhere": false, "parishes": ["Assumption","Lafourche","St. Mary","Terrebonne"],
  "pending": true, "running": false, "lastSuccessUtc": "2026-12-10T15:00:00Z", "lastPassFailed": false,
  "listings": 2513, "byParish": [ { "name": "Terrebonne", "listings": 1204 } ] }
```
pending = columns differ; running = SyncLockUtc not null; lastPassFailed = LastError not blank (text not returned); listings = stored not-removed; byParish one entry per chosen parish (zeros included), empty when everywhere. Unknown code or non-ResoWebApi source: 404. Invalid list: 400 `{"error":"<sentence>"}`. POST writes only CountyOrParishFilter; logs one Warning "Source {code}: listing area set to {n} parish(es)" / "set to everywhere".

### 2.7 Seeder, diagnostics, startup, scripts, docs
- Seeder: `public const string LocalParishes = "Assumption,Lafourche,St. Mary,Terrebonne";` new roam row sets it; seed set `roam-area-1`: when roam exists and filter blank, set it; marker recorded either way.
- Diagnostics: source line gains `, area {everywhere|N parishes}` plus ` (change pending)`.
- StartupChecks: warn when `Internal:SettingsToken` set but < 32 chars.
- `scripts/make-server-settings.ps1`: when the server file has no `Internal.SettingsToken`, generate 48 random URL-safe chars and add it (keep existing); also write `.local\server\bdr-search-settings.json` with `{"Search":{"ApiBaseUrl":"https://search.beautifuldayrealty.com","SettingsToken":"..."}}`. Never print values.
- Docs: BUILD_SLICES (L10-A after L10-S), LISTING_SEARCH_DESIGN 5.3/5.5, ARCHITECTURE config table, DEPLOYMENT_RUNBOOK, L10_SWITCHOVER_DESIGN sections 1 and 8 (33,688 statewide).

### 2.8 Tests
First give every record in `Fixtures/roam/property-page1.json` and `property-page2.json` a CountyOrParish from the four parishes.
- AreaFilterTests: canonical order/de-dup; `St. Mary`, `East Baton Rouge` accepted; comma, semicolon, parenthesis, 81 chars refused; 21 names refused; empty → null; Same ignores order/case.
- ResoProviderTests: CountyFilter for one and four names, apostrophe doubled, null for empty; both requests carry `and (CountyOrParish eq ...)` with an area and none without; FiltersByCounty false → no filter, out-of-area counted.
- ResoSyncTests: area with null synced loads then synced = filter with cursor; narrowing (10 stored, 8 out with media) deletes 8 and media, reconcile not blocked by the half rule; widening to null sends no lower ModificationTimestamp bound and synced becomes null; failed changed-area pass leaves cursor/synced; unchanged area sends cursor lower bound.
- SyncTests: pending area makes due before interval; not if last failed < 15 min; not after cap stop.
- InternalEndpointTests: 404 without/wrong/short token; GET shape; POST stores canonical, pending true; bad name 400 nothing written; unknown/sample source 404; job token works; response never contains tokens.
- SeederTests: new roam row has the parishes; blank existing row gets them once; row later set null stays null.
- DiagnosticsTests, GuardTests (area text; no SettingsToken in tracked settings).

## 3. Why BDR pushes to the search service
Admin in the search service would need Identity and L10 foundations; pulling a file from BDR gives no confirmation and adds a dependency. BDR admin page + token endpoint: one sign-in, immediate status. BDR decision S-3 (public pages never call the search service) still holds; a guard enforces it.

## 4. BDR (BeautifulDayRealty)
No migration, no new package.
### 4.1 Config (server appsettings.Local.json only)
`Search:ApiBaseUrl` (https origin, not from owner-editable SiteSettings.SearchBaseUrl), `Search:SettingsToken` (≥ 32), `Search:AreaSource` (default `roam`). New `scripts/make-server-settings.ps1` merges `.local\server\bdr-search-settings.json` (path parameter, default the search repo's `.local\server\bdr-search-settings.json`) into a downloaded BDR server file, keeps other keys, reads back, prints key names only.
### 4.2 `Common/SearchAreaClient.cs`
```csharp
public sealed record SearchAreaParish(string Name, int Listings);
public sealed record SearchAreaStatus(bool Everywhere, IReadOnlyList<string> Parishes, bool Pending, bool Running,
    DateTime? LastSuccessUtc, bool LastPassFailed, int Listings, IReadOnlyList<SearchAreaParish> ByParish);
public sealed record SearchAreaResult(SearchAreaStatus? Status, string? Problem, bool Rejected = false);
public sealed class SearchAreaClient(IHttpClientFactory clients, IConfiguration config, ILogger<SearchAreaClient> log)
{
    public const string HttpClientName = "search-area";
    public static readonly IReadOnlyList<string> LocalParishes = ["Terrebonne", "Lafourche", "St. Mary", "Assumption"];
    public bool IsConfigured { get; }   // https origin (SettingsValidator.IsHttpsOrigin) and token >= 32, read on each use
    public Task<SearchAreaResult> GetAsync(CancellationToken ct = default);
    public Task<SearchAreaResult> SaveAsync(IReadOnlyList<string> parishes, CancellationToken ct = default);
}
```
Program.cs: `AddHttpClient(HttpClientName, c => c.Timeout = 10 s).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })`, `AddSingleton<SearchAreaClient>()`. Token only in `X-Internal-Token`, never logged/rendered. Problems: not configured; "The search site did not answer. Nothing was changed. Try again in a minute." (timeout, network, non-200/400); 400 → service's error with Rejected = true. Read ≤ 64 KB.
### 4.3 `Components/Admin/SearchArea.razor`, route `/admin/search-area`
Like SettingsEdit.razor (AdminLayout, Authorize admin role, AdminPageBase, plain POST form `search-area` with AntiforgeryToken, no script). Add `("/admin/search-area", "Listing area")` to AdminLayout.Links after "Site settings".
Wording: heading "Listing area"; lede "Choose which parishes the home search shows. A smaller area keeps the search fast and focused on your market."; status normal "Showing now: Terrebonne, Lafourche, St. Mary and Assumption. 2,513 listings. Last updated December 10 at 2:15 PM." (Central via SiteTime); everywhere "Showing now: everything the MLS covers. 33,688 listings."; pending "Your change is saved. The search site is loading the new area. A few parishes take a few minutes; everything the MLS covers takes about 20 minutes. Reload this page to check."; failed "The last update from the MLS did not finish. The search site tries again every 15 minutes. If this message is still here tomorrow, tell your web developer."; not configured "This page is not connected to the search site yet. Your web developer needs to add the connection settings on the server." (no form).
Radio legend "Which listings should the search show?", name `Mode`: `local` "Local parishes: Terrebonne, Lafourche, St. Mary and Assumption (recommended)"; `all` "Everything the MLS covers: all of Louisiana, tens of thousands of listings. The first load takes about 20 minutes."; `list` "Only the parishes I list below". Textarea `Parishes`, label "Parishes", hint "One parish per line, spelled the way the MLS spells it, without the word Parish. Examples: St. Mary, East Baton Rouge. Up to 20. Used only with the third choice." Button "Save listing area". Saved: "Saved. The search site is loading the new area. Check back in a few minutes." Table "Listings by parish" (when not everywhere); zero row with nothing pending adds "No listings came back for this name. Check the spelling."
Behavior: preselect `all` when everywhere, `local` when set equals LocalParishes (order/case-insensitive), else `list` with textarea filled. Post: local → LocalParishes, all → empty, list → lines; local checks: ≥ 1 line for list ("Enter at least one parish, or pick one of the other choices."), ≤ 20. Rejected → Errors["Parishes"]; other problem → Errors["Mode"]. Success → RedirectSaved("/admin/search-area").
### 4.4 Tests
SearchAreaAdminTests with a fake handler via ConfigureTestServices(AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => fake)) and UseSetting: anonymous → sign-in; not configured → notice, no form, no request; configured → status shown, correct radio for local/everywhere/custom, request carries token header to configured origin; each choice posts expected JSON; 400 shows sentence and keeps text; timeout/500 shows "did not answer"; token in no body or log; 302 not followed; http:// base counts as not configured. Guards: only SearchArea.razor, SearchAreaClient.cs, Program.cs mention SearchAreaClient/search-area; no SettingsToken in tracked settings; add page to admin a11y list if enumerated. Docs: `docs/S14_LISTING_AREA_DESIGN.md` (pointer to this file), ARCHITECTURE, DEPLOYMENT_RUNBOOK, note under S-3 in S8_SEARCH_LINKS_DESIGN.md.

## 5. Rollout
Rehearsal on a fresh local database; record listings, per-parish counts, requests, minutes, DB size; stop on 400 (apply 2.4) or count < 500 (lower MinListings). Production: fold into L10-S Release A: make-schema (ComplianceProfile + SourceAreaFilter), owner backup + import, publish, cutover with one appsettings.Local.json upload carrying Spark token and Internal:SettingsToken. BDR later: make-server-settings, upload, publish.
Rollback: save previous choice, or `UPDATE ListingSources SET CountyOrParishFilter = NULL WHERE Code = 'roam'`.

## 6. Risks
Plan DB limit unverified (statewide = 550 MB). Unseen parish spellings. Cloudflare may challenge server-to-server calls (then point Search:ApiBaseUrl at the platform host). Two LocalParishes constants must stay equal by hand.
