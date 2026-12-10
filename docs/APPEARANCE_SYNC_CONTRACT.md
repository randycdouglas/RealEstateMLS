# Appearance sync contract

Design: `B2_S17_APPEARANCE_SYNC_DESIGN.md`. Sender: the brokerage website (S17). Receiver: the listing search service (B2).

Only the theme key travels: `{ "theme": "signature" }`. The shared vocabulary is `classic` and `signature`; the search site holds the colors, fonts, logos and shape for each key in its own catalogue (`TenantThemes`), so no color or file name is ever sent.

## Request

`POST {Search:ApiBaseUrl}/internal/tenants/{key}/appearance`, header `X-Internal-Token` equal to `Internal:SettingsToken` or `Internal:JobToken` (at least 32 characters, fixed-time comparison); anything else is the ordinary 404. Body at most 8 KB. The theme is trimmed, lower-cased and must match `^[a-z0-9-]{1,50}$`.

`GET` on the same path returns the same 200 body (diagnostics and tests).

## Responses

| Status | Body |
|---|---|
| 200 | `{ "tenant": "beautifulday", "theme": "signature", "known": ["classic","signature"] }` |
| 400 | `{ "error": "The search site does not have a look called 'x'." }` (malformed, or not in the tenant's known list) |
| 404 | unknown tenant, or missing or wrong token |

Every response is `Cache-Control: no-store`. The call is idempotent. The search site logs one Warning: `Tenant {Key}: appearance set to {Theme}`.

## What the search site does with it

`Tenant.ThemeKey` stores the key. Null, `classic` or an unknown key uses the tenant's own brand columns exactly as before. A known preset replaces palette, font pair, header and footer logos, favicon, touch icon and shape (rule color, footer accent, radius, heading weight and tracking, logo scale) at resolve time, so switching back is lossless. `/internal/diag` shows `appearance {tenant}: {theme}`.

Rollback: choose Classic on the brokerage site, or `UPDATE Tenants SET ThemeKey = NULL WHERE [Key]='beautifulday'`.
