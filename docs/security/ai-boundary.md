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
