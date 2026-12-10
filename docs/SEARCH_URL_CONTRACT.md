# Listing search public URL contract

**Contract version: 1** · Status: frozen (slice L3 shipped; changes only as section 1 allows) · Canonical copy: `RealEstateMLS/docs/SEARCH_URL_CONTRACT.md`

This is the complete, public interface of the listing search service. A brokerage website attaches to the service by building links that follow this document, and by nothing else: no API, no script, no iframe, no shared code. Any website in any technology can be a client; a static HTML form is enough.

Client repositories keep a verbatim copy of this file (for the Beautiful Day Realty site: `BeautifulDayRealty/docs/contracts/SEARCH_URL_CONTRACT.md`) and implement the test vectors in section 7 as tests of their own link builder. The executable form on the service side is the `ListingSearch.Contract` library.

## 1. Versioning rules

- Within a version, the contract only **grows**: new optional parameters, new enum values, new paths. Nothing listed here is renamed, removed, or changes meaning.
- Clients must tolerate growth: they send only what they know. The service ignores parameters it does not know.
- A breaking change means a new contract version. The service keeps honouring the previous version's links indefinitely (old links are stored on other people's websites), redirecting to the new form where needed.
- Every change adds a line to the change log (section 8). A copy in a client repo states the version it was copied at; a client is "on version N" when its vectors for N pass.

## 2. Base address

A tenant's search site is reached in one of two forms. A client is configured with a **base URL** and, for the second form, an **account key**.

| Form | Base URL | Account key |
| --- | --- | --- |
| Tenant custom host | `https://search.example-realty.com` | none; `account` must not be sent |
| Platform host | `https://<platform host>` | required; every link carries `account=<key>` |

The base URL is an `https` origin with no path, query or trailing slash.

## 3. Paths

| Page | Path |
| --- | --- |
| Search home | `/` |
| Results | `/search?<query>` |
| Preset (city, neighbourhood, named search) | `/homes/{slug}`; query parameters from section 4 may be appended to refine it |
| Listing detail | `/listing/{listingId}` or `/listing/{listingId}/{address-slug}`. `listingId` is the MLS number; the slug is decorative and optional |

Other paths (`/my/*`, `/api/*`, `/admin`) are not part of the public link contract.

## 4. Query parameters

| Parameter | Value | Meaning |
| --- | --- | --- |
| `q` | text | Free text: city, ZIP, subdivision, street address or MLS number |
| `city`, `zip`, `subdivision`, `parish` | text; comma-separated list allowed | Exact location filters |
| `minPrice`, `maxPrice` | whole dollars | Price range |
| `beds`, `baths` | number | Minimum |
| `type` | `house`, `condo`, `townhouse`, `multi`, `land`, `mobile`, `commercial`, `rental`; comma list | Property type |
| `status` | `active` (default), `pending`, `sold`, `coming`; comma list | Values a source may not display are dropped |
| `minSqft`, `maxSqft`, `minLot`, `maxLot` (acres), `minYear`, `maxYear` | number | Ranges |
| `stories`, `garage` | number | Minimums |
| `features` | `waterfront`, `pool`, `new`, `fenced`, `elevated`; comma list | Feature flags |
| `open` | `1` | Has an upcoming open house |
| `days` | number | Listed within N days |
| `reduced` | `1` | Price reduced |
| `ours` | `1` | The tenant brokerage's own listings |
| `bbox` | `west,south,east,north` | Map bounds |
| `sort` | `newest` (default), `price-asc`, `price-desc`, `sqft-desc`, `beds-desc`, `updated`, `lot-desc`, `year-desc` | Sort order |
| `view` | `list` (default), `grid`, `map` | Layout |
| `page` | 1-based integer | Page size is fixed at 24 |
| `account` | tenant key | Platform-host form only (section 2) |
| `returnUrl` | absolute https URL | Back-to-site link (section 6) |

Service behaviour clients can rely on: unknown parameters are ignored; out-of-range values are clamped; inverted ranges are swapped; a parameter with an empty value is treated as absent. A link therefore never produces an error page because of its query.

## 5. Canonical form

Clients should emit canonical links; the service emits them in `rel=canonical` and on its "Links for your website" page.

1. Parameters appear in the order of the table in section 4, top to bottom, with `account` then `returnUrl` last.
2. Parameters at their default (`status=active`, `sort=newest`, `view=list`, `page=1`) and empty parameters are omitted.
3. Enum values are lower case. Enum lists are de-duplicated and written in the order the values are listed in section 4. Text lists keep the client's order.
4. Values are percent-encoded per RFC 3986 with UTF-8; a space is `%20`, never `+`. The commas separating list items are written literally; a comma inside a value is encoded as `%2C`.
5. With no remaining parameters there is no `?`.

## 6. `returnUrl`

- Optional. When present and accepted, the search site shows a **Back to {site}** link on every page of the visit. It is only ever a link the visitor chooses; the service never redirects to it.
- Must be an absolute `https` URL with a DNS host name; no credentials, no IP addresses, no `localhost`, `.local` or `.internal` hosts, no control characters; at most 2,000 characters before encoding.
- The whole URL is percent-encoded as one value (`:` → `%3A`, `/` → `%2F`, `?` → `%3F`, `&` → `%26`, `=` → `%3D`).
- The tenant may restrict accepted hosts to an allowlist (a listed host also allows its subdomains). A value that is invalid or not allowed is silently ignored: no button, no error.
- Clients normally send the absolute URL of the page the visitor is leaving.

## 7. Test vectors

Base URL `https://search.example.com` unless stated. A client's link builder must produce exactly the output shown; the service's canonicalizer must map the input to the same output.

| # | Input | Canonical link |
| --- | --- | --- |
| 1 | Search home, no parameters | `https://search.example.com/` |
| 2 | Results, no parameters | `https://search.example.com/search` |
| 3 | `city` = Houma | `https://search.example.com/search?city=Houma` |
| 4 | `city` = Bayou Cane; `maxPrice` = 200000 | `https://search.example.com/search?city=Bayou%20Cane&maxPrice=200000` |
| 5 | `maxPrice` = 200000; `city` = Houma, Thibodaux (given in that order, price first) | `https://search.example.com/search?city=Houma,Thibodaux&maxPrice=200000` |
| 6 | `minPrice` = 350000; `maxPrice` = 200000 | `https://search.example.com/search?minPrice=200000&maxPrice=350000` |
| 7 | `beds` = 3; `sort` = newest; `view` = list; `page` = 1 | `https://search.example.com/search?beds=3` |
| 8 | `features` = waterfront; `type` = land, house | `https://search.example.com/search?type=house,land&features=waterfront` |
| 9 | `ours` = 1 | `https://search.example.com/search?ours=1` |
| 10 | `q` = 70360; unknown parameter `foo` = 1 | `https://search.example.com/search?q=70360` |
| 11 | `city` = Houma; platform base `https://platform.example.com`, account key `beautifulday` | `https://platform.example.com/search?city=Houma&account=beautifulday` |
| 12 | `city` = Houma; return URL `https://www.example-realty.com/areas/houma?x=1` | `https://search.example.com/search?city=Houma&returnUrl=https%3A%2F%2Fwww.example-realty.com%2Fareas%2Fhouma%3Fx%3D1` |
| 13 | Search home; return URL `https://www.example-realty.com/` | `https://search.example.com/?returnUrl=https%3A%2F%2Fwww.example-realty.com%2F` |
| 14 | Preset `bayou-cane`; `maxPrice` = 250000 | `https://search.example.com/homes/bayou-cane?maxPrice=250000` |
| 15 | Listing `SAMPLE-000123`, no slug | `https://search.example.com/listing/SAMPLE-000123` |
| 16 | `city` = Houma; platform base and account as in 11; return URL as in 13 | `https://platform.example.com/search?city=Houma&account=beautifulday&returnUrl=https%3A%2F%2Fwww.example-realty.com%2F` |
| 17 | Return URL `http://www.example-realty.com/` (not https) with `city` = Houma | Client: refuse to add it, emit `https://search.example.com/search?city=Houma`. Service: ignore it |

## 8. Change log

| Version | Date | Change |
| --- | --- | --- |
| 1 | 2026-12-08 | First publication, extracted from `LISTING_SEARCH_DESIGN.md` section 4. Frozen when slice L3 shipped `SearchQuery` and its vector tests. Limits the service clamps to (it did not name them before): price 0 to 1,000,000,000; bedrooms and bathrooms 0 to 20; square feet 0 to 100,000; lot 0 to 100,000 acres; year 1700 to 2100; stories 0 to 10; garage 0 to 10; days 1 to 3,650; page 1 to 10,000; text values 200 characters, lists 20 items of 100 characters. A query string also accepts `+` for a space (HTML forms send it); the canonical form never emits it |
| 1 | 2026-12-10 | Clarification: `ours=1` selects listings whose listing office is one the tenant has recorded; while none is recorded the parameter is ignored and left out of the canonical form. |
