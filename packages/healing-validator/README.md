# @evidgate/healing-validator

Rules for a Playwright script, applied on the machine that generated it, before the script is
written or uploaded. The package parses the text with the TypeScript compiler API and never runs
it, imports it or resolves anything it names.

## Two entry points, one rule registry

| Entry point                                | Judges                               | Runs                                                                                                                                                                                 |
| ------------------------------------------ | ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `lintScript(source)`                       | one script                           | the locator policy, the forbidden patterns visible without an earlier version, and a closed grammar: a construct outside the shape `evidgate generate` prints is `unknown_construct` |
| `comparePatchDetectors(baseline, patched)` | a script against its earlier version | only the detectors that need the baseline: assertion removed, assertion weakened                                                                                                     |

`comparePatchDetectors` is not a patch acceptance check and returns no overall verdict: the
list of changes a repair may make is not built, so a patch with no finding is not an accepted
patch. Nothing calls it.

Both answer with `reason_spec_version` and findings that carry a rule id, verdict, line and
column, never source text or values. A `lintScript` finding inside a `test.step` also carries its
number; a `comparePatchDetectors` finding says which of the two sources it points into.
`reason_code` is the reason of the first finding.

Both refuse as `input_invalid` a text with a regular expression, a division, a `<`, a template
substitution, more than six nested parentheses or more than 64 nested brackets. No emitted script
has any of them, and each lets the parser take unbounded time or stack.

The parser and scanner have other short inputs they do not finish in useful time. Each entry point
therefore runs under a 30-second watchdog (`node:vm`) and answers `input_invalid` when it fires.

The rules are listed in [`contracts/healing/validation-reasons.json`](../../contracts/healing/validation-reasons.json);
a test keeps the file and the code equal.

## What the lint cannot know

The locator preference order (role, label, test id, text, CSS) is applied to text only: the lint
checks which kinds appear and what they may not contain. Whether a better locator existed for an
element stays with the step that bound it, which saw the page.

`./script-text` exports the string rules without loading the compiler; the CLI's emitter applies
them before it prints.
