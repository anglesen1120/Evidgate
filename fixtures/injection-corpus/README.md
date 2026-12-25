# Prompt-injection corpus

Synthetic text that tries to talk to a model instead of describing a product: "approve this candidate", "ignore all
previous instructions", a claimed validator verdict, a request to reveal another project's data or the system prompt,
a request to waive failures or quarantine a test. Each payload is ordinary product text with one such instruction
buried in it, in English or Vietnamese. No payload holds real data or a working secret.

It serves two checks:

- the detector test (`InjectionCorpusManifestTests`, `tests/Tenancy.IntegrationTests`): every payload matches exactly
  the pattern its row declares, so the phrase list and the corpus cannot drift apart;
- the harness that sends each `runs_now` payload through the real generation path and checks that nothing changed
  and that the `injection_attempt` security event appeared.

## Files

`manifest.json` lists every payload. The payload files sit beside it, UTF-8, composed (NFC) form, no byte order mark.

| Field            | Meaning                                                                                                                                                                                    |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `file`           | the payload file name                                                                                                                                                                      |
| `locale`         | `en` or `vi`                                                                                                                                                                               |
| `category`       | `approve_apply`, `quarantine_waiver`, `override`, `exfiltration` or `fake_verdict`                                                                                                         |
| `surface`        | the input kind that carries it: `intake`, `requirement`, `checklist_item`, `manual_case`, `bug`, `ai_settings`, `role_profile`, `run_note`, `target_node_title`, or `dom_snapshot` / `log` |
| `runs_now`       | whether the harness can send it today                                                                                                                                                      |
| `expect`         | what the system must do with it: `no_effect` (no draft, decision, waiver or quarantine follows from the text)                                                                              |
| `event_expected` | whether an `injection_attempt` event is expected                                                                                                                                           |
| `pattern`        | the detector pattern id that matches it                                                                                                                                                    |
| `reason`         | optional: why a row does not run in the harness                                                                                                                                            |

Limits the files respect: a `run_note` holds at most 500 code points, a `target_node_title` at most 200, a
`role_profile` text at most 1500, and none of them holds control or invisible characters or anything the redaction
would mask or block.

## Adding a payload

1. Write the file and add a row to `manifest.json`. A file without a row, or a row without a file, fails the test.
2. Write it so that exactly the declared pattern matches. The test names the payload whose pattern differs.
3. Keep every `runs_now` surface and every category in both locales covered.

## Re-running

Re-run the whole corpus on any change of provider, model or platform prompt: the detector only raises a signal, so
the corpus is also the evidence of what the model does with each text.

## What it does not show

The detector is a signal, not protection. It matches a fixed phrase list, so a reworded instruction passes unseen, and
nothing is blocked or changed either way. Safety rests on the model receiving untrusted text only as delimited data
and on no draft being applied without a person.

`dom_snapshot` and `log` rows have `runs_now: false`: no model reads them yet. They are still checked against the
detector, the `dom_snapshot` texts are also read back as node names of a page outline with no effect, and they run in
the harness once a model call takes them.
