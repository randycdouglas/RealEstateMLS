# RealEstateMLS architecture (listing search service)

This repository, `github.com/randycdouglas/RealEstateMLS`, holds **one** application: `ListingSearch.Web`, a standalone, multi-tenant, hosted IDX-style listing search. Any brokerage website attaches to it by plain links. Beautiful Day Realty is tenant number one, with no special treatment.

The Beautiful Day Realty marketing website is a **separate application in a separate repository**, `github.com/randycdouglas/BeautifulDayRealty`, with its own solution, database, docs and deployment. The two share no code, no database and no build. They meet only at the public URL contract in `SEARCH_URL_CONTRACT.md`.

Docs in this repository: this file, `LISTING_SEARCH_DESIGN.md` (LS), `SEARCH_URL_CONTRACT.md` (the versioned public contract; the canonical copy lives here), `BUILD_SLICES.md`.

Working agreement: design comes from Fable (these docs), implementation from Sonnet, one slice at a time from `BUILD_SLICES.md`. A slice that needs a design decision not written here stops and asks; it does not invent one.

## 1. Decision: two repositories, two solutions, no shared library

```text
C:\Users\rdouglas\source\repos\
  RealEstateMLS\                   this repo (listing search service)
    RealEstateMLS.slnx
    Directory.Build.props          net10.0, Nullable, ImplicitUsings, TreatWarningsAsErrors
    docs\                          ARCHITECTURE, LISTING_SEARCH_DESIGN, SEARCH_URL_CONTRACT, BUILD_SLICES
    scripts\                       publish-search.ps1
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
| `BrandColor` / `BrandPalette` | `ListingSearch.Web/Common` (tenant colours) | Its own copy | Nothing; each evolves for its own needs. Both port Storefront's unit tests |
| `LeadGuard` (honeypot, timing, limits) | `ListingSearch.Web/Common` | Its own copy | Nothing |
| `IEmailSender`, `SmtpEmailSender` (MailKit), `LogEmailSender`, outbox | `ListingSearch.Web/Common` | Its own copy | Nothing |
| `Slug` | `ListingSearch.Web/Common` | Its own copy | Nothing |

Rules:

- **No shared NuGet package, git submodule, or cross-repo project reference.** Each helper is under 200 lines; a private feed or submodule would cost more than the duplication and would couple two release schedules that should be free.
- The **only** cross-repo obligation is the URL contract. Everything else may diverge.
- When a helper is first written in one repo and later needed in the other, it is copied once with a comment naming its origin, then owned locally.
- Reference source for ported code (read-only): `C:\Users\rdouglas\source\repos\Storefront.Design` (`ReturnLink.cs`, `WebsiteLinks.cs`, `Branding.cs`, `Tenancy.cs`).

## 2. Stack and rendering model

- .NET 10, Blazor Web App template, EF Core 10, SQL Server (LocalDB in development), ASP.NET Core Identity, MailKit. xUnit for tests.
- **Rendering decision (differs from Storefront, deliberately):** public pages are **static server-side rendered** Razor components. No circuit, no SignalR for anonymous visitors. Reasons: crawlable HTML for SEO, every page state is a shareable URL (which is the whole point of a link-out search), no circuit memory per visitor on shared hosting, and it behaves well behind Cloudflare.
  - Search and filter forms are `<form method="get">`. Lead forms are POST with antiforgery (`[SupplyParameterFromForm]`).
  - Small client behaviours (photo gallery, mortgage calculator, map, copy-link, favorite toggle) are vendored JS modules in `wwwroot/js`, loaded per page. No CDN, no npm build step.
  - **Admin areas use `InteractiveServer`** (editing grids, uploads, live previews), on the admin host only.
- Because public pages are static SSR, the tenant is resolved per HTTP request by middleware and read from `HttpContext.Items`. There is no circuit to hand it to. Admin components derive their tenant from the signed-in user's claims, never from a URL.

## 3. Conventions

- **Data access:** `IDbContextFactory<T>`; a short-lived context per operation. `AsNoTracking` for reads. Production gets idempotent SQL scripts (`dotnet ef migrations script --idempotent`), never `Migrate()` at startup in Production. Development migrates and seeds at startup.
- **Unconfirmed facts are data, not code.** Phone, hours, license numbers, mortgage rates, MLS names and disclaimers are stored rows edited in admin. A blank value hides its UI element. No placeholder numbers are ever rendered.
- **Admin host:** `/admin` and `/account` answer only on hosts listed in `Admin:Hosts`; other hosts return 404 for those paths (Storefront rule).
- **Identity:** cookie auth, lockout on, no public registration. First admin is created at startup from `Admin:Email` / `Admin:Password` (user-secrets in dev, host environment in production) when no admin exists. Passwords and keys never live in the repo.
- **Uploads:** images only (jpg, png, webp; magic-byte check; 4 MB cap), stored under `App_Data/media` with random file names so a publish never wipes them, served by a `/media/{name}` endpoint with long cache headers.
- **Public form protection:** antiforgery, `LeadGuard`, and the ASP.NET rate limiter partitioned by client IP (`CF-Connecting-IP` when the request arrives from Cloudflare, else the connection address). Cloudflare Turnstile is a later option, not a v1 dependency.
- **Email:** a lead is saved first, then mailed through a small outbox table drained by a background service. A mail failure never loses a lead.
- **Security headers:** HSTS, `X-Content-Type-Options`, `Referrer-Policy: strict-origin-when-cross-origin`, `frame-ancestors 'none'` (link-out, never framed), and a CSP that allows only self plus the configured map tile host.
- **Hosting:** one monsterasp.net site (IIS, in-process hosting, `web.config` as in Storefront), one SQL Server database, Cloudflare in front. Forwarded headers are trusted for scheme only; the `Host` header is passed through by Cloudflare and is what tenant resolution reads. `/healthz`.
- **Background work on IIS:** the app pool can idle. Timed jobs run in a `BackgroundService` and also behind a token-protected `POST /internal/run/{job}` endpoint, so an external scheduler can wake the app and trigger them.
- **Time:** UTC in the database; displayed in `America/Chicago`.
- **Accessibility:** WCAG AA contrast (enforced for tenant colors by `BrandPalette`), labelled inputs, keyboard-usable gallery and map list fallback.

## 4. Configuration keys

`ConnectionStrings:Default`, `Admin:Hosts`, `Admin:Email`, `Admin:Password`, `Email:*`, `Internal:JobToken`, plus:

| Key | Meaning |
| --- | --- |
| `Platform:Name` | Product name shown on the platform page and admin (placeholder until named) |
| `Tenancy:PlatformHosts` | Hosts that serve any active tenant through `?account=key`; `/` with no key is the platform page |
| `Tenancy:AllowAccountQuery`, `Tenancy:DefaultAccountKey` | Development only: allow `?account=` on any host, and a default tenant when absent |
| `Map:TileUrl`, `Map:Attribution` | Map tile source (see search design 7.3) |
| `Sources:{code}:*` | Feed credentials per listing source; never stored in the database |

## 5. Environments and domains (placeholders until confirmed)

| | Development | Production |
| --- | --- | --- |
| Tenant site | `https://localhost:7102/?account=beautifulday` | `search.<firm domain>` as a tenant custom subdomain |
| Platform + admin | `https://localhost:7102/admin` | `<platform domain>`, `admin.<platform domain>` (unnamed) |
| The brokerage site that links in (other repo) | `https://localhost:7101` | the firm's domain (unconfirmed) |

To try the two together locally, run each from its own folder; the brokerage site's `SearchBaseUrl` setting is `https://localhost:7102` and its `SearchAccountKey` is `beautifulday`. Neither needs the other to build, test or start.

## 6. Testing

- Unit tests for everything pure: `ReturnLink`, `SearchQuery`, `SearchLinks` (including the contract vectors), `BrandPalette`, `LeadGuard`, sync upsert logic, compliance rendering decisions.
- Integration tests with `WebApplicationFactory` against a throwaway LocalDB database per test class: tenant resolution, tenant leak sweep, search filters, lead capture, admin authorization.
- An architecture test asserts that `ListingSearch.Contract` references no EF Core, ASP.NET Core or `ListingSearch.Web` assembly.

## 7. Non-goals (v1)

iframe or JavaScript embeds; VOW (registration-gated sold data); agent-to-agent MLS functions; AVM/home valuation; online payments or booking; tenant billing; multi-language; native apps; anything that belongs on a tenant's own marketing website.
