# Design decisions: second revision (2026-12-08)

The first design (`ARCHITECTURE.md`, `LISTING_SEARCH_DESIGN.md` (LS), `SEARCH_URL_CONTRACT.md`, `BUILD_SLICES.md`) was written the morning of 2026-12-08, before anything was hosted. The same day:

- the sibling brokerage site (`BeautifulDayRealty`) was built through its slices S0 to S3, D1 and V1 and deployed, unlaunched, to monsterasp behind Cloudflare, which proved a set of deploy patterns on the real host;
- the owner fixed the first tenant's address (`https://search.beautifuldayrealty.com`) and hosting (a separate monsterasp site in a free subdomain slot, its own database);
- the MLS feed was identified (ROAM MLS on the FBS Spark Platform) and the IDX data plan requested;
- the owner asked to **see** listings soon, in the brokerage site's approved look.

This document records what changed, why, and what was rejected. The other documents state the result; where they and this one differ, they win and this one is corrected.

## Authority order

1. The owner's stated requirements (the four bullets above, and the working agreement).
2. `SEARCH_URL_CONTRACT.md` (public contract; unchanged by this revision).
3. `ARCHITECTURE.md` and `LISTING_SEARCH_DESIGN.md`.
4. `BUILD_SLICES.md` (order and acceptance).
5. ROAM's IDX rules, once in hand, override any display default in LS section 8; a rule the compliance profile cannot express means a design update before code.

The brokerage repository's creative handoff governs **that** site. It reaches this service only as the first tenant's data (decision B-1).

## Hosting

| # | Topic | Decision | Why, and what was rejected |
| --- | --- | --- | --- |
| H-1 | First tenant's address | `https://search.beautifuldayrealty.com` is a `TenantDomain` row (primary) of tenant `beautifulday`, seeded in Production from `Seed:TenantDomains:beautifulday`. It is its own monsterasp site with its own MSSQL database | The owner's decision. It is a tenant host, not a platform host: it serves one tenant with no `account` parameter, which is the contract's "tenant custom host" form and what the brokerage site already stores as `SearchBaseUrl` |
| H-2 | Admin host | **`search-admin.beautifuldayrealty.com`, as a second domain binding on the same monsterasp site** as `search`. If the panel does not allow a second binding on a subdomain-slot site, fall back to **path mode**: `Admin:Hosts` = `["search.beautifuldayrealty.com"]`, admin at `https://search.beautifuldayrealty.com/admin`. The application supports both from L1 (a host may be admin and tenant at once); switching is one line of configuration. Nothing is needed before L10: until then no admin page exists and the admin host answers a plain 404 | A dedicated host keeps the admin sign-in cookie off the public tenant host and keeps `/admin` from existing on an address the public visits, the same separation the brokerage site has with `admin.`. Rejected: **a second subdomain slot for admin** (a slot is an independent website with its own folder and no shared application; it cannot serve this app's admin, and it would spend a free slot). Rejected: **`admin.search.beautifuldayrealty.com`** (a two-level-deep name is not covered by Cloudflare's free Universal SSL certificate, so the proxied host would fail TLS without a paid certificate). Rejected: **`admin.beautifuldayrealty.com`** (it is the brokerage site's admin, a different application and database). Rejected: **admin on the `siteasp.net` address** (bypasses Cloudflare permanently and is not an address to hand to a brokerage). Path mode is the fallback rather than the choice because it puts the platform administrator's session on the public host; acceptable for one tenant, not the shape to grow from |
| H-3 | Platform host | None public for now. `Tenancy:PlatformHosts` in Production holds only the site's own `siteNNNNNN.siteasp.net` address, so a deploy can be checked directly (`/?account=beautifulday`) without Cloudflare or DNS. It is never indexable. When a neutral platform domain exists it is added to `Tenancy:PlatformHosts` and `Admin:Hosts` | With one tenant on its own host nobody needs `?account=`. Inventing `platform.beautifuldayrealty.com` would spend a binding and put a product page under a client's domain. Using the test address as a platform host gives the same "bypass Cloudflare" check the brokerage runbook relies on, with no special case in code |
| H-4 | Host filtering | `AllowedHosts` is `*`; the tenant resolver answers an unknown host with a plain 404 | Tenant domains are data. A static allow-list would need a redeploy per tenant and would disagree with the database |
| H-5 | Canonical origin | Per tenant: `https://` + its primary domain. No site-wide `Site:CanonicalOrigin`, no host redirects in v1 | The brokerage site is one site with one canonical host and an apex to redirect. Here each tenant has its own, and `search.beautifuldayrealty.com` has no second name to redirect. A tenant's secondary domains serve with canonical links to the primary |
| H-6 | Proxy trust, HTTPS, HSTS, data-protection keys, startup checks, `/internal/diag`, schema by idempotent script, Web Deploy profile | Same as the brokerage site, as owned copies (architecture 1.2). HSTS without `includeSubDomains` | Proven on the same host on 2026-12-08. `includeSubDomains` on `search.` would be harmless, but the rule "each application decides only for its own host" is simpler to keep |
| H-7 | Database | A second monsterasp MSSQL database, local access only. Schema from `scripts/make-schema.ps1`, imported in the panel. Never `Migrate()` outside Development | The owner's decision; same constraint as the brokerage database. Sharing the brokerage database was never an option (architecture section 1) |

## Early deploy

| # | Topic | Decision | Why, and what was rejected |
| --- | --- | --- | --- |
| E-1 | Slice order | `S0, L1, B1, L2, L3, L4, D1`, deploy, then `L6`, `L5`, `L7`… (`BUILD_SLICES.md`) | The owner wants to see listings soon. Search and detail on sample data are the smallest thing worth looking at; D1 is the smallest thing that makes it safe online. Compliance (L5) moved after the first deploy because sample listings have no MLS rules to satisfy and the banner says what they are. Back to site (L6) moved before it because the brokerage site's S8 round trip needs it |
| E-2 | Sample data in production | The seeder creates the tenant, its domain, the sample source and the subscription; the **sync pipeline** then loads the sample listings into the production database, exactly as a real feed will | Rejected: seeding listing rows directly, or a SQL data script (a second code path that real data will never use; the point of sample data is to exercise the real one). The sample provider was made a function of the calendar day so it stays bounded however long production runs; the staleness rule is off for it so an idle app pool cannot blank the site |
| E-3 | Seeding | Every environment, every start, insert-missing-only, `SeedSet` markers for anything an administrator may delete (LS 2.4). Built in L1, not retrofitted | The brokerage site had to retrofit this in its D1 and handle a "pre-D1 database" case. Starting with it costs nothing |
| E-4 | Second tenant | `demo` is seeded only in development and tests | It exists to prove isolation and theming. In production it would be reachable only through the test address and would be one more thing to explain |
| E-5 | Indexing | Closed until `Indexing:LaunchApproved` is true **and** the tenant has no sample source, on the tenant's primary host only (LS 8.1) | Two independent locks: the owner's launch decision, and the fact that sample listings must never be indexed whatever the switch says. Launch stays a recorded commit, as on the brokerage site |
| E-6 | What is not in D1 | CSP, rate limiting, sitemap, admin | Each belongs to a later slice (L16, L8, L16, L10) and none is needed to show sample listings safely. D1 does send the three static security headers because they cost one line each |
| E-7 | Deploying | No slice deploys. The owner creates the site and database and approves each deploy; the runbook is the procedure | The owner's standing rule in the sibling repository; kept |

## Architecture

| # | Topic | Decision | Why, and what was rejected |
| --- | --- | --- | --- |
| A-1 | Admin rendering | **Static SSR everywhere, admin included.** No InteractiveServer, no `blazor.web.js` | The first design put admin on InteractiveServer. Since then the sibling site built its whole admin (settings, content, media upload) as static SSR forms on this host, and it works. Dropping the circuit removes the only reason this service would need WebSockets through Cloudflare and IIS, removes circuit memory on shared hosting, and lets the L16 content-security policy forbid inline script outright. Small conveniences (colour preview) are ES modules. **This reverses a first-design decision the owner did not ask to revisit; it is listed under "Needs the owner" for confirmation. It affects nothing before L10** |
| A-2 | Open houses and cursor | Open houses are a separate provider stream; the sync cursor advances only after a fully drained pass, to pass start minus five minutes; polls name both ends of their window (LS 5.2, 5.3) | See F-4. Made now, in L2, so the sample provider and the real one share one pipeline from the start |
| A-3 | Not-found responses | Plain text where no tenant is known; the tenant's branded page where one is | A branded page needs a brand. The brokerage site made the same choice for its admin-only host |

## Branding

| # | Topic | Decision | Why, and what was rejected |
| --- | --- | --- | --- |
| B-1 | How the brokerage look reaches the search site | As **tenant data**: nine colour columns (four optional), a font pair from a platform catalogue, a logo in the media store, applied to one platform stylesheet through `/theme.css` (LS section 9). Built in slice B1, before any search page | The owner wants the first tenant to match the brokerage site's approved look through per-tenant branding. Rejected: **a tenant-specific stylesheet or layout** (the second brokerage would need a developer). Rejected: **sharing the brokerage site's CSS file** (couples two repositories; architecture 1.2). Rejected: **three colours only, as first designed** (cannot express ivory page + taupe surface + near-black headings + muted text value for value; the four optional columns can, and a tenant who leaves them blank gets sound derived values) |
| B-2 | Fonts | A vendored catalogue of pairs, starting with `system` and `cormorant-dm-sans`; the two font files are copied from the brokerage repository | Font files are licensed assets with a performance cost; a catalogue keeps both under platform control. Tenant font upload was rejected for the same reason logos are raster-only: no untrusted font parsing |
| B-3 | Logo | The supplied black-and-silver WebP, byte-identical (hash recorded in LS 9), seeded into the media store, shown only on the black header and footer bands, never altered | The brokerage repository's rule ("preserved exactly") is the owner's requirement for the mark, so it holds here too |
| B-4 | What is deliberately not copied | The brokerage site's navigation, hero, photography, copy, tagline, 5.5rem display headings | The search site is a tool. It shares the dress, not the pages. Brokerage facts that are unconfirmed there (phone, licence line) are blank here too |
| B-5 | Theme delivery | A tenant-resolved `/theme.css` endpoint, cache-busted by a hash | An inline `<style>` block would force `style-src 'unsafe-inline'` or nonces into the L16 policy |

## Listing feed (ROAM MLS on the FBS Spark Platform)

| # | Topic | Decision | Why, and what was rejected |
| --- | --- | --- | --- |
| F-1 | Which API | Spark's **RESO Web API** (`replication.sparkapi.com/Version/3/Reso/OData/`), not the native Spark API | One key serves both. The local schema is already RESO-named (LS D6), and a later MLS on Bridge or Trestle reuses the provider with a new vendor profile. The native API's extras (saved searches, contacts, Flexmls integration) are out of scope |
| F-2 | Replication, not live queries | The feed is copied into local tables on a schedule; search never calls Spark | Already decision D5. Spark's own limits confirm it: ordinary keys return at most 25 records per request, replication keys 1,000, and FBS documents replication as initial load + windowed polling + daily purge, which is LS 5.3 step for step. **This requires the key to carry the replication role; unconfirmed (LS Q2a)** |
| F-3 | Authentication | The non-expiring access token as a bearer header, from configuration only | It is what a data-plan key provides and needs no interactive flow. OAuth/OpenID Connect is for applications acting for a signed-in Flexmls user, which this is not |
| F-4 | Polling shape | Two-ended time windows, no `$orderby`, five-minute overlap, cursor moved only after a complete pass; daily key reconcile is mandatory | FBS's replication guide: always give both timestamps; result indexes are cached about ten minutes per key; default key order makes paging stable; a listing that leaves the IDX set is not signalled, only absent. The first design's "oldest first, advance per batch" assumed an ordering the replication endpoint does not promise |
| F-5 | Photos | Displayed from Spark's media hosts (`MediaMode = RemoteUrl`); nothing downloaded or re-hosted | No photo storage or bandwidth on shared hosting; withdrawn photos vanish at the source; no bulk download traffic against the request budget. Rejected: local copies (tens of gigabytes for a regional MLS, and a compliance duty to purge). To be confirmed against ROAM's rules (LS Q3 item 6) |
| F-6 | Least data | An explicit `$select` list; statuses limited to what may be displayed; private remarks, showing instructions and compensation fields never requested | What is never fetched cannot leak or be displayed by mistake, and it keeps the database small |
| F-7 | Cost control | 60-minute interval, 200-record pages, a spacing delay well under the 1,500 per five minutes limit, a daily request cap, request counts recorded per run | At $0.0004 per request a normal month is a dollar or two; the cap exists for bugs, not for budget |
| F-8 | The demo token | Used only for the L17 probe, from user-secrets, never written anywhere | The owner's instruction. Fixtures are hand-scrubbed, not recorded verbatim |
| F-9 | Blocked | L17 does not start until the key is issued, the replication role is confirmed and ROAM's rules are in hand. The probe (step 1) may be released earlier by the owner | A provider written against guesses would be rewritten. Everything else in the queue is independent of the feed |

## Facts read from the vendor's documentation (sparkplatform.com, 2026-12-08)

Recorded so the L17 implementer knows what was read and what was assumed. Each is re-checked by the probe.

- RESO Web API base for replication keys: `https://replication.sparkapi.com/Version/3/Reso/OData/`; resources include Property, Member, Office, Media, OpenHouse; `$expand=Media,OpenHouse` is shown as an example; JSON responses, XML for `$metadata`.
- Authentication: `Authorization: Bearer <token>` and `Accept: application/json`; the data-plan access token does not expire.
- `$top`: default 10, maximum 25; maximum 1,000 for keys with the replication role.
- Replication keys must use the replication host. Guide: initial load paging by skip token with default `ListingKey` order; incremental polling by `ModificationTimestamp` with both a start and an end; polling about hourly; purge at least daily by comparing all keys; index results cached about ten minutes per key; agent and office display data should come from the account resources.
- Rate limit: IDX keys 1,500 requests per five minutes (other key types 4,000); HTTP 429 when exceeded; every page counts.

Not found in the documentation and therefore **(confirm)** in LS 5.5: the exact next-link form on the RESO endpoint, `Media` fields and resized variants, open-house field names and time zone, the masked-value form, the photo host names, and how many requests the ROAM IDX plan includes.

## Needs the owner

Before the first deploy (D1 can be built meanwhile; S0 to L4 need none of this):

1. **Create the monsterasp site** for `search.beautifuldayrealty.com` in a free subdomain slot: runtime .NET 10, USA datacenter. Note the site id (`siteNNNNNN`) and enable Web Deploy.
2. **Try adding `search-admin.beautifuldayrealty.com` as a second domain on that same site** and say whether the panel allows it (decision H-2). If it does not, confirm path mode (`/admin` on the search host).
3. **Create the second MSSQL database** (`db86xxx`), note its name and server, and check its size limit. The password goes only into the server's `appsettings.Local.json`.
4. **Cloudflare:** proxied DNS records for `search` (and `search-admin` if used), SSL mode Full (strict) as on the main site; the certificate for each name on the monsterasp side.
5. **Approve each deploy** when asked.

Approvals for files and data:

6. **Logo and fonts:** approve using the Beautiful Day Realty logo and the two font files on the search site (copied from the brokerage repository on this machine; nothing is downloaded). Needed by B1.
7. **Leaflet and Leaflet.markercluster download**, and a production **map tile provider** (LS Q5). Needed by L9, not before.
8. **Spark demo token:** when you want the L17 probe run, put the token in user-secrets yourself (`dotnet user-secrets set "Sources:roam:AccessToken" "<token>"` in `src/ListingSearch.Web`). It is never typed into chat or a file.

Questions for FBS / ROAM (LS section 14):

9. Does the ROAM IDX plan's key have the **replication** role? (Q2a; the design depends on it.)
10. How many requests are included before the overage rate? (Q2c)
11. May this service show ROAM listings for other brokerages on the same key, or does each need its own? (Q2b)
12. ROAM's IDX rules and regulations document, for the ten-item checklist in Q3.

Confirmations of decisions taken here:

13. **A-1:** admin pages as plain forms (no live Blazor circuit), like the brokerage site's admin.
14. **E-1:** the first online version shows sample listings without the compliance footer (L5) and without lead forms (L8); it is unlaunched and not indexable.
15. **E-4:** no demo tenant in production.
16. Brokerage facts shown on the search site (phone, email, office address, licence line, lead notification address, the brokerage's ROAM office id) stay blank and hidden until you supply them; they are entered as tenant data, not code.

## Leads (L8, L16; `L8_L16_INQUIRY_HARDENING_DESIGN.md`)

| # | Decision |
|---|---|
| D-1 | A listing inquiry on the search site becomes a lead in the Beautiful Day Realty inbox: the search site posts server to server to a token-protected intake address (`LEAD_INTAKE_CONTRACT.md`). There is no MailKit, SMTP or inbox on the search site. This replaces the earlier plan in BUILD_SLICES L8, ARCHITECTURE 1.2/2/3/4/6 and LS 7.6, written before the brokerage site had its own inbox (S6). |
| D-2 | The search site saves the inquiry locally first and then delivers with retry (the `Leads` table is the queue). A failure never loses a lead. |
| D-3 | A dedicated secret: `Leads:{tenant}:Token` here and `Leads:IntakeToken` there, the same value of at least 32 characters, sent in the header `X-Internal-Token` and compared in fixed time. |
| D-4 | Leads route to the brokerage office only (its notification addresses); no agent is chosen. |
| D-5 | Spam verdicts (honeypot, too fast, bad token) are delivered flagged; the brokerage site stores them as spam without mail so the owner can rescue one. |
| D-6 | One form on the listing page, with a choice of question or showing. No contact form on the search home. |
| D-7 | `Tenant.IndexingApproved` is deferred to L10 (before a second real tenant). |
| D-8 | Tenant and source lookup caching is deferred to L10; L16 caches only the city list (60 seconds) and the sitemap (15 minutes). |

IDX (ROAM_IDX_RULES.md): the form says the request goes to the brokerage and not to the listing brokerage (18.3.16); it never replaces or pushes down the listing attribution (18.2.12, 18.3.4); it says nothing about the seller (18.3.13); the lead carries only a minimal snapshot, and a withheld address is never sent.
