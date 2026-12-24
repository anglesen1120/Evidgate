# Plans and plan assignment

A plan states two monthly ceilings: metered test results (`results`) and AI credit (`ai_credit`, in micro-credit). No plan is seeded. An organization without an assignment keeps the limits it had before.

In the operator console, **Plans and quotas** lists the catalog and each plan's revision history, publishes a revision or a new code, and assigns a plan to one organization. It reads an organization only after you choose it from your live `billing:write` grants; each read is recorded for the tenant. It does not request grants: file those through the API as below. If a command goes unanswered, read the values again before repeating it.

All routes below are on the operator host, need a signed-in operator whose sign-in is at most 15 minutes old (listing plans and reading their revisions need only a session), and have no `/v1` alias.

## Publish a plan

`PUT /internal/operator/plans/{code}`, with `If-Match` naming the current revision id, or the all-zero id for a new code. The body states a label and exactly one limit for each metric:

```json
{"label":"Pilot","limits":[
  {"metric":"results","unit":"result","period":"month","limit":0},
  {"metric":"ai_credit","unit":"micro_credit","period":"month","limit":0}]}
```

A revision never changes; a new publish adds the next one. `412` means someone published first: read `GET /internal/operator/plans/{code}` and send the current id. Publishing changes no organization.

## Assign a plan to an organization

1. File a support grant for the organization with the scope `billing:write` (`POST /internal/operator/support-grants`). A tenant admin of that organization approves it; it lasts 72 hours at most. `project:read` does not allow assignment, and `billing:write` opens no project read.
2. Read `GET /internal/operator/orgs/{o}/plan-assignment` and keep its `ETag` (none while unassigned: use the all-zero id).
3. `PUT` the same path with `If-Match`, an `Idempotency-Key` and `{"plan_revision_id":"…"}`. Replaying the same key returns the first receipt.

The assignment applies to the next request, with the usage of the current month. The stricter of the plan ceiling and the organization's own cap applies, and a zero limit refuses all new use. An assignment grants no AI credit.

| Answer | Meaning |
|---|---|
| `403 no_support_grant` | No live `billing:write` grant for this organization. With an approved grant of any scope, the tenant also gets a refused `support_access` event. |
| `403 sign_in_required` | Sign in again. |
| `409 plan_usage_unreconciled` | First assignment only: the month's counter is above what the ledger and accepted batches account for. Nothing was written; reconcile the usage first. |
| `412` | The assignment changed since it was read. |

## Limits and rollback

- A refusal at a plan ceiling still points the tenant at the quota raise. A raise lifts only the organization's own cap, never a plan ceiling: assign a plan with a higher limit.
- Clearing `EVIDGATE__OPERATOR__DATACONNECTIONSTRING` switches support access off, assignment included.
- To go back, assign the earlier revision again. History is never rewritten, and there is no unassign.
