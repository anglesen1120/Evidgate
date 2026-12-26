# Documentation conventions

Where each kind of documentation lives (plan 01.9.1-T3). A path not listed here needs a reason and a row in the owning feature plan.

| Kind | Location | Owner / rule |
|---|---|---|
| Architecture decision records | [`adr/`](adr/) — [`adr/README.md`](adr/README.md) has the rule and the index | An irreversible choice, a licence exception, or a public contract change ⇒ ADR before merge; `scripts/check-adr.sh` enforces it |
| Runbooks | [`runbooks/`](runbooks/) (created with the first runbook: [`runbooks/environments.md`](runbooks/environments.md), the dev/staging/prod inventory and configuration procedure; [`runbooks/telemetry.md`](runbooks/telemetry.md) for resource attributes, sampling and the app-side redaction list, and [`runbooks/web-vitals-intake.md`](runbooks/web-vitals-intake.md) for the `web_vital` intake schema recorded by 10.3.1-T1.4, [`runbooks/tracker-filing.md`](runbooks/tracker-filing.md) for refused and unfinished tracker filings, [`runbooks/report-viewer.md`](runbooks/report-viewer.md) for the report and trace viewer origins, and [`runbooks/breach.md`](runbooks/breach.md) for the breach runbook, 11.9.1-T2.1–T2.3 written, T2.4 open, [`runbooks/dead-letter.md`](runbooks/dead-letter.md) and [`runbooks/stuck-run.md`](runbooks/stuck-run.md) for 10.7.1-T1.1 and T2.1, drills T1.2/T2.2 open, [`runbooks/kill-switch.md`](runbooks/kill-switch.md) and [`runbooks/incident-process.md`](runbooks/incident-process.md) for 10.7.1-T5.1 and T6.1, drills T5.2/T6.2 open, [`runbooks/orphan-artifact.md`](runbooks/orphan-artifact.md) for 10.7.1-T3.1 (doc part), drill open, [`runbooks/secret-shape-timeout.md`](runbooks/secret-shape-timeout.md) for the secret-shape timeout counter, rule specified in `security/alert-rules.md` §6, rule file open; the pepper section of `runbooks/key-rotation.md` is the 10.7.1-T4.2 doc part, drill open; [`runbooks/operator-sign-in.md`](runbooks/operator-sign-in.md) for platform staff sign-in, provisioning and attestation (13.12.1-T2, no environment run yet) | Owned by plan 10 (operations); per-procedure files, e.g. `10.7.1-T1` alert responses |
| Module READMEs | `src/Modules/Evidgate.Modules.<Name>/README.md` | One per module, next to the module project — purpose, owned tables, exported `.Contracts` surface |
| Wire contracts | [`../contracts/README.md`](../contracts/README.md) | Contract pipeline and versioning policy; the policy itself is 00 §9 in [`../plans/00-overview.md`](../plans/00-overview.md) (`/v1` prefixing, breaking-change rules, envelope/schema versioning) |
| Migration playbook | [`migrations-expand-contract.md`](migrations-expand-contract.md) | How a schema change reaches an environment without breaking the running version; owned by plan 01.4.1-T4.1 (runner reference: [`../migrations/README.md`](../migrations/README.md)) |
| Feature plans | [`../plans/features/`](../plans/features/) `<NN>-<area>/NN.E.S-<slug>.md` | One detailed plan per story (00 §12); area plans stay in [`../plans/`](../plans/) |
| Decision memos and their criteria | [`decisions/`](decisions/) — one file per decision, e.g. [`10.8.1-provider-selection-criteria.md`](decisions/10.8.1-provider-selection-criteria.md) | Owner-facing documents that feed an open owner decision (DECISIONS §8): the criteria document and, later, the decision memo for the same story id. Owned by the story that writes them (10.8.1 for O3); they state findings and no vendor until the owner decides |
| Research memos | [`research/`](research/) — [`role-prompts-github-review.md`](research/role-prompts-github-review.md) (13.2.2-T1, GitHub review of per-role prompts with the licence ledger) | Source, retrieval date, inspected commit and exact licence link for every external source; licence rule from DECISIONS.md:100 and ADR-0002:13, narrowed to the copy allow-list in plan 13.2.2 (T1 licence rule); ideas are reworded. Owned by the story that commissions the memo (13.2.2 for role prompts) |
| Dev setup quickstart | [`dev-setup.md`](dev-setup.md) | Prerequisites, `scripts/dev/up.sh`, ports and `.env.dev` mapping, troubleshooting; owned by 01.8.1 |
| CI quickstart examples | [`quickstart/`](quickstart/) — `generic.sh` (project ingest token); `github-actions.yml` is the retired OIDC example pending replacement by 02.11.1-T4 | Rendered by `evidgate quickstart` and kept equal to the renderer by a test; owned by 04.2.4-T2 |
| Customer-facing security guides | [`security/`](security/) — [`security/customer-ci-recipe.md`](security/customer-ci-recipe.md), the fork-safe CI recipe and its rules, and [`security/ci-recipe.md`](security/ci-recipe.md), SHA-pinning and least-privilege for a customer's own repository, and [`security/generate-playwright-script.md`](security/generate-playwright-script.md), what `evidgate generate`'s origin guard and deterministic emitter enforce and what they cannot prove (13.5.1) | Owned by plan 11 (security); the recipe file lives in `../fixtures/ci-recipes/` and is checked by `scripts/lint-ci-recipe.sh` (11.2.1-T1, 11.6.1-T2) |
| Threat model | [`security/threat-model-v1.md`](security/threat-model-v1.md) | Owned by plan 11 (security); the versioned STRIDE threat model over every module and trust boundary, re-reviewed at each milestone exit and checked by [`../scripts/check-threat-model.sh`](../scripts/check-threat-model.sh) (11.1.1-T1) |
| Phase review log | [`phase-review.md`](phase-review.md) | Decisions merged or chosen without explicit owner review (coordinator timeout merges, panel choices); read at each phase review; closed rows move to [`phase-review-archive.md`](phase-review-archive.md) when the owner confirms or overrides |
| Web UI design mockups | [`design/web-ui/output/`](design/web-ui/output/) — page index [`NAV.md`](design/web-ui/output/NAV.md), run log [`RUNS.md`](design/web-ui/output/RUNS.md); generation prompts in [`design/web-ui/prompts/`](design/web-ui/prompts/) and [`design/web-ui/prompts-crd2/`](design/web-ui/prompts-crd2/) | Static HTML reference for plan 09 screens (v2, S50): 47 pages plus a component gallery sharing one `assets/evidgate.css` and one `assets/evidgate.js`; how they map into the app is in [`../apps/web/README.md`](../apps/web/README.md) |
| Source design | [`source/`](source/) | Original Vietnamese design the plan set supersedes where DECISIONS.md §9 lists a delta |
| Repo guide | [`../AGENTS.md`](../AGENTS.md) | Authority order, editing rules, legend |
| Engineering rules for coding agents | [`engineering/agent-code-rules.md`](engineering/agent-code-rules.md); review instructions in [`../REVIEW.md`](../REVIEW.md); omp harness wiring in [`engineering/omp-setup.md`](engineering/omp-setup.md) | Binding code rules that add to 00 §5.4–§5.7, with the gate that enforces each rule; 00 wins on conflict. Written from the 2026-10-29 review of `develop`; a new class of review finding adds a gate first, then a rule |
| Pilot measurement kit | [`pilots/`](pilots/) — [`pilots/metric-definitions.md`](pilots/metric-definitions.md) (v1 frozen metric definitions), [`pilots/baseline-worksheet.md`](pilots/baseline-worksheet.md) (template) | 12.2.1-T2.1; per-pilot folders (agreement, baseline, reviews) come with 12.2.1-T1/T4; raw customer exports never enter the repo |

## Link checking (`scripts/check-links.sh`)

The "lychee or equivalent" required by AC3 is implemented in-repo as `scripts/check-links.sh` (bash + python3, no new dependency — so it carries **no licence row** in ADR-0002, per the same reasoning as the other `scripts/check-*.sh` tools). It checks every `*.md` file that git tracks or that is untracked-but-not-ignored:

- relative links and image targets must resolve to an existing file or directory;
- a `#anchor` on an `.md` target must match a GitHub-style heading slug;
- `http(s)://`, `mailto:` and other external links are skipped;
- links inside fenced code blocks and inline `code` spans are ignored.

It prints `E <file>:<line>: dead link <target>` per failure and exits 1.

## CI job spec (for 01.7.1-T1)

The docs-gate job in the CI pipeline must run, after checkout:

```sh
scripts/check-adr.sh && scripts/check-links.sh
```

Both are executable bash scripts that take no arguments and exit non-zero with `E …` diagnostics on failure. `check-adr-matrix.sh` (ADR-0002 package matrix) runs in the licence-gate job of 01.7.1-T2, not here.

`scripts/check-dor-security.sh` (11.1.1 AC4) runs in the same job as the `check-dor-security` verify stage. It greps the four review questions of the Definition of Ready (authorization, retention/deletion, telemetry, failure path) in `plans/features/README.md` §6 and in `.github/PULL_REQUEST_TEMPLATE.md`, and then in every feature plan added or changed in the change set under review. It takes an optional `--base <ref>` (default: `origin/develop`, then `develop`, then `main`; with no ref resolvable it falls back to the working tree, staged and untracked files), so the CI checkout of that job must be able to resolve the base ref — use `fetch-depth: 0` or pass `--base "${{ github.event.pull_request.base.sha }}"`.
