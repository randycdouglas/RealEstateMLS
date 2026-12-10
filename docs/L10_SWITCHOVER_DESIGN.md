# L10-S: switch the live tenant from sample data to the ROAM MLS feed

Status: design, 2026-12-10 (Fable). Implementer: one pass. Design references: `LISTING_SEARCH_DESIGN.md` (LS) 5.3, 5.5, 8; `ROAM_IDX_RULES.md`; `DEPLOYMENT_RUNBOOK.md`.

**Slice id.** `BUILD_SLICES.md` already uses `L10` for "Admin: platform" (not built). This slice is recorded there as **L10-S (feed switch-over)**. It is the "switch-over without admin" that L17 allows, built as a small configuration-driven switch instead of admin pages or a one-shot seed set, because it must wait for the first load and be reversible. When the admin slice lands, it removes the `Cutover` section and this mechanism.

**No schema change.** This slice adds no migration. The only migration production is missing is `20261210031505_ComplianceProfile` (additive: new columns with defaults).

## 1. Facts this design rests on

- Probe 2026-12-10: replication role confirmed (`$top=1000` keys, `$top=200` listings with `Media` expanded, absolute `@odata.nextLink` with `$skiptoken`). A listing page of 200 is about 1.9 MB and took about 3 s at the feed. Active+Pending is more than 1,000 keys (total unknown, assumed a few thousand).
- The feed covers all of Louisiana and beyond: 33,688 listings statewide (Active+Pending). The first load is limited to the owner's parishes by L10-A (about 2,500 listings), not statewide; see `L10A_LISTING_AREA_DESIGN.md`.
- Probe page of 200: 4,043 media items; 3,869 are images (Photo 3,858, Floor Plan 11), about 19 per listing, max 72. Image hosts: `cdn.photos.sparkplatform.com` (3,696) and `sparkmark-cdn.flexmls.cloud` (173). No `ImageWidth`/`ImageHeight`. Longest image URL 222 characters. Every listing had at least one image.
- Property types on that page: Residential 103, Land 47, Commercial Sale 32, Residential Lease 11, Multifamily 5, Commercial Lease 2. So about 6% are leases.
- Open-house times are UTC (`...Z`); there is no `OpenHouseDate`. `UnitNumber` and `NewConstructionYN` are absent. `TaxAnnualAmount` comes back only as a `@Core.Permissions` annotation (restricted), so it maps to null and its UI stays hidden.
- The production database is reachable **only from the hosted site** (runbook 1.5). The first load therefore cannot run from the dev PC; it runs in-process.
- The production schema was created by importing `.local/schema.sql`, which creates `__EFMigrationsHistory` and records each migration. The live build refuses to start with a pending migration, so the live site running proves the history table is correct. The copy of `.local/schema.sql` on the build PC is stale (three migrations) and must be regenerated.
- The `roam` source row does **not** exist in production yet (the live build predates L17). The first start of this build inserts it, disabled, with the seeded compliance values of section 6.
- Nothing caches tenant or source rows (`TenantResolver` and `TenantSources` read per request), so a subscription change shows on the next request.
- Rate and cost: first load is about N/200 listing requests plus N/1000 key requests plus the open-house pages; for 6,000 listings about 40 to 60 requests. `MaxRequestsPerDay` 2000 and the 600-per-5-minutes spacing are untouched.

## 2. Decisions

| # | Decision | Reason |
| --- | --- | --- |
| S1 | The first load runs **in-process on the host**, through the ordinary sync pipeline, in the background service. | The database is not reachable from outside. Estimated 15 to 40 pages at roughly 10 s each: 5 to 10 minutes. An interrupted load restarts from page 1; rows already stored are skipped by the unchanged-timestamp rule. No checkpointing is built. |
| S2 | The tenant **stays on the sample source until the first ROAM pass has succeeded** and at least `Cutover:MinListings` listings are stored. Then one transaction swaps the subscription. | Visitors never see a half-loaded feed. |
| S3 | The switch is **desired state in configuration** (`Cutover:Tenant`, `Cutover:Source`), applied by `SourceCutover` on every sync cycle. It does nothing while the feed token is missing. | Publishing changes nothing visible; the switch happens when the token is on the server; rollback is the same key pointed back at `sample-houma`. |
| S4 | Recurring sync stays the in-process timer (poll 60 s, source interval 60 min). A **wake ping** from outside requests `/healthz` every 2 hours. Compliance does not depend on the ping: `MaxDataAgeHours` 12 hides listings that are too old. | Shared hosting sleeps idle sites. |
| S5 | Faster recovery: stale lock 30 minutes (was 2 hours); a source whose last started pass did not succeed is retried after 15 minutes instead of the full interval. | A recycle during the first load should cost minutes, not hours. |
| S6 | **Lease listings are not stored** for `roam` (`Sources:roam:ExcludePropertyTypes`). | The site is homes for sale; a lease would show the monthly rent as price. ROAM 18.2.4 permits limiting by property type. Reversible. |
| S7 | Photo hosts are an **allowlist enforced at ingest** (`Sources:roam:MediaHosts`). **No CSP header in this slice** (L16 owns CSP; a D1 test asserts its absence). | L16's `img-src` becomes `'self'` plus these hosts. |
| S8 | `/internal/run/sync` no longer stops when the caller disconnects. | Cloudflare's 100 s limit would cancel a long pass. |
| S9 | The token reaches the server by a **merge script** and a file upload, not by hand-editing JSON. | `appsettings.Local.json` is loaded with `reloadOnChange`; a malformed save can blank the connection string. |

## 3. Configuration

`src/ListingSearch.Web/appsettings.json` (all environments), add:

```json
"Sources": {
  "roam": {
    "Vendor": "Spark",
    "MediaHosts": [ "cdn.photos.sparkplatform.com", "sparkmark-cdn.flexmls.cloud" ],
    "ExcludePropertyTypes": [ "Residential Lease", "Commercial Lease" ]
  }
}
```

`src/ListingSearch.Web/appsettings.Production.json`, add:

```json
"Cutover": { "Tenant": "beautifulday", "Source": "roam", "MinListings": 500 }
```

Server only (`appsettings.Local.json` in the site root, never in git), added with the script of 4.9:

```json
"Sources": { "roam": { "AccessToken": "<the Spark token>" } }
```

| Key | Meaning | Default |
| --- | --- | --- |
| `Cutover:Tenant`, `Cutover:Source` | Tenant key and the source code it should be subscribed to. Both blank: off. | blank |
| `Cutover:MinListings` | Stored, not-removed listings a non-sample target needs before the swap. | 1 |
| `Sources:{code}:MediaHosts` | Exact host names (case-insensitive) a photo URL may use. Empty/absent: any https host. | absent |
| `Sources:{code}:ExcludePropertyTypes` | `PropertyType` values (exact, case-insensitive) not stored. | absent |

Development stays on sample data. To rehearse, set `Cutover__Tenant`, `Cutover__Source` as environment variables for one run (section 8).

## 4. What to build

### 4.1 `src/ListingSearch.Web/Listings/SourceCutover.cs` (new)

```csharp
public enum CutoverState { NotConfigured, TenantMissing, SourceMissing, WaitingForToken, Loading, BelowMinimum, Switched }

public sealed record CutoverStatus(CutoverState State, string? TenantKey, string? SourceCode, int Listings, int MinListings)
{
    public string Describe();   // the text after "cutover: " in /internal/diag, see 4.6
}

public sealed class SourceCutover(IDbContextFactory<SearchDbContext> factory, IConfiguration config, ListingSyncService sync, ILogger<SourceCutover> log)
{
    public Task<CutoverStatus> PeekAsync(CancellationToken ct = default);    // read-only (diag)
    public Task<CutoverStatus> ApplyAsync(CancellationToken ct = default);   // idempotent
    public Task<IReadOnlyList<SyncResult>> RunCycleAsync(bool force, CancellationToken ct = default); // Apply, sync.SyncAllAsync(force), Apply
}
```

Singleton in `Program.cs`. `ApplyAsync`, with an unscoped context (`CreateUnscopedAsync`):

1. Read `Cutover:Tenant` and `Cutover:Source` (trimmed). Either blank: `NotConfigured`, no write.
2. Load the tenant by `Key` and the target source by `Code`. Missing: `TenantMissing` or `SourceMissing`, no write.
3. If the target's `ProviderKind` is `ResoWebApi` and `Sources:{code}:AccessToken` is blank **and** the tenant is not already subscribed to exactly the target: `WaitingForToken`, no write.
4. If the target is not `Enabled`: set `Enabled = true`.
5. If the tenant's `TenantSource` rows are exactly the target: `Switched`; go to step 7.
6. Readiness: `LastSuccessfulSyncUtc` is not null, and (target `IsSample` or count of target listings with `Removed == false` >= `MinListings`).
   - First sync not finished: `Loading`. Synced but too few: `BelowMinimum`. No further write.
   - Ready: in one transaction delete the tenant's other `TenantSource` rows and insert (tenant, target, `Priority` 0) if absent. `Switched`.
7. When `Switched`: set `Enabled = false` on every enabled source that has no `TenantSource` row from any tenant and is not the target.

`PeekAsync` computes the same state with no write. Log one line at **Warning** when the state changes or a write happens ("Cutover: source roam enabled; the first load starts.", "Cutover: tenant beautifulday now shows roam (N listings).", "Cutover: source sample-houma disabled (no tenant subscribes to it)."). Keep the last logged state in a field so an unchanged state logs nothing. No message contains a configuration value other than the tenant key and source codes.

Rollback uses the same code: with `Cutover:Source` = `sample-houma`, step 4 re-enables the sample source, step 6 is immediately ready (it synced before; `MinListings` does not apply to a sample source), the swap happens on the next cycle, and step 7 disables `roam`.

### 4.2 `ListingSyncBackgroundService` and `InternalEndpoints`

- The background loop calls `cutover.RunCycleAsync(force: false, stoppingToken)` instead of `sync.SyncAllAsync`.
- `POST /internal/run/sync` calls `cutover.RunCycleAsync(force: true, lifetime.ApplicationStopping)` (inject `IHostApplicationLifetime`), not `ctx.RequestAborted`. Output format unchanged.

### 4.3 `ListingSyncService`

- `StaleLock` = 30 minutes. Adjust `SyncTests.A_lock_not_refreshed_for_two_hours_is_taken_over`: a lock 10 minutes old is respected, 31 minutes old is taken over.
- New constant `RetryAfterFailure` = 15 minutes. In `SyncAllAsync` also select `LastSuccessfulSyncUtc` and `LastError`. A source is due when: `force`, or never started, or the interval has elapsed, **or** (last started pass did not succeed — `LastSuccessfulSyncUtc` null or earlier than `LastSyncStartedUtc` — and 15 minutes have passed since `LastSyncStartedUtc`, and `LastError` does not start with `FeedRequestCapException`).
- Sum `batch.Excluded` (4.4); when above zero add the note "N listing(s) were left out by the source's property-type rule."

### 4.4 Provider and mapper

`ProviderContracts.cs`: `ListingBatch` gains `int Excluded = 0`.

`ResoWebApiProvider`:

- `Feed` gains `MediaHosts` and `ExcludedTypes` (`HashSet<string>`, `OrdinalIgnoreCase`), read in `FeedFor` from the two array sections (trim, drop blanks).
- `FetchChangedAsync`: pass `feed.MediaHosts` to the mapper; a mapped record whose `PropertyType` is in `ExcludedTypes` is not yielded and is counted in `Excluded`. Collect distinct dropped photo hosts of the pass; when the stream ends and the set is non-empty, log one Warning: "Feed {Source}: photos on hosts outside Sources:{Source}:MediaHosts were left out: {Hosts}."
- The key stream is unchanged; reconcile ignores keys it does not know.

`ResoListingMapper`:

- `MapListing(ResoVendorProfile profile, JsonElement p, IReadOnlySet<string>? mediaHosts = null)`.
- `Result` gains `IReadOnlyList<string> DroppedMediaHosts` (default empty).
- `MapMedia`: after the category and https checks, when `mediaHosts` is non-empty and the URL's host is not in it, skip and record the host.

### 4.5 `Seeder`

- Roam disclaimer: remove the line "Listing data last updated {LastUpdated}." (`ShowLastUpdated` already prints it). Adjust tests asserting the old text.
- Optional contact set `beautifulday-contact-1`, modelled on `ApplyDomainsSetAsync`: reads `Seed:TenantContact:beautifulday:Phone` and `:Email`; recorded only when at least one is non-blank; sets each tenant column only where still blank. No values are added now.

### 4.6 `Diagnostics` (`/internal/diag`)

- Each source line gains: `..., enabled {yes|no}, running {yes|no}` (`running` = `SyncLockUtc` not null).
- When a source has `LastError`: `source {code} error: {LastError}`.
- One line before the source lines: `cutover: {text}` — `not configured`, `{tenant} -> {source}: tenant not found`, `: source not found`, `: waiting for token`, `: loading (N listings so far)`, `: waiting for listings (N of at least M)`, `: switched (N listings)`.

### 4.7 `StartupChecks`

A warning, not a failure, when exactly one of `Cutover:Tenant` and `Cutover:Source` is set.

### 4.8 `.github/workflows/wake.yml` (new)

```yaml
name: wake-search
on:
  schedule:
    - cron: '17 */2 * * *'
  workflow_dispatch:
permissions: {}
jobs:
  wake:
    runs-on: ubuntu-latest
    timeout-minutes: 3
    steps:
      - run: curl -fsS --retry 3 --retry-delay 20 --max-time 60 https://site116128.siteasp.net/healthz
```

### 4.9 Scripts

`scripts/make-server-settings.ps1` (new; pwsh 7). Parameters: `-ServerFile` (default `$HOME\Downloads\appsettings.Local.json`), `-Prompt` (hidden prompt instead of user-secrets), `-Remove` (delete the token key).

1. Read `-ServerFile` with `ConvertFrom-Json -AsHashtable`; stop with a plain message if missing, invalid, or no `ConnectionStrings.Default`.
2. Get the token from user-secrets (`dotnet user-secrets list --project ...`, select the `Sources:roam:AccessToken` line into a variable, never printed) or the hidden prompt. Refuse a token shorter than 20 characters.
3. Set `Sources.roam.AccessToken`, keeping every other key.
4. Write `.local\server\appsettings.Local.json` (git-ignored), UTF-8 without BOM; read back and parse; fail if that fails.
5. Print the output path and top-level key names only, then: "Upload this file to the site root, replacing the old one. Then delete the copy in Downloads."

`scripts/watch-cutover.ps1` (new). Every 60 s requests `https://site116128.siteasp.net/healthz` and `https://site116128.siteasp.net/search?account=beautifulday`; prints time, status, whether the page contains `class="sample-banner"` and `class="listing-card"`. Exits 0 when the banner is gone and cards are present; exits 1 after `-TimeoutMinutes` (default 60).

`scripts/publish-prod.ps1` (change). Before publishing: if `.local\schema.sql` is missing or older than the newest file in `src/ListingSearch.Web/Migrations`, stop with "Run scripts\make-schema.ps1 and import .local\schema.sql in the panel first." `-SkipSchemaCheck` bypasses it.

### 4.10 Documents

- `BUILD_SLICES.md`: add L10-S (scope = section 4, acceptance = section 7) after L17; in L17 point to L10-S.
- `LISTING_SEARCH_DESIGN.md`: 5.3 step 6 (30-minute lock, 15-minute retry); 5.5 configuration table and "Going live".
- `ARCHITECTURE.md` configuration table: `Cutover:*`, the two new `Sources:{code}:*` keys.
- `DEPLOYMENT_RUNBOOK.md`: release note of section 8; rollback of section 9.

## 5. Photo hosts and CSP

- `<img>` loads ROAM photos straight from the `MediaHosts`. Nothing is re-hosted.
- A photo on any other host is not stored; the pass logs the hosts once.
- Tours, documents and videos are never stored (mapper, already built).
- L16 builds the CSP: `img-src 'self'` plus each `MediaHosts` entry.

## 6. Compliance profile for `roam`

Seeded on insert (already in `Seeder`); this slice only removes the duplicate last-updated line. DisplayableStatuses `Active,Pending` (18.3.12); no sold display; MaxDataAgeHours 12 (18.2.5); SyncIntervalMinutes 60; MaxResultsPerSearch 500 (18.3.9); MlsDisplayName `ROAM MLS`; ShowSourceOnListings true (18.3.7); attribution OfficeAndAgent on results, OfficeAgentAndPhone on detail (18.2.12); brokerage name on every page (18.2.7); fair housing mark; last updated; disclaimer with the two 18.3.8 sentences; IsSample false.

## 7. Tests to add

All offline; the fake feed fails any unexpected request. No real token.

`SourceCutoverTests`: (1) not configured, no change; (2) configured, no token: WaitingForToken, roam disabled, tenant on sample; (3) token, one cycle: roam enabled, pass succeeds, tenant on roam only, sample disabled, Switched; (4) MinListings above fixture count: BelowMinimum; (5) first pass fails (500): Loading, still sample; (6) rollback to sample-houma; (7) sample source subscribed by another tenant (`demo`) is not disabled; (8) Apply twice: no change, no new log, no token in logs; (9) unknown tenant / source: missing states.

`SyncTests`: adjusted stale-lock test; failed pass retried after 15 min not before; cap-ended pass not retried early; successful pass waits the interval.

Provider/mapper: photo on a non-allowlisted host dropped and reported once per pass; empty list keeps all https photos; ExcludePropertyTypes leaves those out and counts them; sync note mentions them.

`ProductionCutoverTests` (`ProductionSearchFactory`, fake handler via `AddHttpClient(ResoWebApiProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(...)`, no-op delay; fake token, `Sources:roam:MediaHosts:0` = `photos.example.com`, `Cutover:MinListings` = `3`): (10) no token: sample banner, diag `waiting for token`; (11) token: `/search` shows fixture listings, no sample banner, "Source: ROAM MLS", disclaimer once, last-updated once, `X-Robots-Tag: noindex, nofollow`, diag `switched` and `enabled yes`; (12) diag never contains the token; failed pass shows the error line; (13) `/internal/run/sync` completes when request cancellation fires mid-pass.

Guards: appsettings files contain no `AccessToken`; `wake.yml` has no `secrets.` and only the `siteasp.net` host. `DiagnosticsTests` updated.

## 8. Release and cutover

L10-A: the rehearsal and the first load use the seeded four-parish area (about 13 listing pages), not the 33,688 statewide listings; check that the feed accepts `CountyOrParish eq` (else set `FiltersByCounty` false).

Rehearsal on the build PC: run in Development with `Cutover__Tenant=beautifulday`, `Cutover__Source=roam`, `Cutover__MinListings=500` and the user-secrets token. Record listings stored, leases left out, skipped, dropped hosts, requests, minutes, DB size, screenshots. Stop if > 20 minutes, DB > half the plan limit, or > 2% photos dropped.

Release A (nothing visible changes): build/test; owner backs up DB; `make-schema.ps1` and owner imports `.local\schema.sql`; owner runs `publish-prod.ps1`; smoke test (sample banner still shown, diag `pending: 0`, `cutover: ... waiting for token`).

Cutover: token file uploaded; within about a minute roam is enabled and the first load starts (restart the site if nothing in 5 minutes); `watch-cutover.ps1`; checks of photos, attribution, footer, noindex, no leases. Next day: diag shows hourly successes.

If slow or memory-short: `"PageSize": "100"` under `Sources:roam` in the server file.

## 9. Rollback

- Listings must come down: set `Cutover:Source` to `sample-houma` in `appsettings.Production.json`, publish. ~5 minutes.
- New build misbehaves before the token: redeploy previous build (DB compatible).
- Token withdrawn: `make-server-settings.ps1 -Remove`, upload, and do the first row.
- DB damaged: restore the backup; the feed refills listings.
- Full reload: `UPDATE ListingSources SET ModificationCursorUtc = NULL WHERE Code = 'roam'`.

## 10. The owner's steps

Before (once): confirm ROAM was notified and request the licence agreement; optionally give the office phone and email for the footer.

On the day:

1. In the monsterasp panel, back up the search database.
2. In the panel, import `.local\schema.sql`.
3. Run `.\scripts\publish-prod.ps1`; wait for "Publish finished".
4. In File Manager, download `appsettings.Local.json` from the site's main folder to Downloads.
5. Run `.\scripts\make-server-settings.ps1`; it prints a file path.
6. Upload that file to the site's main folder, replacing the old one. Delete the copy in Downloads.
7. Tell Claude "token uploaded". Within about 15 minutes real listings appear.

## 11. Out of scope

Admin pages, CSP (L16), launch/indexing; other statuses; Details-bag fields; Office/Member replication; sold data; city list length (L7); open houses every pass (reduce later if > 10 pages). **(verify)** on the host: idle timeout, `appsettings.Local.json` reload without restart, DB size limit.
