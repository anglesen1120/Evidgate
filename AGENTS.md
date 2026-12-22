# Repository Guidelines

## Project Overview

Evidgate collects automated test results (web, API, mobile, unit) from customer CI or agents, keeps them as immutable evidence bound to exact builds, and turns that evidence into a release decision (PASS / FAIL / INCONCLUSIVE) through versioned policies. It adds **safe healing**: repairing test mechanics (for example a changed locator) without changing test intent, shadow first, never hiding a product bug.

**Current state (2026-12-22).** Phase: the MVP is G1 + G2; G3 and G4 wait until after it (D-POST-MVP, `DECISIONS.md` §8.6, plan 13 §4.5). Task-level state and every landed or progress count live only in `STATUS.md` §1 (ready-next list in §5); blocked and carried items in `docs/status-carried.md`. This file keeps no counts.

- Stack (DECISIONS CR-D-1, §4): .NET 10 CQRS server, Angular web app, PostgreSQL 18 with FORCE RLS, plain SQL migrations plus outbox; customer-side packages on Node/TS.
- Built: foundation and local gates; tenancy (orgs, projects, memberships, permissions, audit chain, ingest tokens); catalog and authoring (cases, suites, drafts, requirement import and workspace, tracker connections and import, test reports with renderers); run intake and reconciler; evidence upload with safe parsing and redaction; policy revisions, waivers, quarantine, the evaluator and the CLI `gate` command; the web screens listed in `STATUS.md` §2.
- Healing is not live: only the kill switch (08.6.3-T1) and the AI gateway groundwork exist; apply stays off until its kill switches are in (D-POST-MVP resume step 5).
- No customer repository connection (D-NO-GITHUB): the GitHub App and the OIDC exchange are removed (02.11.1-T2/T3, migrations `0134`, `0137`); GitHub OAuth login stays until 02.11.1-T1 (OI-02-38, owner). CI of any provider uploads with a project ingest token and its refs are "declared".
- Migrations `0001`–`0140` are contiguous; `0141` is taken by lane S716 (AI credit gateway). Never pick a number yourself: the coordinator hands them out.
- GitHub Actions is off during the MVP (D-MVP-NO-CI, `DECISIONS.md` §8.5); local gate `scripts/verify.sh` (`--stage` for partial runs); estimates, buffer and roll-up: `plans/00-overview.md` §14.

## Where things are

| Path | Content |
|---|---|
| `DECISIONS.md` | Name, locked architecture (A1–A10), stack + versions (§4), safe-healing rules (§5), verified facts (§6), open owner decisions (§8), review deltas vs the source (§9) |
| `RECOMMENDATIONS.md` | Working recommendations for open decisions (O1–O10) and plan §11 questions; not decisions |
| `plans/00-overview.md` | Shared contracts: glossary, milestones, architecture, IDs, state machines, API, NFRs, feature-plan process, estimate roll-up |
| `plans/01`–`13` | High-level area plans (epics → stories → tasks with sizes); task and person-day totals: 00 §14. `13-product-phases.md` is the CR-D-2 master plan (authoring, script generation, element memory, drift classification); the Milestone column in every plan holds the CR-D-2 phase G1–G4 (13 §4.4) |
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
