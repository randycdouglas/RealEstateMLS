# L10-R (search) and S15 (brokerage): own-office rentals, rent display, Rentals search link

Design by Fable, 2026-12-10. L10-R ships first; S15 second. Each works alone.

## 0. Findings
- Contract v1 already has `ours=1` (tenant brokerage's own listings); `SearchQuery` parses/serializes it, `SearchFilters` shows an "Our listings" chip, BDR `SearchQueryWriter` emits it. `ListingSearchService.Apply` ignores it; `Tenant` has no office column.
- `Listing.ListOfficeMlsId` is stored (2–9 letters/digits, e.g. `B44051`, `L000050`, `COMP14`).
- `ListingText.Price(price, rental)` appends `/mo` to every rental; "Residential Lease" and "Commercial Lease" both bucket as rental.
- Spark metadata has no standard LeaseAmountFrequency; only custom `Lease_sp_Details_co_Lease_sp_Amount_sp_Frequency` (Edm.String), values unknown.
- `UpsertAsync` skips records with unchanged ModificationTimestamp.
- BDR: Home and Buy already link to search when SearchBaseUrl is set; Rentals has no search link.

## 1. Decisions
| # | Decision |
|---|---|
| R1 | Office filter = existing `ours=1`. No `office=` param, no contract version change. |
| R2 | Office ID is search-side tenant data: `Tenant.OfficeMlsIds` (comma list, ≤ 5). |
| R3 | Owner sets it from a BDR admin page via two token endpoints, reusing `Internal:SettingsToken`. |
| R4 | Lookup: endpoint returns offices in the tenant's stored listings whose name contains the tenant name or a typed term, with listing/rental counts. Typed ID also accepted. |
| R5 | Choice "Our rentals only" / "All rentals in our area" = BDR content block `rentals-search.mode`; absent = all. |
| R6 | No office ID: BDR refuses to save "ours". A `ours=1` link with no IDs: search ignores `ours`, canonical drops it. |
| R7 | IDs set but no matching rentals: search says so and offers "See all rentals in the area". No silent fallback. |
| R8 | Rent display uses the feed field first, narrow fallback (2.6). Field name in config `Sources:roam:LeaseFrequencyField`. |
| R9 | One search migration adds `Tenants.OfficeMlsIds` and `Listings.LeaseAmountFrequency`; seed set refetches once. |
| R10 | BDR Rentals hero gets the search link as primary; "Ask About Rentals" becomes secondary when it shows. |

## 2. L10-R: RealEstateMLS
### 2.1 Migration `TenantOfficeAndLeaseFrequency`
`Tenant.OfficeMlsIds` (`string?`, HasMaxLength(400), doc: marks tenant's own listings for `ours=1`); `Listing.LeaseAmountFrequency` (`string?`, HasMaxLength(40)). Nullable, no data change.
### 2.2 `Listings/OfficeIds.cs` (pure, like AreaFilter)
`MaxIds = 5, MaxLength = 60`; `Parse(string?)` split ',', trim, drop blanks; `TryNormalize(IEnumerable<string?>, out string? stored, out string error)`: trim, drop blanks, de-dup ignoring case, keep order, empty → null; each 1–60 chars of letters, digits, `-`, `_`, `.`. Errors: "Enter up to 5 office IDs." / "'{id}' has a character an office ID cannot have."
### 2.3 Tenant plumbing
`TenantInfo` gains trailing `IReadOnlyList<string>? OfficeMlsIds = null`; TenantResolver passes `OfficeIds.Parse(tenant.OfficeMlsIds)`.
### 2.4 Filter
ListingSearchService: inject TenantAccessor; in Apply when `q.Ours` and tenant has IDs: `Where(x => ids.Contains(x.ListOfficeMlsId!))`; no IDs → no filter. Search.razor: after parse, `if (parsed.Ours && no IDs) parsed = parsed with { Ours = false }` (removes chip/hidden field, fixes canonical). When effective Type is exactly ["rental"]: PageTitle and h1 "Rentals"; counts "No rentals"/"1 rental"/"N rentals"; empty heading "No rentals match your search". Empty results with Ours: heading "{tenant.Name} has no rentals listed right now" (rentals) else "{tenant.Name} has no listings that match right now"; one button to `Urls.Search(_effective with { Ours = false, Page = 1 })`: "See all rentals in the area" / "See all listings"; keep "Clear filters".
### 2.5 Endpoints (InternalEndpoints.cs), accept SettingsToken or JobToken, else 404; no-store; camelCase; unknown tenant 404
- `GET /internal/tenants/{key}/offices?name={optional}`
- `POST /internal/tenants/{key}/offices` body `{"officeIds":["B12345"]}` (empty clears), ≤ 8 KB, DisableAntiforgery. Bad body 400 `{"error":"Send a list of office IDs."}`; invalid ID 400 with TryNormalize sentence, nothing written. Success writes only OfficeMlsIds, one Warning "Tenant {Key}: office IDs set ({Count})".
Response:
```json
{ "tenant": "beautifulday", "officeIds": ["B12345"],
  "configured": [ { "id": "B12345", "name": "Beautiful Day Realty", "listings": 14, "rentals": 3 } ],
  "matchedOn": "Beautiful Day Realty",
  "matches": [ { "id": "B12345", "name": "Beautiful Day Realty", "listings": 14, "rentals": 3 } ] }
```
Counts: `!Removed` listings in enabled sources the tenant subscribes to; rentals = TypeBucket "rental". configured: one per stored ID (zeros included), name = most frequent ListOfficeName or null. matchedOn: `name` query when 3–80 chars after trim/control removal, else Tenant.Name. matches: ListOfficeMlsId not null and ListOfficeName contains matchedOn, grouped by id+name, by listings desc, top 20.
### 2.6 Rent display
Config `Sources:roam:LeaseFrequencyField` = `"Lease_sp_Details_co_Lease_sp_Amount_sp_Frequency"` in appsettings.json (blank/absent = off; server file can blank it). Provider: Feed gains LeaseFrequencyField read in FeedFor; invalid name (not 1–120 letters/digits/underscore, or contains a ResoRequests.ForbiddenFragments entry) throws FeedConfigurationException("Sources:{code}:LeaseFrequencyField is not a field name."); FetchChangedAsync selects `[.. PropertyFields, field]` when set and passes name to mapper. Mapper `MapListing(..., string? leaseFrequencyField = null)` sets `LeaseAmountFrequency = T(field, 40)`. `ListingRecord.LeaseAmountFrequency`; ListingMapper copies it.
ListingText: replace `Price(decimal,bool)` with `public const decimal PerSqFtBelow = 100m; public static string DisplayPrice(decimal price, bool rental, string? propertyType = null, string? leaseFrequency = null)`:
1. Not rental → Price(price).
2. f = lower frequency. Period: `/yr` if contains year/annual/yr; `/mo` month or /mo; `/wk` week; `/day` day/dai/night; else none.
3. statedSqFt = f contains sq/sf/foot. guessedSqFt = not stated && propertyType contains "commercial" && price < 100.
4. Stated sq ft → rate + `/sq ft` + period (`$23/sq ft/yr`); guessed → rate + `/sq ft` plus `/yr` only if field says yearly (`$23/sq ft`), never `/mo`; period known not sq ft → price + period (`$27,600/yr`); frequency blank → price + `/mo`; frequency present unrecognized → price, no suffix. Rate `$23` when whole else two decimals (`$23.50`).
Callers: ListingCardModel and detail model gain `string PriceText`; services project PropertyType and LeaseAmountFrequency; ListingCard.razor and Listing.razor (price and og:title) render PriceText.
### 2.7 Getting values into stored rows
UpsertAsync: skip only when timestamp unchanged AND LeaseAmountFrequency equal. Seeder set `roam-refetch-1` (like ApplyRoamAreaSetAsync): if roam exists set ModificationCursorUtc = null; record marker either way.
### 2.8 Diagnostics
For a source with rentals: `source roam lease frequency: Monthly 41, (blank) 12, Annually 3` over TypeBucket rental && !Removed, top 8.
### 2.9 Docs
SEARCH_URL_CONTRACT.md: version 1; change-log row 2026-12-10 "Clarification: `ours=1` selects listings whose listing office is one the tenant has recorded; while none is recorded the parameter is ignored and left out of the canonical form." BUILD_SLICES (L10-R after L10-A; note under L7), LISTING_SEARCH_DESIGN 5.5, ARCHITECTURE config, DEPLOYMENT_RUNBOOK.
### 2.10 Tests (offline)
OfficeIdsTests (order kept, de-dup, 6 refused, comma/space/quote refused, empty null). OursTests (rows with office "FX-OFF-1" one sale + one rental + others): IDs set → `?ours=1` own sale only; `?type=rental&ours=1` own rental only, canonical keeps both; no IDs (other tenant) → everything, no chip, canonical without ours; IDs but no own rental → "has no rentals listed right now" + link to `/search?type=rental`; case-insensitive. RentalTests: existing unchanged; Commercial Lease 23 "Annually" → `$23/sq ft/yr`; blank → `$23/sq ft`; h1 "Rentals". ListingTextTests theory: every rule row, residential 85 blank → `$85/mo`, 23.5 → `$23.50/sq ft`, "Per Sq Ft/Yr", "Monthly" at 23 commercial → `$23/sq ft`, "Weekly". ResoProviderTests: $select ends with field / omits when blank; bad name throws without calling feed; mapper reads value (add field to two lease records in Fixtures/roam/property-page1.json). ResoSyncTests: unchanged timestamp but new frequency → updated; nothing changed → skipped. SeederTests: roam-refetch-1 nulls cursor once. InternalEndpointTests: 404 no/short token; GET shape/counts; POST stores normalized; bad ID 400 nothing written; unknown tenant 404; name lookup; 2-char name falls back; job token works; no token in response. DiagnosticsTests lease line.

## 3. S15: BeautifulDayRealty (no migration, no package)
### 3.1 `SearchContract/RentalSearch.cs`
```csharp
public static class RentalSearch
{
    public const string ModeKey = "rentals-search.mode", Ours = "ours", All = "all";
    public static bool IsAdminOnlyKey(string key) => key == ModeKey;
    public static string Mode(SiteSnapshot snap) => snap.Block(ModeKey) == Ours ? Ours : All;
    public static string Query(SiteSnapshot snap) => Mode(snap) == Ours ? "type=rental&ours=1" : "type=rental";
}
```
Unit test: strings equal SearchQueryWriter.Write of same fields. Add `!RentalSearch.IsAdminOnlyKey(...)` beside ThemeSettings.IsAdminOnlyKey in ContentGroups.razor (~160) and ContentEdit.razor (~58, ~74).
### 3.2 Rentals.razor
Hero: first `<SearchLink Class="button" Query="@RentalSearch.Query(Snap)">` text "See Our Rentals" (ours) / "Search Rentals" (all); then `<Cta Href="/contact?interest=rentals" Secondary="@hasSearch">Ask About Rentals</Cta>`, `hasSearch = SearchTarget.From(Snap.Settings) is not null`. With address blank output byte-identical (golden rentals.html unchanged). Don't name SearchLinkBuilder in this file.
### 3.3 `Common/SearchOfficeClient.cs`
Like SearchAreaClient but must not reference it by name. Named HttpClient `search-offices` (10 s, AllowAutoRedirect false), AddSingleton. Reads `Search:ApiBaseUrl`, `Search:SettingsToken`, `Search:Tenant` (default `beautifulday`). Token only in X-Internal-Token; read ≤ 64 KB; log only status codes/exception type names.
```csharp
public sealed record SearchOffice(string Id, string? Name, int Listings, int Rentals);
public sealed record SearchOfficeStatus(IReadOnlyList<string> OfficeIds, IReadOnlyList<SearchOffice> Configured, string MatchedOn, IReadOnlyList<SearchOffice> Matches);
public sealed record SearchOfficeResult(SearchOfficeStatus? Status, string? Problem, bool Rejected = false);
public bool IsConfigured { get; }
public Task<SearchOfficeResult> GetAsync(string? name = null, CancellationToken ct = default);
public Task<SearchOfficeResult> SaveAsync(IReadOnlyList<string> officeIds, CancellationToken ct = default);
```
Problem texts same as area client.
### 3.4 `Components/Admin/RentalsSearch.razor`, `/admin/rentals-search`
Skeleton like SearchArea.razor; add `("/admin/rentals-search", "Rentals search")` after "Listing area" in AdminLayout.
Wording: title/h1 "Rentals search"; lede "Choose which rentals visitors see when they use the rentals button on your Rentals page."; no address "No search address is set, so the Rentals page has no rentals button. Set it under Site settings, Listing search."; not connected: client sentence, no form; status with ID "Your office (B12345, Beautiful Day Realty) has 14 listings on the search site right now. 3 are rentals."; zero rentals "Your office has no rentals on the search site right now. With “Our rentals only,” visitors see a short message and a link to all rentals in the area."; ID zero listings "No listings came back for B12345. Check the ID. An office shows here only while it has an active or pending listing in your listing area."; no ID "No office ID is saved yet." Legend "Which rentals should the Rentals page show?" (Mode): `all` "All rentals in our area: every rental on the MLS in your listing area, from any brokerage."; `ours` "Our rentals only: just the rentals listed by your office." Field `OfficeIds` label "Your office's MLS ID", hint "The ID the MLS uses for your office, for example B12345. It is not your license number. Copy it from the table below, or find it in Flexmls under your office profile, or ask ROAM MLS. More than one office: separate the IDs with commas. Needed only for “Our rentals only.”" Button "Save rentals search"; saved "Saved. The Rentals page now uses this choice." Table caption "Offices on the search site matching “{matchedOn}”", columns Office, MLS ID, Listings, Rentals; empty "No office on the search site has a name containing “{matchedOn}”. Try a shorter name." Lookup: separate GET form, field `find` "Look up an office by name", button "Look up", read via [SupplyParameterFromQuery], pass to GetAsync.
Save: parse IDs split on commas/whitespace, ≤ 5 ("Enter no more than 5 office IDs."); ours with no ID → Errors["OfficeIds"] "Enter your office's MLS ID, or choose All rentals in our area."; SaveAsync(ids): Rejected → Errors["OfficeIds"], other → Errors["Mode"], stop; then upsert block, Content.Invalidate(), RedirectSaved.
### 3.5 Tests
SearchPagesTests: `/rentals` in "exactly one search link"; address set mode absent → href `https://search.example.com/search?type=rental&returnUrl=https%3A%2F%2Fwww.example-realty.com%2Frentals`, text "Search Rentals", "Ask About Rentals" has button--secondary; ours → `type=rental&ours=1`, "See Our Rentals"; garbage → all; account key → `&account=` after query; blank → contact not secondary. RentalsSearchAdminTests (like SearchArea tests, FakeSearchHandler): anonymous → sign-in; not configured; GET status/table/radio; `?find=Bayou` sends name=Bayou; save ours with ID posts `{"officeIds":["B12345"]}` with token to `/internal/tenants/beautifulday/offices` and stores block; ours without ID refused, no request; 400 sentence, nothing stored; 500/timeout "did not answer"; all stores all; token in no body/log. Guards: only RentalsSearch.razor, SearchOfficeClient.cs, Program.cs mention SearchOfficeClient; `rentals-search.mode` not in /admin/content; classic golden /rentals unchanged. A11y: add /admin/rentals-search to AdminAccessibilityTests; /rentals with address set to SearchAccessibilityTests.
### 3.6 Docs
contracts/SEARCH_URL_CONTRACT.md same change-log row; new docs/S15_RENTALS_SEARCH_DESIGN.md (pointer to this file); S8_SEARCH_LINKS_DESIGN.md 5.2 table + S-3 note; ARCHITECTURE (Search:Tenant); DEPLOYMENT_RUNBOOK.

## 5. Release
Rehearse L10-R locally (fresh DB, cutover env vars, user-secrets token); confirm first pass succeeds with the lease field; inspect `SELECT PropertyType, LeaseAmountFrequency, COUNT(*), MIN(ListPrice), MAX(ListPrice) FROM Listings WHERE TypeBucket='rental' GROUP BY ...`; if 400, ship with field blank. Search: backup, make-schema + import, publish; refetch within an hour. BDR: publish; Admin → Rentals search: pick office ID, choose, save.
Rollback: blank LeaseFrequencyField in server file; save blank ID with "All".

## 6. Risks
Lease field unverified; commercial ≥ 100 with blank frequency still `/mo`; price filters mix rates with rents; office lookup needs a stored listing; Rentals page copy talks about short stays.
