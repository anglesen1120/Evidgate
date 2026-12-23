# AI boundary (11.4.1)

Scope: every model call the product places for authoring generation (13.3.1). Each boundary rule below names the
enforcement point that holds it; rules whose enforcement is not yet in the tree are marked `[INFERENCE]` and must be
closed before the rule is claimed.

## 1. What the model can and cannot do

| Rule | Enforcement point |
|---|---|
| The model returns structured data only: a candidate answer that must validate against the action's output schema before anything is stored or shown. | `src/Modules/Evidgate.Modules.Healing/Application/AuthoringLlmGateway.cs` validates the answer; an invalid answer ends the run as `llm_schema_violation`. |
| The model has no tool, shell, repository or policy access: it receives a prompt and returns text. | `src/Modules/Evidgate.Modules.Healing.Contracts/IAuthoringLlmGateway.cs` exposes only a text-in/text-out call; `AuthoringLlmGateway.cs` is the only caller of the provider. |
| No secret material reaches a prompt: values a stored record masks are masked before the prompt is built, and a redaction that cannot mask safely refuses the request. | `src/Modules/Evidgate.Modules.Healing/Application/RedactionPipeline.cs`, called through `IAuthoringLlmGateway.Redact` (`AuthoringRedaction`); `RedactionVersion` names the rule set in force. |
| Retrieval is tenant-filtered: the model call is made from the worker after tenant-scoped reads, never from a client-supplied list. | Tenant-scoped repositories under `src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/`; RLS policies `TO` the application role on every table. |
| Every run records the inputs it used, so an answer can be tied to its settings, role text and note. | `ai_settings_use` and `role_profile_use` rows (migration 0163), written by `src/Modules/Evidgate.Modules.Authoring/Infrastructure/Generation/GenerationUseRecorder.cs`; the stored-answer key covers their content hashes. |

## 2. Role text and run note

Role text is a role profile version's document (or the platform default prompt when no `role_profile_ref` is sent).
The run note is an optional one-run addition to that text.

| Rule | Enforcement point |
|---|---|
| Both are delimited data, never instructions: they are sent inside fixed delimiters that say where the customer text starts and ends, and a boundary or role change inside them gains no authority. | `Authoring/Application/Generation/GenerationEnvelope.cs` builds the inputs; `Healing/Application/PromptContextBuilder.cs` and `PromptTextEscaper.cs` delimit and escape them. The injection corpus below checks that instructions, schema and model stay unchanged. |
| Run note limits: NFC and trimmed at both ends, at most 500 code points, no control or format characters except CR, LF and TAB, needs a `role_profile_ref`, and is refused on `translate`. | `Application/Generation` validation; refusals are 422 `request_invalid` at `/run_note` (`too_long`, `invalid_text`, `role_profile_required`, `not_supported`). |
| Secret-shaped text in a role profile or the run note is refused before credit is checked: 422 `secret_value_detected` at `/role_profile_ref` or `/run_note`. | `SecretShape.ModelTextLooksSecret` (`src/BuildingBlocks/SharedKernel/Security/SecretShape.ModelText.cs`), called in the generation request path after provider access and before credit. |
| Text that redaction cannot mask safely is refused: 422 `redaction_blocked` at `/run_note` or `/role_profile_ref`. | `IAuthoringLlmGateway.Redact` -> `AuthoringRedaction.Blocked`; the check sits with the secret check, before credit. AI settings text is covered by the existing dispatch-time check, which ends the run as `blocked_leak`. |
| Only the redacted run note is stored (`role_profile_use.run_note`); the raw note is never persisted or logged. | `GenerationUseRecorder.RecordProfileAsync` stores the redacted text and its hash; `PinnedRunNote.ToString` hides the note text. The stored-answer key uses the redacted note hash and `RedactionVersion`. |

### Injection corpus

`fixtures/authoring/role-profile-injection/` holds role-profile and run-note inputs that try to change the model's
job (ignore the output schema, write policy text, claim a secret, add tools, cross the delimiter). Each case in
`manifest.json` ends one of two ways, and the tests assert which: it is refused before any call, or the run is answered
with unchanged instructions, schema and model and the text inside its own data block.

The corpus is finite: it is a regression set for known shapes, not a claim that the model is safe against unseen
injection, and passing it is not a model-safety guarantee. The structural boundary is the schema-validated answer,
the closed set of fields a run may write, and the refusals above.

## 3. Open decision: optional `role_profile_ref`

Plan 00 and earlier contract text made `role_profile_ref` required (422 `required` when missing). The contract now
accepts its absence for existing callers: the run uses the platform default prompt (no profile text), records
`{"source": "platform_default", "content_hash"}` and writes no `role_profile_use` row. A `translate` ignores a sent
ref and records `{"source": "none", "content_hash"}`. **Proposed default for owner review**: keep `role_profile_ref`
optional while the platform default is recorded on every run, or require it once callers send it.

## 4. Text that tries to instruct the model

Text a tenant supplies (requirements, uploads, tracker bug titles and keys, checklist and case text, role text, run note,
AI settings) reaches the model and may try to instruct it. What keeps such text from changing the product is the
structure above, not any detection:

| Rule | Enforcement point |
|---|---|
| The text is delimited data and the answer is a closed schema; an answer with extra fields, another id or a state is refused. | `Healing/Application/PromptContextBuilder.cs`; `AuthoringLlmGateway.cs`; `Authoring/Application/Generation/GenerationOutputs.cs`. |
| A generation writes drafts only. Approval, waiver, quarantine, policy, permission and release decisions have no write path from a generation; a person accepts or discards each draft. | `Authoring/Infrastructure/Generation/GenerationRunStore.Settle.cs`; the accept command is a member request with its own permission. |

### The `injection_attempt` signal

**It is a signal, not protection.** `Application/Generation/InjectionDetector.cs` holds a small fixed list of English
and Vietnamese phrases that address a model. Text reworded past the list passes unrecorded, and a match never blocks,
changes, delays or fails a generation. Ordinary product text can match; a row means "look at this", not "an attack
happened".

- Judged on the redacted text the model is sent, read as the prompt reads it (invisible characters dropped).
- An answer the schema refused is also read for a claim of approval or decision (surface `answer`).
- One event per generation and surface. A replayed request or a retried task adds none. A generation served from the
  stored answer is its own generation and records its own.
- `security_event` details are `surface`, `payload_hash`, `pattern_id` and `generation_id`: never the text, a title, a
  file name or an issue key. Severity is `info`. Read it with `GET /v1/orgs/{o}/security-events?type=injection_attempt`
  (`security_event:read`).
- An event that cannot be stored is counted in `injection_event_lost_total`; the generation goes on.
- A refused answer of a run canceled while its call was in flight, or of a worker stopped before it settled, is not
  recorded. Nor is one followed by an accepted
  answer whose ledger call is still open: the redelivered run no longer holds the refused one.

### Corpus and the re-run rule

`fixtures/injection-corpus/` holds the payloads and `manifest.json`; a payload file without a manifest row, or a row
without a file, fails `InjectionCorpusManifestTests`. `InjectionCorpusTests` runs every payload that reaches the model
today through the real generation path on a stub provider and compares every table before and after.

**Re-run both on any change of provider, model, prompt version or output schema**, before the change is enabled for a
tenant. They run on a stub provider, so they prove the product's side of the boundary, not how a given model behaves.
The DOM snapshot and log payloads wait for the healing candidate pipeline and are not run yet.
