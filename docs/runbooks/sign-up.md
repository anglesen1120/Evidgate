# Self-service sign-up

A person with a Google account and no invitation accepts the terms and the privacy notice, and gets one workspace, a first project and the free plan. Sign-up is **shut** until all of section 1 holds.

## 1. Before opening

| Condition | How | If missing |
|---|---|---|
| Released documents | Add one entry per document and language to `src/Modules/Evidgate.Modules.Identity/SignUp/released-documents.json` (`document` `terms` or `privacy`, `version`, `language` `vi` or `en`, `sha256` of the approved file) and ship the image. Only a file that `docs/compliance/manifest.yaml` marks `approved` may be listed. A new version replaces the old one. | `403 sign_up_closed` |
| Free plan | Publish a plan under the code `EVIDGATE__SIGNUP__FREEPLANCODE` (default `free`), see [plan assignment](plan-assignment.md). Changing the plan later does not move workspaces already made. Its AI credit limit is granted to each new workspace once, at sign-up (0 grants none); nothing refills it. Every organization shares one daily AI spend cap, so keep `max_per_day` times this limit well below it. | `403 sign_up_closed` |
| Switch | Open it, section 2. No row means shut. | `403 sign_up_closed` |

The shipped list is empty, so sign-up stays shut in every environment until counsel approves the documents.

## 2. Open, close and set the ceilings

Operator origin only, not in the public OpenAPI document; set up the cookie and antiforgery values as in [hosted runs](hosted-runs.md) section 2. A change needs a sign-in from the last 15 minutes.

```bash
curl -sS "$OPERATOR_URL/internal/operator/sign-up/switch" -H "Cookie: $OPERATOR_COOKIE"
```

The answer is `{"state": "open" | "closed", "max_total", "max_per_day", "reason", "set_by", "at", "version"}`; `version` is `0` while nobody has set it.

```bash
# VERSION is the number you just read.
curl -sS -X POST "$OPERATOR_URL/internal/operator/sign-up/switch" \
  -H "Cookie: $OPERATOR_COOKIE" -H "X-XSRF-TOKEN: $OPERATOR_XSRF" -H "Origin: $OPERATOR_ORIGIN" \
  -H "If-Match: \"$VERSION\"" -H 'Content-Type: application/json' \
  -d '{"state":"open","max_total":50,"max_per_day":10,"reason":"pilot wave 1"}'
```

`max_total` counts every self-made workspace there is; `max_per_day` counts those of the last 24 hours. Both run from 0 to 100000. The reason is stored in the platform audit: no customer data and no secret. `412` means someone changed it first: read and repeat.

Closing stops new workspaces at once, including sign-ups already on Google's page. It does not touch workspaces or sessions that exist.

## 3. What a person sees when refused

`sign_up_closed` (switch, documents or plan), `sign_up_full` (a ceiling), `acceptance_required`, `acceptance_outdated`, `sign_up_email_unverified`, `account_disabled`. No answer says whether an address is known. A refusal writes no row.

The counter `evidgate_sign_ups_total` has one label, `outcome`. `plan_missing` means the switch is open but no plan has the configured code: publish it or close the switch.

## 4. Finding self-made workspaces

The console's tenants page marks them (`self_signed_up` in the directory answer). Each has one `legal_acceptance` row per accepted document; the rows are append-only and hold no IP address.
