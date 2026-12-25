# Triage rules, version `tr1`

A rule label is the first, explainable guess about why an incident happened. It is a hypothesis: it is never
ground truth, and nothing reads it to approve, apply or skip anything or to change a release decision.

## Inputs

Two stored columns of the incident, written by the context capture: `error_class` and `locator_action`.
Nothing else is read. The evaluation is a pure, total function: every pair of values, including null and
unknown words, gives exactly one label and one rule id.

## Action kinds

| Kind | `locator_action` |
| --- | --- |
| user action | `click`, `dblclick`, `tap`, `fill`, `press`, `pressSequentially`, `type`, `check`, `uncheck`, `setChecked`, `selectOption`, `selectText`, `setInputFiles`, `hover`, `focus`, `blur`, `clear`, `dragTo`, `scrollIntoViewIfNeeded` |
| assertion matcher | every `to…` matcher of the closed list, such as `toBeVisible` and `toHaveText` |
| other | the reads and waits (`waitFor`, `textContent`, `isVisible`, `screenshot`, `evaluate`, `dispatchEvent` and the rest), null, and any unknown word |

## Table

| `error_class` | Action kind | Label | Rule id |
| --- | --- | --- | --- |
| `strict_mode_violation` | any | `test_drift` | `strict_mode` |
| `locator_not_found` | user action | `test_drift` | `locator_missing_on_action` |
| `locator_not_found` | assertion matcher | `unknown` | `locator_missing_on_assertion` |
| `locator_not_found` | other | `unknown` | `locator_missing_unclear` |
| `assertion_mismatch` | any | `product_defect` | `assertion_mismatch` |
| `navigation` | any | `environment` | `navigation` |
| anything else: `timeout`, `page_closed`, `other`, null, an unknown class | any | `unknown` | `no_rule` |

A missing element under an assertion can be the product failing to show it, so it stays `unknown`.

`data_issue` is never given: no stored column says that test data was wrong.

## The label row

- `label_source = rule`, `rule_id` from the table, `rule_version = tr1`.
- `evidence_refs`: an array of `{ "type", "id" }` pointers: `incident_context` (the incident id), `attempt`,
  one `artifact` for each linked trace, DOM or accessibility file, and `rule` (`tr1/<rule_id>`). Never error
  text, locator text or an accessible name: the database accepts only a uuid as a row id and a versioned rule id
  as a rule. `reason` stays null.

## When it runs

The context capture queues the task `evaluate_incident_rules` in its own transaction, only when it wrote the
context. A repeated delivery, or an incident that already has a current label, writes nothing.

The first label moves an `open` incident to `triaged`, also for `unknown`. A label for a `closed` incident is
kept in history and the state does not change.

There is no backfill: an incident captured before the rules has no label and reads answer `label: null`. A new
rule version never relabels a stored incident.

## Vectors

`fixtures/triage-rules/v1.json` lists the action kinds, the error classes and one vector for each error class
(plus null and an unknown word) with each action kind (none, user action, assertion matcher, unknown word).
`tests/Tenancy.IntegrationTests/IncidentTriageRulesTests.cs` reads it.
