# Repository Guidelines

## Project Overview

Evidgate collects automated test results (web, API, mobile, unit) from customer CI or agents, keeps them as immutable evidence bound to exact builds, and turns that evidence into a release decision (PASS / FAIL / INCONCLUSIVE) through versioned policies. It adds **safe healing**: repairing test mechanics (for example a changed locator) without changing test intent, shadow first, never hiding a product bug.

**Current state (2026-11-22).** Stack decided in DECISIONS CR-D-1 (§4). Task-level execution state lives in `STATUS.md` (§1 snapshot, §2 done, §5 ready next) and `docs/status-carried.md` (blocked / carried items, formerly STATUS §6), not here.

- Landed on `wave/2026-11-20b` (through #1315, `4750af76`; not yet merged to `develop`, which is at #1050, `14c0a210`; recount S655 with the S189 method from the merged PRs after #1206, STATUS §2 and §1 Resume; base 244 / 243.5 plus 5 tasks / 4.0 d: 03.1.4-T2, 03.5.1-T1, 03.6.1-T1, 02.4.3-T2, 07.5.1-T2): 248 of 673 planned tasks = 246.5 of 729.75 raw person-days (≈36.8 % of tasks, ≈33.8 % of effort); 425 tasks / 483.25 d remain (13.2.2-T1 credit withdrawn after the recount: its Done-when test does not exist). 49 parent tasks are partial and carry no credit (list in STATUS §2).
- Landed by CR-D-2 phase (tasks / landed person-days, of the phase's planned raw): G1 154 / 160.75 of 291.75 · G2 76 / 68.5 of 206 · G3 5 / 4.5 of 110.75 · G4 13 / 12.75 of 121.25.
- Landed by area plan (tasks / planned): 01 49/55 · 02 34/49 · 03 13/40 · 04 30/54 · 05 27/54 · 06 16/36 · 07 14/42 · 08 1/69 · 09 33/85 · 10 7/54 · 11 13/51 · 12 5/30 · 13 6/54.
- S698 plan realign (2026-11-27, D-REALIGN, D-NO-GITHUB, owner rounds 1–3): plan totals are now 738 tasks / 812.75 raw / 975.3 buffered person-days (`plan_graph.py` on the S698 head: errors 0, 218 stories; by phase G1 333.75 · G2 261.5 · G3 110.75 · G4 106.75, and after D-POST-MVP (S715, 09.3.1-T10 and 11.7.1-T1 G4 → G2) G2 264.5 · G4 103.75; round 3 adds Epic 13.12 operator admin console, 26.0 d). 14 task ids are removed and listed in `plans/removed-scope.md`; five of them had landed (02.4.1-T1/T2/T4, 02.4.3-T1/T2, 5.5 d), so they leave both landed and planned: 243 of 738 tasks = 241.0 of 812.75 raw person-days (≈32.9 % of tasks, ≈29.7 % of effort); 495 tasks / 571.75 d remain; G1 152 / 157.75 · G2 73 / 66.0 (G3, G4 unchanged). Epic 02.11 deletes their landed code.
- Delivered substrate: M1 foundation (toolchain pins, contracts pipeline + generated SDK drift gate, CI running `scripts/verify.sh`, dev stack, licence/SBOM/action-pin gates) and the Stage A waves (FORCE-RLS tenancy, orgs/projects/memberships, permissions, audit chain, CI tokens).
- Delivered modules (S173-S367 additions after the S189 list): catalog case/suite identity and revisions (03.1.1/03.1.3/03.2.1, taxonomy 03.1.4-T1, fixture revisions 03.3.1-T1), runs manifest upload (05.1.1), the run reconciler with evidence revisions and the freeze seam (05.3.2-T1/T2/T5), run cancel (05.4.1-T1–T3) and release tables with digest binding (05.6.1-T1/T2), evidence upload + safe parsing (06.1/06.3.1–06.3.2), artifact sensitivity (06.2.1-T1), async secret scan (06.2.3-T1), retention policy (06.4.1-T1), the pytest/JUnit report path (04.4.1-T1/T3–T6), policy revisions and waiver/quarantine lifecycles (07.1.1/07.3.1), the evaluator core and handler (07.2.1, 07.2.2-T1/T3/T4), the run decision route (07.5.2-T1) and the CLI `gate` command with spool (07.6.1-T2), the usage ledger, price table, roll-up, quota gate and summary read (12.3.1-T1/T3–T6, 04.8.1-T1, 04.1.2-T1), sessions with list/revoke/revoke-all/logout, the admin end-all-sessions route and the cleanup sweep (02.3.2-T1/T2/T3), member removal guard (02.1.2-T3), project API tokens (02.4.4-T1), the definer review (11.2.1-T7), and the Angular 22 web app with scaffold, app shell, shared state components, generated-SDK data layer, run detail timeline (09.3.1-T2), quota and retention settings (09.7.1-T5/T11), API tokens screen (09.7.2-T1) a11y/i18n QA (09.8.1-T2/T4) and the healing availability page with per-scope switch controls (09.5.2-T3.1, a partial parent, uncounted), and, since the S337 recount, stale-epoch events (04.1.2-T2), the artifact state guard (06.1.3-T1), the producer status table (09.3.1-T6), and the metrics catalogue (10.3.1-T3).
- Migrations `0001`–`0121` are contiguous; highest is `0121_catalog_template_key_reuse_guard.sql`, the next free number is `0122`.
- Not yet started: plan 08 (safe healing/learning) has only 08.6.3-T1 (the healing kill switch) plus the partial 08.5.1-T1.1/T1.2 (gateway table, T1.3–T1.7 open, not counted); plan 12 (pilot/commercial) has only the usage tasks 12.3.1-T1/T3–T6 (12.3.1-T2, 12.4.1-T2/T3 and 12.2.1-T2 are partial).
- Not yet inside started areas: 07 evaluator remainder (07.2.2-T2 matrix and fixtures, partial), waiver/quarantine effects + expiry (07.3.2), flaky detection (07.4), late evidence (07.5.1), release decision aggregation (07.5.3, 07.5.4), webhooks and CI delivery beyond the CLI gate (07.6.2, 07.6.3; 07.6.1-T1 removed by D-NO-GITHUB); 06 redaction (06.2.2-T1 partial) and the isolated viewer (06.3.3–06.3.4); most web product screens; real `platform_operator` auth (02.8.1).
- Local gate: `scripts/verify.sh` (`--stage` for partial runs); estimates, buffer and roll-up: `plans/00-overview.md` §14.

## Where things are

| Path | Content |
|---|---|
| `DECISIONS.md` | Name, locked architecture (A1–A10), stack + versions (§4), safe-healing rules (§5), verified facts (§6), open owner decisions (§8), review deltas vs the source (§9) |
| `RECOMMENDATIONS.md` | Working recommendations for open decisions (O1–O10) and plan §11 questions; not decisions |
| `plans/00-overview.md` | Shared contracts: glossary, milestones, architecture, IDs, state machines, API, NFRs, feature-plan process, estimate roll-up |
| `plans/01`–`13` | High-level area plans (epics → stories → tasks with sizes); 673 tasks, 729.75 raw / 875.7 buffered person-days (00 §14; story 09.10.1 added 13 tasks / 23 d on 2026-11-22; story 13.2.2 added 8 tasks / 9.5 d on 2026-10-26, task 02.3.2-T3 added 0.5 d on 2026-10-28, tasks 01.2.1-T6 and 01.2.1-T7 added 1 d each on 2026-10-30, task 05.3.2-T6 added 0.5 d on 2026-10-31, task 04.2.2-T3 added 1 d on 2026-11-02). `13-product-phases.md` is the CR-D-2 master plan (authoring, script generation, element memory, drift classification); the Milestone column in every plan holds the CR-D-2 phase G1–G4 (13 §4.4) |
| `plans/open-items/` | Register of every `[OPEN]`/⚠️ with a recommended default, the information needed and the task it must precede |
| `plans/features/` | TL review + binding rulings (`README.md` §3, T1–T101), findings registers (`REVIEW-2026-09-25.md` plans; `REVIEW-2026-10-29.md` code-review fix register, **P0 rows fixed before new feature work**), one detailed feature plan per story in `<NN>-<area>/` (00 §12) |
| `docs/source/` | Original Vietnamese system design (working name "ReleaseHub") and its .docx |
| `docs/status-carried.md` | Live blocked / carried items table (moved verbatim from STATUS §6 on 2026-10-28); add new carried rows at the end, cite rows by title |
| `docs/status-archive.md` | Delivered waves (old STATUS §3-§4) and closed carried rows, moved verbatim and never edited |
| `docs/phase-review-archive.md` | Closed owner-review rows moved verbatim from `docs/phase-review.md` (S127) — only the State cell records the closing outcome — and never edited afterwards; a row moves here in the commit that closes it |

## Authority and editing rules

- Precedence: `DECISIONS.md` (why, facts) and `plans/00-overview.md` (contracts) win over `plans/01`–`13`; a feature plan refines, never silently contradicts, its area plan.
- A contract change goes to 00 first and is logged in 00 §15; then affected plans are updated.
- Plan files are **English**. The owner often writes Vietnamese in chat.
- Legend in every file: ✅ verified with a link · ⚠️ unverified · `[INFERENCE]` · `[DECISION]` · `[OPEN]`. Never state an external fact (version, price, law, API behaviour) without a source or a ⚠️.
- Estimates: XS 0.25 · S 0.5 · M 1 · L 2 · XL 3 person-days; epic totals equal the sum of task rows; each plan adds +20 % buffer; the roll-up is 00 §14. Re-check sums after every edit.
- IDs: stories `NN.E.S`, tasks `NN.E.S-Tn` where `NN.E.S` is the story the row sits under; reference stories/tasks, not page numbers. Every referenced id must exist.
- Owner decisions (DECISIONS §8): O1 decided 2026-10-02 (interviews waived; pilot profile `docs/decisions/O1-pilot-profile.md`), O2 decided (the owner alone; delivery order `plans/features/SOLO-PATH.md`, reviews from the spec package), O4 decided (Evidgate-provided AI credit via an Evidgate gateway, 08.5.5), O10 decided (a), O8 decided (milestones are sequence + exit gates). O3 (cloud provider) deferred to after the Stage B decision point and before any real customer data. Playwright is the UI engine; customer CI is per-project input. Every remaining `[OPEN]`/⚠️ has a recommendation in `plans/open-items/`.

## Planned stack (DECISIONS §4)

Server/worker: .NET 10 LTS · ASP.NET Core minimal APIs · CQRS (`Mediator` 3, EF Core 10 write model, Dapper read model) · PostgreSQL 18 (RLS, FORCE) · DbUp + plain SQL migrations · own transactional outbox + task queue (`SKIP LOCKED`), own lease tables for runner jobs · OpenTelemetry · xUnit v3, Shouldly, Testcontainers. Web: Angular 22 (standalone, zoneless, signals) + `@ngrx/signals` · Vitest, Playwright. Customer-side CLI/adapters/agent: Node.js 26 LTS · TypeScript 6.0 · npm workspaces. S3 API. Contract-first: OpenAPI 3.1 + JSON Schema in `contracts/`. Code rules: 00 §5.5 (CQRS), [`docs/engineering/ui-rules.md`](docs/engineering/ui-rules.md) §Angular rules for UI work (the binding text of 00 §5.6), §5.7 (performance/security).

## Invariants code must keep

- Every business row has `org_id`; composite tenant FKs; one explicit transaction per request with `SET LOCAL evidgate.org_id`; app role never owner/BYPASSRLS.
- Completeness, outcome and decision are separate fields; missing evidence never yields PASS.
- Manifests, revisions, evaluations are immutable; late evidence creates a new revision.
- Events are acknowledged only after commit; dedupe by `event_id` + payload hash; order by producer sequence.
- Healing never removes/weakens assertions, never skips, never overwrites the original failure; runtime auto-apply is off in V1–V2; kill switches exist before any apply feature.

## Code rules for agents (binding)

Full rules, evidence and gates: [`docs/engineering/agent-code-rules.md`](docs/engineering/agent-code-rules.md). Review rules: [`REVIEW.md`](REVIEW.md). omp harness: only the coordinator, and only when the owner asks, runs [`docs/engineering/omp-setup.md`](docs/engineering/omp-setup.md) to wire these rules into the local `.omp/` prompts; panels and subagents never edit `.omp/`. The ones broken most often:

- **Comments say why, in about 3 lines.** No plan/task/review ids in source code; those go in the commit and PR. Update or delete the comments your change makes false.
- **Search before you write.** Check the helper catalogue (rules §7) and `rg`. A second copy of security, protocol or format logic is a defect: extract it.
- **Framework first.** No hand-rolled HTTP server, redactor, regex parser, gzip, dialog or store without an ADR.
- **UI format.** Follow [`docs/engineering/ui-rules.md`](docs/engineering/ui-rules.md) (UI1–UI61): framework components only, consistent chips/tables, long-content recovery and frozen mockup conformance.
- **Angular (`apps/web`).** Before the first edit, read §Angular rules for UI work in the same file (W1–W9, A1–A15) and search its shared component catalogue: reuse what exists, and extract to `shared/ui` when a second feature needs the same pattern (A15).
- **No scaffolding in production.** No `InMemory*`, `Mock*` or `Slice*` registered outside `IsDevelopment()`. Delete the skeleton when the real code lands.
- **Fail closed.** No check may be skipped because of a return type or a missing attribute; every `[Permission]` handler returns `Result`.
- **An invariant ships with the code that triggers it and a test that makes it fire.** A reason code nothing can set is not done.
- **Database.** Every policy has `TO <role>`. State columns get transition triggers. References get FKs. Dedupe compares a payload hash.
- **Size.** File ≤ 500 lines, method ≤ 60. Split by responsibility.
- **Never bend a gate:** no `--ignore-exit-code`, `Skip`, `as unknown as`, or logging a secret for a test. Never claim "idempotent/safe/atomic" without a test.
- **Before "done",** run `scripts/verify.sh --stage …` for the layers you touched; a bare `scripts/verify.sh` (no `--stage`) narrows by changed paths to the `docs`, `review-infra`, `no-dotnet` or `full` tier (01.2.1-T7; `review-infra` is a diff confined to `infra/review/**`, `scripts/review/**` and docs, which adds the `check-review-infra` stage), prints one `== gate scope:` line naming the tier, the reason and the base, and runs only that tier's stages. Pass the `--stage` names you need, or `EVIDGATE_GATE_SCOPE=full`, to run the whole gate. In the PR, state what you could not run.

## Definition of Done

See `plans/00-overview.md` §12: API/schema version, migration, authorisation, telemetry, failure path, compatibility fixture, operator notes, CI green, integration tests on real PostgreSQL, OpenAPI updated, vi + en strings.
