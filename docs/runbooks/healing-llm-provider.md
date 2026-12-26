# The healing LLM provider

The healing gateway places model calls through one **provider adapter**, and which adapter runs is deployment configuration. A host that names a provider it may not run refuses to start, so no deployment reaches a provider by silence and none reaches the offline mock by accident.

## Configuration

| Key | Meaning |
|---|---|
| `EVIDGATE__HEALING__LLM__PROVIDER` | `none`, `mock` or `anthropic` (case-insensitive) |
| `EVIDGATE__HEALING__LLM__BASEADDRESS` | Absolute base address of the provider's API, required for `anthropic` |
| `EVIDGATE__HEALING__LLM__APIKEYSECRET` | **Name** of the secret holding the provider key, required for `anthropic` |
| `EVIDGATE__HEALING__LLM__KEYHEADER` | How the key travels: `x-api-key` (default) or `bearer` |
| `EVIDGATE__HEALING__LLM__SESSIONHEADER` | Optional header name a gateway requires; its value is an opaque id per call. Unset sends none |
| `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO` | Ceiling on AI spend per UTC day in micro-credit, required for `anthropic` |

`anthropic` speaks the Messages API: the adapter posts `v1/messages` under `BASEADDRESS`, streams the answer and reads the usage the provider reports. Switching between the provider and a compatible gateway is configuration only:

| Deployment | `BASEADDRESS` | `KEYHEADER` | `SESSIONHEADER` |
|---|---|---|---|
| Anthropic | `https://api.anthropic.com/` | unset | unset |
| OpenCode Go | `https://opencode.ai/inference/go/anthropic/` | `bearer` | `x-opencode-session` |

- `none` places no call: the disabled adapter answers with an `error` result and the gateway refuses before it is reached. It is the deliberate value for a deployment that runs no healing.
- `mock` is the deterministic offline adapter. It is registered **only in Development**, so a production container has none to resolve.
- `anthropic` is the real provider. It needs a base address and a key name, and a boot without either is refused.
- Unset means `mock` in Development and nothing anywhere else, where it is a boot failure.

Start-up refusals name the key and never the configured value:

| Selected | Refused when | Message names |
|---|---|---|
| unset | outside Development | `EVIDGATE__HEALING__LLM__PROVIDER` |
| `mock` | outside Development | `EVIDGATE__HEALING__LLM__PROVIDER` |
| anything else | not one of the three words | `EVIDGATE__HEALING__LLM__PROVIDER` |
| `anthropic` | no base address, a relative one, plain HTTP outside Development, a base that does not end in `/`, or one carrying a query, a fragment or user information | `EVIDGATE__HEALING__LLM__BASEADDRESS` |
| `anthropic` | no key name, or one other than `EVIDGATE__HEALING__LLM__APIKEY` | `EVIDGATE__HEALING__LLM__APIKEYSECRET` |
| `anthropic` | a key header other than `x-api-key` or `bearer` | `EVIDGATE__HEALING__LLM__KEYHEADER` |
| `anthropic` | a session header that is no header name, or one that carries the key, the framing or the protocol | `EVIDGATE__HEALING__LLM__SESSIONHEADER` |
| `anthropic` | no daily ceiling | `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO` |
| any | a ceiling that is not a positive whole number | `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO` |

Outside Development `BASEADDRESS` must also name a public host: a loopback, private, link-local or unique-local IP literal (cloud metadata included), `localhost` and unqualified or `.local`/`.internal` names are refused at boot. At run time the adapter's egress handler refuses any request other than `v1/messages` under `BASEADDRESS` before a key is resolved for it, and every request carries `max_tokens` equal to the output ceiling held in the budget, lowered to the model's own maximum. The connection also judges name resolution: outside Development it resolves the host once, refuses the whole connection when any answer is loopback, link-local, private, shared, multicast or otherwise non-public, and connects only to the addresses it checked, so a public name that resolves to an internal address sends nothing and the call is recorded as not sent. It uses no proxy.

`BASEADDRESS` must end with `/` because the adapter posts a relative path under it, and it may not point at a redirect: the client does not follow one, so a provider behind a redirect fails its calls as `error` instead of leaving the configured endpoint. It may not carry user information either, because credentials in the URL would travel on every request and surface in a proxy trace; the key belongs in the secret the handler resolves. Plain `http` is accepted in Development only, because the key travels in a request header.

## The provider key

The key itself is never configuration. `APIKEYSECRET` holds the name of the provider key's secret — `EVIDGATE__HEALING__LLM__APIKEY`, the one name start-up accepts — and the adapter's request handler resolves that name through `ISecretProvider` on **every** call:

- the options member that spells the name has an internal setter, so the binder never reads a value into it, and it stays null (a test asserts this);
- nothing caches the key, so a value the configuration reloads is used by the next call;
- the key reaches the provider in one header (`x-api-key`, or `Authorization` with `bearer`) and nowhere else: not the request URI, not a log line, not an exception message, not the result the adapter returns;
- a name that resolves to nothing, or a value carrying CR, LF or NUL, sends no request at all and returns an `error` result.

The key's store, owner and rotation cadence are in `infra/secrets-inventory.json`. To rotate it, write the new value under the same secret name in the deployment's secret store. The handler reads it per call, so a source that reloads (a configuration file the host watches) takes effect on the next call with no restart; a process environment variable is read once at start, so rotating one needs a restart.

Start-up judges the name and reads no value: an empty name, or one other than `EVIDGATE__HEALING__LLM__APIKEY`, fails the boot naming `EVIDGATE__HEALING__LLM__APIKEYSECRET` and never the value. A name whose value is missing or unreadable at call time sends no request and holds no budget or credit: the call is refused `healing_unavailable`, so a deployment may start before its secret store holds the key, and heals once it does.

## Time, retries and unknown outcomes

One call has a single deadline of 240 seconds, shared by both gateway attempts and any rate-limit wait. A request is sent once more only for a `429` with `retry-after` (other than the spend limit) or a `529`, and only when the wait fits the deadline. A `5xx`, a broken stream or a deadline is never resent: the provider may have charged it, so the call is recorded at the held estimate. A refusal about the key or the account (`401`, `402`, `403`, the spend limit) is not billed and needs an operator.

## Spend control

Before a call is sent, its worst case is held: every input byte plus 4,096 tokens of framing at the dearer of the input and cache-write price, and the whole output ceiling at the output price (for both attempts on the tenant's credit). The answer's reported usage then settles the hold. Every reserve is checked in the reserving statement, so concurrent calls cannot pass a ceiling:

- the project's day: the caps of [Daily ceiling and budgets](#daily-ceiling-and-budgets), in cost and tokens, refused `budget_exceeded`;
- the platform's day: `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO` per UTC day, refused `ai_spend_cap_reached`;
- the tenant's month: `ai_credit_account.period_cap_micro` per UTC calendar month, empty for no ceiling beyond the balance and set by an operator on the database, refused `ai_credit_exhausted`;
- the healing kill switch, which stops the next call and a pending retry.

The first entry of a day that reaches 80 % of the platform ceiling raises one operator alert carrying the day, the amounts and the threshold. The counter is `ai_spend_global`, and it holds what the provider may have charged, not what the tenant pays: a cheaper answer or an unsent call returns the unused amount to the day it was taken, a sent call that timed out or failed keeps the per-attempt estimate, and a reported cost above the hold is added in full.

Each send is preceded by a committed `ai_transfer_intent` row. One left unresolved (a crash or a failed settlement) is recorded by the reserve reaper as an `error` call row at the held estimate. The tenant's hold is refunded and the platform's day keeps the hold, so the day over-counts such a call unless the provider reported a cost above the hold, in which case the excess is missing from the day.

## What the gateway does with a disabled provider

The provider selection is one guard of several. Before any provider call the gateway also reads the effective healing switch for the project and the period budget, and refuses with a typed reason (`provider_disabled`, `healing_disabled`, `budget_exceeded`, `budget_not_provisioned`, `budget_unreadable`) when one of them says no; only the offline adapter is exempt from needing a budget row, because it spends nothing. A refusal records no call row, spends nothing and writes one telemetry counter tagged with the reason. `shadow` and `enabled` both proceed: shadow healing still analyses, it just applies nothing. The switch itself is described in [kill-switch.md](kill-switch.md), and the V1 clamp that keeps `enabled` unreachable is described there too.

## Models, prices and the output limit

A priced model catalog decides which models a deployment may call. Without `EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG` the built-in catalog applies: `claude-haiku-5-5` (the default generation model; a higher price step above 100,000 prompt tokens) and `claude-sonnet-5-6`, at Anthropic's list prices of 2026-12-27. A configured catalog replaces the built-in one whole and needs `…__CATALOGVERSION`. Each entry:

```json
{"model":"…","inputUsdPerMTok":0.3,"outputUsdPerMTok":1.2,"cacheReadUsdPerMTok":0.006,"cacheWriteUsdPerMTok":0.3,
 "longPrompt":null,"maxOutputTokens":32768,"structuredOutput":false,"effort":null,
 "priceDate":"2026-12-27","priceSource":"https://…"}
```

`structuredOutput: false` sends the schema as an instruction in the system prompt instead of an output format; the answer is checked against the schema either way. 1 micro-credit is 0.000001 USD, so a price per million tokens is micro-credit per token. Prices change: check the source, then update the entry and its date.

Each authoring action has its own output ceiling, `EVIDGATE__AUTHORING__GENERATION__ROUTING__MAXOUTPUTTOKENS__` followed by `CHECKLIST`, `TESTCASE`, `REBUILDCHECKLIST`, `REBUILDTESTCASE`, `TRANSLATECHECKLIST` or `TRANSLATETESTCASE` (defaults 16384 for checklists and 32768 for test cases). It is sent as `max_tokens`, lowered to the model's `maxOutputTokens`, and every hold is sized from it. The model's reasoning counts toward it.

The 8 MiB response body and 1 MiB answer text bounds apply whatever the ceiling.

## Daily ceiling and budgets

The planned budget is 7,000,000 VND a month, about USD 268, so about USD 8.6 a day: set `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO=8600000`. There is no monthly counter; the daily ceiling is what bounds a month.

A project's first paid call opens its daily budget with the default caps of 5 USD and 5,000,000 tokens. Each day's budget copies the previous day's caps, so a changed cap stays. To change one project's caps, as the database owner:

```sql
update public.healing_llm_budget
   set period_cap_cost = 2.000000, period_cap_tokens = 2000000
 where org_id = '<org uuid>' and project_id = '<project uuid>' and period = 'daily'
   and period_start = (now() at time zone 'utc')::date;
```

A project that has not yet made a paid call has no row and the update changes nothing; insert today's row with the caps wanted instead:

```sql
insert into public.healing_llm_budget (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens)
values (gen_random_uuid(), '<org uuid>', '<project uuid>', 'daily', (now() at time zone 'utc')::date, 2.000000, 2000000);
```

To change the defaults for projects opened from now on (existing rows keep theirs):

```sql
create or replace function evidgate.healing_llm_default_caps(out cap_cost numeric, out cap_tokens integer)
  language sql immutable set search_path = ''
  as $$ select 2.000000::numeric, 2000000 $$;
```

## Trial on OpenCode Go

**For the owner's own trial only. Never use it for a deployment that other people use:** the provider's terms (item 14) do not allow it. No production or staging template names it.

Moving to another provider is configuration only. Configuration of a trial host:

| Key | Value |
|---|---|
| `EVIDGATE__HEALING__LLM__PROVIDER` | `anthropic` |
| `EVIDGATE__HEALING__LLM__BASEADDRESS` | `https://opencode.ai/inference/go/anthropic/` |
| `EVIDGATE__HEALING__LLM__KEYHEADER` | `bearer` |
| `EVIDGATE__HEALING__LLM__SESSIONHEADER` | `x-opencode-session` |
| `EVIDGATE__HEALING__LLM__APIKEYSECRET` | `EVIDGATE__HEALING__LLM__APIKEY` |
| `EVIDGATE__HEALING__LLM__GLOBALDAILYCAPMICRO` | `8600000` |
| `EVIDGATE__AUTHORING__GENERATION__ROUTING__SMALLMODEL` | `deepseek-v4.1-flash` |
| `EVIDGATE__AUTHORING__GENERATION__ROUTING__LARGEMODEL` | `deepseek-v4.1-flash` |
| `EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOGVERSION` | `go-2026-12-27` |
| `EVIDGATE__AUTHORING__GENERATION__ROUTING__CATALOG` | the JSON below, on one line |

`deepseek-v4.1-flash` costs twice as much at peak (Monday to Friday 01:00 to 04:00 and 06:00 to 10:00 UTC, which is Vietnamese working hours), so the catalog holds the peak price:

```json
[{"model":"deepseek-v4.1-flash","inputUsdPerMTok":0.3,"outputUsdPerMTok":1.2,"cacheReadUsdPerMTok":0.006,
  "cacheWriteUsdPerMTok":0.3,"maxOutputTokens":32768,"structuredOutput":false,
  "priceDate":"2026-12-27","priceSource":"https://opencode.ai/docs/console/go"}]
```

Other models of the same gateway need their own entry, for example `glm-5.3-flash` at 0.15 input, 0.5 output and 0.03 cache read. The zero-data-retention agreement the gateway states runs through 2026-12-31; check it before using the trial after that date. A Go usage limit answers as a rate limit and the generation reads as rate limited.

### Enter the key and compare models

1. Put the catalog above in a file, for example `/tmp/go-catalog.json`.
2. Read the key into the shell without showing it or saving it in the history:
   `printf 'Provider key: '; read -rs EVIDGATE_GENERATION_EVAL_APIKEY; echo; export EVIDGATE_GENERATION_EVAL_APIKEY`
3. Set the rest:
   ```sh
   export EVIDGATE_GENERATION_EVAL_LIVE=1
   export EVIDGATE_GENERATION_EVAL_BASEADDRESS=https://opencode.ai/inference/go/anthropic/
   export EVIDGATE_GENERATION_EVAL_KEYHEADER=bearer
   export EVIDGATE_GENERATION_EVAL_SESSIONHEADER=x-opencode-session
   export EVIDGATE_GENERATION_EVAL_MODELS=deepseek-v4.1-flash
   export EVIDGATE_GENERATION_EVAL_CATALOG_FILE=/tmp/go-catalog.json
   export EVIDGATE_GENERATION_EVAL_MAX_COST_USD=3
   ```
4. With Docker running, from the repository root:
   `dotnet test --project tests/Tenancy.IntegrationTests --filter-method Tenancy.IntegrationTests.AuthoringGenerationEvaluationTests.LiveModelsAreMeasured --explicit only`
5. Read `artifacts/test-results/generation-eval/live/live.md`. When done, `unset EVIDGATE_GENERATION_EVAL_APIKEY`.

For Anthropic directly, leave out the catalog file and both header variables, set the base address to `https://api.anthropic.com/`, name `claude-haiku-5-5,claude-sonnet-5-6` and allow `MAX_COST_USD=20`. To give a trial host the key, set `EVIDGATE__HEALING__LLM__APIKEY` the same way (step 2) or through the secret store.

## Check

1. Start a host pinned to Production with none of the three keys set: it must exit before listening, and the message must name `EVIDGATE__HEALING__LLM__PROVIDER`.
2. Start it with `EVIDGATE__HEALING__LLM__PROVIDER=none`: it must start, and a healing call must return the `provider_disabled` refusal with no request leaving the process and no `healing_llm_call` row.
3. Start it with `EVIDGATE__HEALING__LLM__PROVIDER=mock`: it must refuse the boot, naming the same key (and Development must accept it).
4. Start it with `anthropic` and a base address only: the message must name `EVIDGATE__HEALING__LLM__APIKEYSECRET`. Add a value under that name, then call: the provider must receive one `POST v1/messages` carrying the key in the configured header, and no log line may carry the key.

`tests/Hosts.IntegrationTests/OptionsValidationTests.HealingProvider.cs` holds the whole start-up story in two forms: `Production_Without_A_Provider_Fails_Startup_Naming_The_Key` starts the real Api as a subprocess with the healing keys removed (row 1), and `A_Provider_Selection_Is_Validated_At_Boot` composes the module in a `ServiceCollection` and reads `IOptions<HealingProviderOptions>` for every other selection and refusal, rows 2 to 4 included — the only form that can see a refusal the host's own exit path already reports. `HealingProviderSelectionTests` proves the mock cannot be resolved outside Development, and `HealingLlmApiKeyHandlerTests` proves the key is presented and never logged. The adapter's wire behaviour — headers and body, every stop reason and refusal, the rate-limit wait, the deadline and a broken stream — is covered in `AnthropicMessagesProviderTests` against a local TLS stub.

## Operator note

Every non-Development Api and Worker start now states a provider. Use `none` unless the deployment runs the real provider; the image health check (`scripts/image-db-checks.sh`) and the observability smoke (`scripts/dev/observability-smoke.sh`) set `none` for their throwaway hosts. Add the key to every staging and prod deployment before rolling out this version: the host starts without it, but every healing call then fails as an `error` attempt with nothing sent.
