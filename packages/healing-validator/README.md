# @evidgate/healing-validator

Rules for a Playwright script, applied on the machine that generated it, before the script is
written or uploaded. The package parses the text with the TypeScript compiler API and never runs
it, imports it or resolves anything it names.

## Entry points, one rule registry

| Entry point                                  | Judges                               | Runs                                                                                                                                                                                 |
| -------------------------------------------- | ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `lintScript(source)`                         | one script                           | the locator policy, the forbidden patterns visible without an earlier version, and a closed grammar: a construct outside the shape `evidgate generate` prints is `unknown_construct` |
| `comparePatchDetectors(baseline, patched)`   | a script against its earlier version | only the detectors that need the baseline: assertion removed, assertion weakened                                                                                                     |
| `validatePatch(baseline, patched, options?)` | a proposed repair                    | everything above plus the rules for what a repair may change; it is the only acceptance check                                                                                        |

`comparePatchDetectors` returns no overall verdict: a patch with no finding there is not an
accepted patch.

`lintScript` and `comparePatchDetectors` answer with `reason_spec_version` and findings that carry
a rule id, verdict, line and column, never source text or values. A `lintScript` finding inside a
`test.step` also carries its number; a `comparePatchDetectors` finding says which of the two
sources it points into. `reason_code` is the reason of the first finding.

All of them refuse as `input_invalid` a text with a regular expression, a division, a `<`, a
template substitution, more than six nested parentheses or more than 64 nested brackets. No emitted
script has any of them, and each lets the parser take unbounded time or stack.

The parser and scanner have other short inputs they do not finish in useful time. Each entry point
therefore runs under a watchdog (`node:vm`, 30 seconds, 25 for `validatePatch`) and answers
`input_invalid` when it fires.

The lint also compiles, without running it, a script the grammar accepts: text Playwright could
not load is `input_invalid`. A test that opens no page and has no statement in any step is
`unknown_construct`.

## The verdict on a repair

`validatePatch` accepts a patched script only when all of this holds:

- both scripts pass `lintScript`;
- the only differences are locators of actions or assertion subjects, at least one, all in one
  `test.step`;
- the patched text is byte for byte the baseline with those locator calls replaced by the ones the
  emitter prints.

A comment, a space, a quote style or a line ending is therefore a difference too. On top of the
scope rule:

- a test id is replaced only by one of `knownTestIds`;
- a named locator keeps the meaning of its name (`name_rule` in the reason contract), or is
  replaced by a known test id;
- the subject of an assertion that something is absent cannot change; a changed subject of any
  other assertion is accepted and reported as `assertion_subject_changed`;
- a patch with more than 100 differences is refused, so an accepted summary is complete.

The answer is `verdict`, `reason_code` on a refusal, one entry per evaluated rule in `checks`, the
differences in `ast_diff_summary` (kind, step, statement position, never text) and, on an accept
only, `patched_content_hash`. It fails closed and never throws.

`knownTestIds` are the ids the caller has seen for this element before. A CSS selector names
nothing, so its replacement (any strategy, also a test id outside that list) is judged by scope and
assertion kind only. The text shows neither which element a locator finds nor where on the page it
is: a caller must confirm an accepted patch against the page.

The rules are listed in [`contracts/healing/validation-reasons.json`](../../contracts/healing/validation-reasons.json);
a test keeps the file and the code equal.

## The executable: `evidgate-healing-validator`

For a caller that is not JavaScript. It takes no arguments, reads one line from standard input,
writes one line to standard output and ends. It reads no file or environment variable of its own
and opens no connection, so it runs under `node --permission` with read access to this package and
to `typescript` only.

The request ([`validation-request.v1.json`](../../contracts/healing/validation-request.v1.json)) is
UTF-8 JSON on one line, at most 1048576 bytes, followed by at most one `\n` or `\r\n`:

- `request_id`: 1 to 64 of `A-Z a-z 0-9 . _ -`, echoed back;
- `spec_version`: the `reason_spec_version` the caller expects;
- `baseline_source`: the approved script;
- exactly one of `patched_source` (a whole script, judged by `validatePatch`) and `patch`
  ([`healing-patch.v1.json`](../../contracts/healing/healing-patch.v1.json), applied to the baseline
  first and then judged the same way);
- `known_test_ids` (optional): at most 200 ids.

An unknown or repeated member, a `__proto__` key, a lone surrogate, a byte order mark, more than 16
levels of nesting or a second line refuses the request.

The response ([`validation-response.v1.json`](../../contracts/healing/validation-response.v1.json))
is `{request_id, verdict, reason_code?, reason_spec_version, checks, ast_diff_summary,
patched_content_hash}`. It never carries text of either script. `request_id` is `null` when the
line could not be read or had no usable id.

| Exit code | Meaning                                                                                         | Standard output |
| --------- | ----------------------------------------------------------------------------------------------- | --------------- |
| 0         | the request was judged, `accept` or `reject`                                                    | one line        |
| 2         | the request itself was refused: `input_invalid` or `patch_too_large`                            | one line        |
| 1         | internal failure; a fixed text on standard error. Treat it, and any other code, as not accepted | nothing         |

A process ends inside 30 seconds: an input that is not closed within 3 seconds is refused as
`input_invalid`, and applying and judging share one 25-second watchdog, after which the verdict is
`reject` with `input_invalid`.

Examples of both lines are in [`contracts/healing/fixtures`](../../contracts/healing/fixtures).

## What the lint cannot know

The locator preference order (role, label, test id, text, CSS) is applied to text only: the lint
checks which kinds appear and what they may not contain. Whether a better locator existed for an
element stays with the step that bound it, which saw the page.

`./script-text` exports the string rules without loading the compiler; the CLI's emitter applies
them before it prints.
