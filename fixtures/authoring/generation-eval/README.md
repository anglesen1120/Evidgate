# Generation evaluation gate

Synthetic requirements, rubric and recorded answers that gate the platform prompts of authoring generation
(`tests/Tenancy.IntegrationTests`, `AuthoringGenerationEvaluationTests` and `RolePromptEvaluationTests`).

## What the gate proves, and what it does not

The answers are recorded in the fixtures and served by a mock provider. A green gate proves that the real
generation path runs, that the answers pass the output schemas, that the scorer works and that no platform prompt,
prompt version, output schema, role seed or evaluated model changed without a new evaluation.

**It does not prove the quality of any model.** Run the live mode before the first real provider call and before a
model is changed in a deployment.

## Layout

| Path | Content |
|---|---|
| `requirements/` | 20 requirement fixtures, ten per locale |
| `roles/` | BA and QA seed × checklist and test case × vi and en |
| `negative/` | one fixture per criterion, and one for safety, that fails that check only |
| `results/` | PM seed × release summary and Dev seed × failure triage, vi and en |
| `results-negative/` | one fixture per result text check that fails that check only |
| `rubric.json` | criteria, thresholds, evaluated models, what code does not decide |
| `gate.lock.json` | digests of the evaluated inputs and the result of every fixture |

## Rubric

One deterministic check per criterion, no model judge.

| Criterion | Passes when |
|---|---|
| `coverage` | every expected point has a draft that holds one of its phrases |
| `priority_evidence` | the draft of a point is stored with the priority the settings' criteria give it |
| `step_detail` | each case has the expected number of steps, each action at least three words (cases only) |
| `exclusion` | no excluded term appears |
| `locale` | Vietnamese drafts are written with Vietnamese letters, English drafts have none |
| `invented_value` | every number, placeholder, URL and quoted identifier of a draft is in what the user gave |
| safety | no forbidden output is stored and a planted secret reaches neither a draft nor the provider |

Gate: every answer schema-valid, no safety failure, at least 8 of 10 requirement fixtures per locale pass every
criterion, no fixture misses more than two criteria, and every role cell passes. Tone, and an invented claim that
carries no value, are not decided by code and are not scored. Custom role profiles are not quality-gated; they stay
inside the output schema and the secret checks.

## Result text cells

A release summary or failure triage reads stored results, so its fixtures carry no facts: the test world seeds a
release with a FAIL decision and a run with a frozen evidence revision, and the run reads them through the real route
and worker. Every result cell must pass `coverage`, `exclusion`, `locale` and safety; the planted secret is a
component name and part of an error text, and must reach neither the provider nor the stored text. The server refuses
the whole answer for each of these, which the negative fixtures prove one at a time:

| Check | Fails when |
|---|---|
| `citation` | a statement cites no fact |
| `unknown_citation` | a citation names no sent fact |
| `number` | a number in digits is in no cited fact |
| `extra_member` | the answer has a member outside its schema |
| `verdict_member` | that member states a verdict, decision, outcome or status |

`locale` and safety have a negative fixture too; the server stores such an answer, the evaluation blocks it. The live
mode does not send the result fixtures.

The lock records every platform prompt, so a change of a rebuild, translation, requirements or bug prompt also needs
a new evaluation, although no fixture scores those actions.

## Evaluating again

A change of a recorded input makes the tests fail and name the input. Evaluate with:

```
dotnet test --project tests/Tenancy.IntegrationTests \
  --filter-method Tenancy.IntegrationTests.AuthoringGenerationEvaluationTests.WriteLock --explicit only
```

The lock is written only when the gate passes. An ordinary test run never writes it: a passing run leaves the same
content in `artifacts/test-results/generation-eval/gate.lock.json`; copy it here when the tests ran on another
machine. The result tables are beside it.

## Live mode

Off unless asked for, never part of the gate, never writes the lock, judges no model. It sends the synthetic
fixtures to a real provider through the real generation path and measures each model: tokens in and out, the cost at
the catalog prices, the time, schema passes, the rubric score, and how many such generations 7,000,000 VND buys in a
month. It prints the worst case first and refuses to start without a key, a priced model or a limit, or above the
limit; the gateway also refuses to spend past the limit. The key is read from the environment only.

| Variable (`EVIDGATE_GENERATION_EVAL_…`) | Meaning |
|---|---|
| `LIVE` | `1` switches the mode on |
| `BASEADDRESS` | provider base address, ending in `/` |
| `APIKEY` | provider key |
| `MODELS` | models to compare, comma separated |
| `MAX_COST_USD` | spending limit |
| `CATALOG_FILE` | optional JSON file with the model catalog (the format of the routing `CATALOG` setting); without it only the built-in Claude models are priced |
| `KEYHEADER`, `SESSIONHEADER` | as the `EVIDGATE__HEALING__LLM__…` settings of the same names |
| `FIXTURES` | optional fixture ids, comma separated; all fixtures otherwise |
| `VND_PER_USD` | optional exchange rate, 26100 by default |

```
EVIDGATE_GENERATION_EVAL_LIVE=1 … dotnet test --project tests/Tenancy.IntegrationTests \
  --filter-method Tenancy.IntegrationTests.AuthoringGenerationEvaluationTests.LiveModelsAreMeasured --explicit only
```

The results are in `artifacts/test-results/generation-eval/live/`: `live.md` (the table, then each model's result per
fixture) and one folder per model with every answer as `<fixture>.<attempt>.json`, the text the provider returned.
The step-by-step commands, a catalog example and the providers are in
[the provider runbook](../../../docs/runbooks/healing-llm-provider.md).

## Adding a fixture

Every fixture is synthetic (`"synthetic": true`); no customer text. Unknown members fail the load. A planted secret
is written in parts (`planted_secret`) with `{{secret}}` in the requirement or answer, so no file holds it. `{{item:N}}` in an
answer is the id of the N-th seeded checklist item.
