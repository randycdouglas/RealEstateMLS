# Listing inquiry intake contract

**Contract version: 1** · Canonical copy: `RealEstateMLS/docs/LEAD_INTAKE_CONTRACT.md` · Verbatim copy: `BeautifulDayRealty/docs/contracts/LEAD_INTAKE_CONTRACT.md`

This is the wire interface between the listing search service (sender) and the brokerage website's inquiry inbox (receiver). A visitor's inquiry about a listing is saved on the search side first, then delivered here with retries. Both repositories commit the same sample payload, `lead-intake-v1.json`, and test against it (`RealEstateMLS/tests/ListingSearch.Tests/Fixtures/lead-intake-v1.json`, `BeautifulDayRealty/tests/BeautifulDay.Tests/Fixtures/lead-intake-v1.json`).

## 1. Request

`POST {IntakeUrl}` with `Content-Type: application/json`, header `X-Internal-Token: <shared token>`, body at most 16 KB (16384 bytes).

- Receiver address for Beautiful Day Realty: `https://www.beautifuldayrealty.com/internal/leads/listing`.
- The token is a dedicated secret of at least 32 characters. The sender keeps it as `Leads:{tenant}:Token`, the receiver as `Leads:IntakeToken`. It is compared in fixed time. It is never logged and never placed in a tracked file.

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

## 2. Fields

| Field | Type | Rules |
| --- | --- | --- |
| `version` | number | Must be `1`. |
| `submissionId` | string | A GUID. The receiver stores one inquiry per value; a repeat is a duplicate, not an error. |
| `createdUtc` | string | ISO 8601 UTC time the visitor sent the form. Informational. |
| `tenant` | string | The sender's tenant key. Informational. |
| `request` | string | `question` or `showing`. Anything else is refused. |
| `name` | string | Required unless `spamReason` is set. Up to 200 characters. |
| `email` | string | Valid address, up to 200 characters. At least one of `email` and `phone` is required. |
| `phone` | string | At least 7 digits; only `0-9 + - ( ) . x` and space. Up to 50 characters. |
| `preferredTime` | string | Optional, up to 200 characters. |
| `message` | string | Up to 4000 characters. The sender requires it for `question`. |
| `consentText` | string | The consent line the visitor saw, stored with the inquiry. |
| `spamReason` | string | Blank, `honeypot`, `fast` or `token`. A non-blank known value means the sender judged the post to be spam. |
| `listing.mlsNumber` | string | Up to 40 characters. |
| `listing.address` | string | Up to 300 characters. Blank when the address is withheld; a withheld address is never sent. |
| `listing.price` | string | Display text, up to 40 characters. |
| `listing.status` | string | Display text, up to 24 characters. |
| `listing.rental` | boolean | True for a rental listing. |
| `listing.url` | string | Absolute https address on the search host. The receiver stores it blank when it is not https, has user information, or is on another host. |

The payload carries only this minimal listing snapshot. It carries nothing about the seller or the listing brokerage's agents. Unknown properties are ignored (the contract only grows within a version).

## 3. Spam

Spam verdicts are delivered flagged, not dropped. The receiver stores a flagged inquiry with status Spam, skips field validation, and sends no mail; the owner can mark it "Not spam" in the inbox.

## 4. Answers

| Answer | Meaning | Sender does |
| --- | --- | --- |
| 200 `{ "id": 123, "duplicate": false }` | Stored (or already stored for this `submissionId`, with `duplicate: true`) | Mark delivered |
| 400 `{ "error": "…" }` | Payload refused | Give up now, record the error |
| 404 | Token wrong or not configured | Retry with backoff |
| 5xx / 503 / timeout | Not ready | Retry with backoff |

Responses carry `Cache-Control: no-store`. A 404 is deliberate: the endpoint does not reveal itself to a caller without the token.

## 5. Receiver behavior (Beautiful Day Realty)

- Stored as a Listing inquiry in the existing inquiry inbox; no agent is assigned; interest is Buy (none for a rental).
- The office notification (and the visitor acknowledgement when switched on) is mailed as for any inquiry. Reply-to is the visitor.
- The source is recorded as `search: /listing/{mlsNumber}`.

## 6. Change log

| Version | Date | Change |
| --- | --- | --- |
| 1 | 2026-12-10 | First version. |
