# Request limits of the Api

The Api limits what a request may cost and how often a caller may make it. None of this needs a WAF. A managed WAF or CDN stays `[OPEN]` on O3, see [the decision record](../decisions/10.11.1-waf-edge-decision-record.md). Set [forwarded headers](forwarded-headers.md) correctly first: the address budgets are keyed on the client address.

## Server limits

Applied by Kestrel before a route runs.

| Limit | Default | Answer |
|---|---|---|
| Request body | the route's own limit, otherwise 1 MiB | 413 `payload_too_large` |
| Request header size / count | 32 KiB / 100 | 431 |
| Time to send the headers | 30 s | connection closed |
| Idle connection | 130 s | connection closed |
| Request body and response data rate | 240 bytes/s after a 5 s grace | connection closed, or 408 |

Every `POST`, `PUT`, `PATCH` and `DELETE` route declares its body limit; a test fails for a route that does not. Reference: [KestrelServerLimits](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.server.kestrel.core.kestrelserverlimits?view=aspnetcore-10.0). A 431 or a timeout is answered by the server itself and carries no error envelope.

The body limit counts the bytes as received, so for a chunked request the chunk framing counts too. A client that sends tiny chunks reaches the limit before its decoded body does.

There is no byte ceiling on responses. Lists are capped at 200 items.

## Request budgets

Fixed windows. A refusal is 429 `rate_limited`, marked retryable, with `Retry-After` in seconds. The value is the whole window, so it is an upper bound.

| Budget | Counts | Partition | Default |
|---|---|---|---|
| `org_read` | authenticated `GET` and `HEAD` | organization; the caller when the request names none or one it may not use | 6000 per 60 s |
| `caller_presign` | upload URL requests, before the permission check | project token, or member | 1200 per 60 s |
| `org_presign` | upload URL requests, before the permission check | organization | 3000 per 60 s |
| `anonymous` | the OpenAPI document | client address | 600 per 60 s |
| `auth_failure` | requests to signed-in routes whose token or session cookie is judged and refused (401), and a 403 or 404 answered to a valid API token | client address | 600 per 60 s |

Sign-in, account link, invitation, CI token exchange, shared report, tracker bug filing (30 new filings and 30 retries per user per hour), development session and operator sign-in keep their own budgets in PostgreSQL (`EVIDGATE__IDENTITY__RATELIMITS__*`), shared by all Api instances. The per-project ingest quota is unchanged. Health and metrics routes are never limited. Operator routes keep their own rules.

The `org_read` default against real use: the web app's busiest reads are status polls (generation run, report job, tracker sync, run cancel), one `GET` every 2 s, so about 30 per minute per open screen plus about 10 per page load. 100 people of one organization polling at once use about 3000 per minute, half the default.

Once an address is over `auth_failure`, every request from it to a signed-in route that presents a credential answers 429 until the window ends, including valid ones. A valid API token that keeps calling a route or project it may not use fills it too and locks out the others behind its address. Behind a shared NAT, raise `AUTHFAILUREPERMITS`. Anonymous and sign-in routes neither count nor are refused, so an old session cookie does not block signing in.

The presign budgets are spent before the permission check: members who may not upload can still use up their own share and part of the organization's (with the defaults, three of them use all of `org_presign`).

Client addresses share at most `MAXADDRESSPARTITIONS` partitions. Two addresses that land in the same one share its budget until the process restarts.
Measured with the default settings: 100 000 distinct addresses in one window held 16 344 partitions and 11.8 MB of managed memory (Debug build, macOS, limiter alone).

Keys are `EVIDGATE__API__INGRESS__*`, listed with their ranges in `infra/config-matrix.json`. They are read at start: change and restart.

## More than one Api instance

The budgets in this table are held in each process. With N instances behind a load balancer a caller can use up to N times each number. Divide the settings by N, or accept the multiplier. The PostgreSQL budgets are not affected.

## Failures

If a budget cannot be checked, `org_read` lets the request through and every other budget answers 503 with `Retry-After`. Log event 1210 names the budget.

## Watch

- `evidgate_ingress_rejected_total{kind,code}`: a rise in `org_read` or `org_presign` means a client loops or the budget is too small for real use. `auth_failure` means refused credentials from one address: a broken CI secret, a guessing attempt, or a valid API token calling what it may not (`api_token.use_denied` in the audit log names it).
- `evidgate_ingress_limit_keys`: partitions held. Addresses share at most `MAXADDRESSPARTITIONS` partitions, and an idle partition is dropped after about 10 s.
