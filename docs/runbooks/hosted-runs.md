# Hosted runs: stop, cancel, triage and reopen

## 1. Scope and state today

A hosted run is a job that Evidgate's own worker executes. The server side exists (request, claim, job token, two slots per organization, the platform stop switch). **No executor exists**: no process starts or destroys a guest (13.11.1-T5), no egress filter and no runner-minute metering (13.11.1-T11). `EVIDGATE__HOSTED__ADMISSIONENABLED` stays `false` everywhere ([environments](environments.md), "Hosted runs stay off").

Hosted work starts only when **both** switches are open:

| Switch | Where | Fresh deployment | Changed by |
|---|---|---|---|
| `EVIDGATE__HOSTED__ADMISSIONENABLED` | Api configuration | `false` | configuration and restart |
| Hosted execution switch (`public.hosted_execution_switch`, one row for the platform) | database | no row, which means **stopped** | a signed-in operator, `POST /internal/operator/hosted-execution/switch`; no restart |

**Opening the database switch is a required, audited step on every fresh deployment**, next to setting `EVIDGATE__HOSTED__ADMISSIONENABLED=true`. With only the variable set, a hosted run request answers `409 hosted_admission_disabled` and a claim answers no job.

A third limit is not a stop: an organization holds at most `EVIDGATE__HOSTED__CONCURRENTJOBSPERORGANIZATION` (default 2) live hosted jobs, and organizations take turns. Further jobs stay queued and end `unschedulable` after `EVIDGATE__HOSTED__QUEUETIMEOUTSECONDS`.

## 2. Before you run a command

The operator routes live on the operator origin only and are not in the public OpenAPI document ([operator sign-in](operator-sign-in.md)). There is no console screen for this switch. Sign in on the operator origin, then take the cookie header and the `XSRF-TOKEN` cookie value from that browser session. Changing the switch needs a sign-in from the last 15 minutes (`403 sign_in_required` otherwise: sign in again).

```bash
# Operator: OPERATOR_URL is where the operator ingress answers, OPERATOR_ORIGIN its configured https origin.
read -rsp 'operator Cookie header: ' OPERATOR_COOKIE; echo
read -rsp 'operator XSRF-TOKEN: ' OPERATOR_XSRF; echo
export OPERATOR_COOKIE OPERATOR_XSRF
```

The database checks in §4 to §6 are an **emergency owner read** (`evidgate_owner`), the same authorized path as [kill-switch](kill-switch.md) §5.2. Put the password in `PGPASSWORD`, never on a command line, and set `DB_HOST`, `DB_PORT`, `DB_NAME`.

```bash
read -rsp 'evidgate_owner password: ' PGPASSWORD; echo
export PGPASSWORD
```

## 3. Cancel one run

Only a member of the customer's organization with `run:cancel` can do this; Evidgate staff have no such access. If staff must end one customer's run and the customer cannot, use §4, which ends all hosted work.

Set `MEMBER_COOKIE`, `MEMBER_XSRF`, `ORG` (organization id) and `RUN` (run id).

```bash
curl -sS -X POST "$API/v1/runs/$RUN/cancel" \
  -H "Cookie: $MEMBER_COOKIE" -H "X-XSRF-TOKEN: $MEMBER_XSRF" -H "X-Evidgate-Org: $ORG" \
  -H "Idempotency-Key: cancel-$RUN" -H 'Content-Type: application/json' \
  -d '{"reason":"cancelled during an incident"}' -w '%{http_code}\n'
```

`202` means the run is `canceled` now. A worker that holds its job gets `409 job_finished` at its next heartbeat (15 s). A run that was already final also answers `202` and changes nothing.

## 4. Stop all hosted work

### 4.1 Read the switch

```bash
curl -sS "$OPERATOR_URL/internal/operator/hosted-execution/switch" -H "Cookie: $OPERATOR_COOKIE"
```

The answer is `{"state": "open" | "stopped", "reason", "set_by", "at", "version"}`. `version` is `0` while nobody has set it.

### 4.2 Stop

`VERSION` is the number you just read. The reason is 1 to 500 characters and is stored in the platform audit: name the incident, no customer data and no secret.

```bash
curl -sS -X POST "$OPERATOR_URL/internal/operator/hosted-execution/switch" \
  -H "Cookie: $OPERATOR_COOKIE" -H "X-XSRF-TOKEN: $OPERATOR_XSRF" -H "Origin: $OPERATOR_ORIGIN" \
  -H "If-Match: \"$VERSION\"" -H 'Content-Type: application/json' \
  -d '{"state":"stopped","reason":"INC-… stop all hosted work"}'
```

`200` returns the new state and version. `412` means someone changed it first: read again. `428` means `If-Match` is missing.

### 4.3 What happens

| Work | Effect |
|---|---|
| New hosted run requests | `409 hosted_admission_disabled` |
| Claims | answer no job |
| Running jobs | the next heartbeat (15 s) answers `canceled`, reason `hosted_stopped`; the run is `canceled` and can never pass (a run that had already ended keeps its state) |
| A worker that sends no heartbeat | its lease expires (90 s) and the lease sweep (every minute, in the Worker process) cancels the job instead of queueing it again |
| Queued jobs | stay queued; after their queue timeout they end `unschedulable` |
| Evidence already received, and evidence a worker sends before its job ends | kept, as for any canceled run |

The stop waits for claims already in flight (at most 5 s, else `503`: repeat it). When it has answered, no further job starts.

**The guest is not destroyed by this command.** It only tells the worker. Today no executor exists, so there is no guest; when 13.11.1-T5 delivers one, its teardown evidence is part of this check.

**If operator sign-in is unavailable** (identity provider or `evidgate_operator_auth` down), the switch cannot be set. Set `EVIDGATE__HOSTED__ADMISSIONENABLED=false` and restart the Api: that refuses new requests and claims but does **not** end running jobs.

## 5. Check that no hosted lease is open

```bash
psql -h "$DB_HOST" -p "$DB_PORT" -U evidgate_owner -d "$DB_NAME" -v ON_ERROR_STOP=1 \
  -c "select count(*) as live_hosted_leases from public.job_lease where hosted_worker_id is not null and outcome = 'active'" \
  -c "select state, count(*) from public.job where executor = 'hosted' group by state order by state"
```

Stopped means `live_hosted_leases = 0` and no hosted job in `leased` or `running`. Allow about 3 minutes after the stop for silent workers. If a lease is still open after that, check that the Worker process runs.

## 6. Incident triage

Record in the incident (see [incident process](incident-process.md)) the time of the stop, the switch version and what these three reads answer.

What was running, on which worker (ids and times only):

```bash
psql -h "$DB_HOST" -p "$DB_PORT" -U evidgate_owner -d "$DB_NAME" -v ON_ERROR_STOP=1 \
  -c "select l.org_id, j.run_id, l.job_id, l.hosted_worker_id, l.leased_at, l.outcome, j.state
        from public.job_lease l join public.job j on j.org_id = l.org_id and j.id = l.job_id
       where l.hosted_worker_id is not null and l.leased_at > now() - interval '24 hours'
       order by l.leased_at"
```

Who stopped or opened hosted work, and why:

```bash
psql -h "$DB_HOST" -p "$DB_PORT" -U evidgate_owner -d "$DB_NAME" -v ON_ERROR_STOP=1 \
  -c "select action, actor, reason, version, created_at from public.platform_operator_audit
       where action like 'hosted_execution.%' order by created_at desc limit 20"
```

Which jobs the stop ended:

```bash
psql -h "$DB_HOST" -p "$DB_PORT" -U evidgate_owner -d "$DB_NAME" -v ON_ERROR_STOP=1 \
  -c "select org_id, object_id as job_id, created_at from public.audit_log
       where action = 'job.cancel' and metadata->>'reason' = 'hosted_stopped' order by created_at desc limit 100"
```

A job canceled by the lease sweep records the same `job.cancel` row, so this read includes it; its lease shows outcome `released`.

If a worker is suspect, revoke it (`GET /internal/operator/hosted-workers` lists them; `WORKER` is its id). A revoked worker is refused on its next call and its lease ends by expiry.

```bash
curl -sS -X POST "$OPERATOR_URL/internal/operator/hosted-workers/$WORKER/revoke" \
  -H "Cookie: $OPERATOR_COOKIE" -H "X-XSRF-TOKEN: $OPERATOR_XSRF" -H "Origin: $OPERATOR_ORIGIN" \
  -H 'Content-Length: 0' -w '%{http_code}\n'
```

### What evidence may be looked at

- Evidgate staff look at **ids, states, times and audit rows** (the reads above). They do not open a customer's artifacts, logs, traces, events or scripts, and not through the owner database credential either: the owner read exists to stop and to prove the stop.
- A support grant ([operator sign-in](operator-sign-in.md), "Support access") covers the project list or usage totals only, never run evidence.
- The customer reads the evidence of its own runs as usual. A stop or a cancel deletes nothing.
- A suspected exposure follows [breach](breach.md).

## 7. Reopen

Open the switch only when all of these hold, and name them in the reason:

1. The cause is understood and fixed, and the incident record says so.
2. §5 shows no live hosted lease.
3. Every suspect worker is revoked.
4. Guests of the stopped jobs are destroyed. This cannot be checked until 13.11.1-T5 exists; while it does not, there is no guest.
5. Runner minutes of the stopped jobs are reconciled. There is no metering yet (13.11.1-T11), so there is nothing to reconcile.

```bash
curl -sS -X POST "$OPERATOR_URL/internal/operator/hosted-execution/switch" \
  -H "Cookie: $OPERATOR_COOKIE" -H "X-XSRF-TOKEN: $OPERATOR_XSRF" -H "Origin: $OPERATOR_ORIGIN" \
  -H "If-Match: \"$VERSION\"" -H 'Content-Type: application/json' \
  -d '{"state":"open","reason":"INC-… closed: cause fixed, no live lease"}'
```

Queued jobs start again at the next claim. Jobs that the stop canceled are not queued again: the customer requests a new run.

## 8. Drill

Run on 2026-12-26 on the LAN test host against a real PostgreSQL 18 (commit `a94dc789c` with the migration still numbered `0211`; the number is the only difference). All nine command blocks of §3 to §7 ran as written, against the Api test host and the database; the two secret prompts of §2 were replaced by values the drill supplied.

| Step | Observed |
|---|---|
| Fresh deployment | switch `stopped`, version 0; a hosted run request answered `409 hosted_admission_disabled`; opening it answered version 1 |
| Before the stop | two jobs running for one organization, a third claim got no job; one queued run cancelled (§3, `202`); 2 live leases, 5 queued jobs |
| Stop (§4.2) | `200`, `stopped`, version 2; a new request answered `409`; a claim answered no job |
| Worker that sends heartbeats | next heartbeat answered `200 canceled`, reason `hosted_stopped` (sent 80 ms after the stop, not after a 15 s interval) |
| Silent worker | lease expired by hand, then the sweep handler: job `canceled`, lease `released` |
| Check (§5) | 0 live hosted leases; 3 jobs `canceled`, 5 `queued` |
| Triage (§6) | both leases, both switch changes with actor and reason, and both `job.cancel` rows were returned; the revoked worker's next claim answered `401`; the received event and artifact were still there |
| Reopen (§7) | `200`, version 3; the next claim got a queued job, not a canceled one |

**Not covered by the drill.** The operator session was opened directly, not through the identity provider. The customer member used the test sign-in. The sweep handler was called by the drill, so the Worker's one-minute timer was not measured. The hosted worker was a test client: no guest, no executor, no teardown.
