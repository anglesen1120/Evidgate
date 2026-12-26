using System.Globalization;

namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    /// <summary>One value for a NOT NULL column the database cannot fill; the store type decides.</summary>
    private static object Value(string table, ScannedColumn column, Guid? forcedId)
    {
        if (forcedId is { } id && string.Equals(column.Name, TenantFkScan.TenantKeyColumn, StringComparison.Ordinal))
        {
            return id;
        }

        // audit_log.actor_type is constrained to a closed list (migration 0015).
        if (string.Equals(table, "public.audit_log", StringComparison.Ordinal)
            && string.Equals(column.Name, "actor_type", StringComparison.Ordinal))
        {
            return "system";
        }

        // Columns whose CHECK constraints name a closed vocabulary or a shape (migrations 0016-0031).
        var special = (table, column.Name) switch
        {
            ("public.ingest_token", "prefix") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.ingest_token", "scopes") => new[] { "run:create" },
            // api_token's prefix is one platform-wide public lookup key: a closed 12-character grammar plus a
            // unique constraint, so the generic 13-character text candidate would trip the CHECK before the
            // composite FK under test; a fresh value per row keeps two generated rows (a valid one and its
            // corrupt sibling) from colliding on the prefix key first.
            ("public.api_token", "prefix") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            // The token's grant: a fresh row names a real catalogue code rather than the generic text
            // candidate, so the shape stays readable next to the permission set the row is created with.
            ("public.api_token", "permissions") => new[] { "run:read" },
            ("public.test_case", "first_seen_commit") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.case_identity_source", "source") => "annotation",
            ("public.test_revision", "commit_sha") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.test_revision", "revision_hash" or "content_sha256" or "assertion_hash") => "sha256:" + new string('a', 64),
            ("public.suite_revision", "revision_hash") or ("public.variant", "variant_hash") => "sha256:" + new string('a', 64),
            ("public.suite", "slug") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.fixture", "fixture_key") or ("public.fixture_revision", "fixture_key") =>
                "fixture" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.fixture_revision", "revision_hash") => "sha256:" + new string('a', 64),
            ("public.fixture_revision", "seed_version") => "v1",
            ("public.fixture_revision", "cleanup_policy") => "drop",
            ("public.fixture_revision", "resource_prefix") => "fx_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..16],
            ("public.fixture_revision", "body_ref") => "seeds/" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8] + ".json",
            ("public.environment_revision", "revision_no") => Interlocked.Increment(ref _revisionNo),
            ("public.manifest", "manifest_hash") or ("public.environment_revision", "revision_hash") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.policy_revision", "hash") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.adapter_capability", "mode") => "full",
            ("public.waiver", "state") => "requested",
            ("public.waiver", "scope") => "case",
            ("public.quarantine_entry", "state") => "active",
            // role.kind is closed to member|service|staff, and membership_role (0097) only accepts a member role.
            ("public.role", "kind") => "member",
            ("public.artifact", "kind") => "trace",
            ("public.artifact", "checksum") => "sha256:" + new string('b', 64),
            ("public.artifact", "sensitivity") => "normal",
            ("public.artifact", "scan_state") => "pending",
            ("public.artifact", "state") => "pending_upload",
            ("public.artifact_kind_policy", "kind") => "trace",
            ("public.artifact_kind_policy", "default_sensitivity") => "normal",
            // redaction_rule (0071) closes `kind` to the contract kinds and `rule_type` to the four-type
            // allowlist, so the generic text candidate is rejected by both CHECKs; `name_pattern` stays generic on
            // purpose — 13 lowercase alphanumerics satisfy the 1..128 bounded-charset CHECK, and a value unique per
            // generated row keeps the (org_id, project_id, kind, rule_type, name_pattern) key from colliding with the
            // valid row the corrupt one is compared to.
            ("public.redaction_rule", "kind") => "trace",
            ("public.redaction_rule", "rule_type") => "header",
            ("public.producer_slot", "shard_index") => 1,
            // run_repair.action is closed to the two repair steps the stuck-run sweep records.
            ("public.run_repair", "action") => "reconcile_retry",
            // draft.kind and draft.base_commit carry checks: a declared kind and a 7 to 64 char lowercase hex sha.
            ("public.draft", "kind") => "ai",
            ("public.draft", "base_commit") => "abcdef1",
            ("public.feature_node", "kind") => "module",
            ("public.feature_node", "position") or ("public.checklist_item", "position") =>
                Interlocked.Increment(ref _authoringPosition),
            ("public.checklist_item" or "public.manual_test_case", "priority") => "high",
            ("public.checklist_item" or "public.manual_test_case", "state") => "draft",
            ("public.checklist_item" or "public.manual_test_case", "source") or ("public.authoring_version", "source") => "manual",
            ("public.manual_test_case", "steps") => "{}",
            ("public.manual_test_case", "code") =>
                "PROBE-" + Interlocked.Increment(ref _authoringCode).ToString("D3", CultureInfo.InvariantCulture),
            ("public.authoring_version", "entity_kind") => "feature_node",
            ("public.authoring_version", "change_kind") => "create",
            ("public.authoring_version", "content_hash") => "sha256:" + new string('c', 64),
            // requirement and requirement_version (0132) close their vocabulary in CHECKs the generic text
            // candidate cannot satisfy; every other member is generic or defaulted.
            ("public.requirement", "kind") => "epic",
            ("public.requirement_version", "source") => "manual",
            ("public.requirement_version", "content_hash") => "sha256:" + new string('e', 64),
            // An account is born empty (0141 guard): credit reaches it only through an entry.
            ("public.ai_credit_account", "balance_micro") => 0L,
            // ai_credit_entry (0135) closes kind to six tokens and payload_hash to the content address; a grant
            // is the one kind that needs no call, so the nullable call_id stays unset.
            ("public.ai_credit_entry", "kind") => "grant",
            ("public.ai_credit_entry", "payload_hash") => "sha256:" + new string('f', 64),
            ("public.ai_transfer_intent", "request_hash") => "sha256:" + new string('b', 64),
            // authoring_change (0067) closes change_type to four tokens and wants a non-empty
            // affected_versions object, so the generic text and '{}' candidates are both rejected before
            // a composite FK under test is reached. A comment payload needs its body and no other member,
            // and a comment is the one type whose pending row never takes the structural-overlap lock.
            ("public.authoring_change", "change_type") => "comment",
            ("public.authoring_change", "payload") => "{\"body\":\"probe\"}",
            ("public.authoring_change", "affected_versions") =>
                "{\"" + Guid.CreateVersion7().ToString("D", CultureInfo.InvariantCulture) + "\":1}",
            // checklist_item_lineage (0150) closes relation to merged_into or split_from, so the generic text candidate
            // is rejected before any composite foreign key under test is reached.
            ("public.checklist_item_lineage", "relation") => "merged_into",
            // authoring_intake (0133) ties kind to media type and to inline text or an artifact; the text shape is
            // the default and the resolver switches to the artifact shape when the artifact key is under test.
            ("public.authoring_intake", "kind") => "text",
            ("public.authoring_intake", "media_type") => "text/plain",
            ("public.authoring_intake_slot", "slot") => Interlocked.Increment(ref _intakeSlot) % 64,
            // authoring_generation (0148) closes action, output_kind and model_tier to token lists, holds the
            // intake ids as a JSON array and the content addresses in the sha256 grammar; the rest are generic
            // or defaulted, and the nullable AI run and accept columns stay unset.
            // authoring_result_text (0213) holds one to twelve statements and one of the two text kinds.
            ("public.authoring_result_text", "output_kind") => ResultRunKind,
            ("public.authoring_result_text", "statements") => "[{}]",
            ("public.authoring_generation", "action") => "checklist",
            ("public.authoring_generation", "output_kind") => "checklist",
            ("public.authoring_generation", "model_tier") => "small",
            ("public.authoring_generation", "intake_ids") => "[]",
            ("public.authoring_generation", "input_hash" or "cache_key" or "request_hash") =>
                "sha256:" + new string('a', 64),
            // authoring_generation_cache (0156) closes action, holds content addresses in the sha256 grammar and keeps
            // one answer per project and key, so the key is fresh for each row.
            ("public.authoring_generation_cache", "action") => "checklist",
            ("public.authoring_generation_cache", "cache_key") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
                    + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.authoring_generation_cache", "input_hash" or "output_hash" or "ai_settings_content_hash"
                or "role_profile_content_hash" or "run_note_hash") => "sha256:" + new string('a', 64),
            // test_report closes scope_kind, language and the content address in CHECKs, and wants non-empty
            // selected_ids and sections arrays, so the generic text and '{}' candidates are rejected first.
            ("public.test_report", "scope_kind") => "requirements",
            ("public.test_report", "language") => "en",
            ("public.test_report", "selected_ids") =>
                "[\"" + Guid.CreateVersion7().ToString("D", CultureInfo.InvariantCulture) + "\"]",
            ("public.test_report", "sections") => "[\"test_plan\"]",
            ("public.test_report", "content_hash") => "sha256:" + new string('d', 64),
            // test_report_share's prefix is a closed 12-character platform-wide key, and its expiry must fall
            // within 90 days of creation, which the generic 400-day timestamp does not.
            ("public.test_report_share", "prefix") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12],
            ("public.test_report_share", "expires_at") => DateTimeOffset.UtcNow.AddDays(1),
            ("public.project", "case_prefix") =>
                "P" + Interlocked.Increment(ref _casePrefix).ToString("D4", CultureInfo.InvariantCulture),
            ("public.producer_slot", "producer_id") => "shard-1",
            // The usage ledger, roll-up and quota counter (0046/0047/0077) close their vocabulary in
            // CHECKs the generic text rule cannot satisfy: `metric` is the plan §4 list and `period` is
            // its `YYYY-MM` shape. `billing_key` stays generic on purpose — the generic candidate is 13
            // characters and unique per generated row, which is what `unique (org_id, billing_key)` needs
            // so the corrupt row never trips the dedupe key before the composite FK under test.
            ("public.usage_ledger_entry" or "public.usage_rollup" or "public.quota_counter", "metric") => "results",
            ("public.usage_ledger_entry" or "public.usage_rollup" or "public.quota_counter", "period") => "2026-10",
            // 0098 closes `payload_hash` to the 00 §7 content address, which the generic text candidate fails; no
            // unique key covers it, so one constant digest serves every generated ledger row.
            ("public.usage_ledger_entry", "payload_hash") => "sha256:" + new string('a', 64),
            // usage_price (0073) closes `metric` to the same list and its `currency` to three uppercase
            // letters, which the generic text candidate (13 chars) fails; every other constrained member is
            // either nullable (`effective_to`, `included_quota`) or satisfied by the generic candidate
            // (`unit_price`'s 1, the identity `id`, and `effective_from`'s timestamp).
            ("public.usage_price", "metric") => "results",
            ("public.usage_price", "currency") => "USD",
            // evidence_revision (0049) closes `completeness` to the 00 §8.5 pair, so the generic text
            // candidate is rejected there; `manifest_hash` is generic on purpose (13 characters is
            // inside the 1-200 CHECK) and `missing` keeps its '{}' default, which is what the
            // "complete has no missing codes" CHECK requires. `revision_no` is pinned to 1 because the
            // table's BEFORE INSERT trigger refuses anything but the run's max + 1: every generated
            // revision row is the first revision of a run this factory created for the same org, so a
            // shared counter (environment_revision above) would hand a fresh run revision 2 and the
            // trigger would answer 23514 before the composite FK under test is reached.
            ("public.evidence_revision", "completeness") => "complete",
            ("public.evidence_revision", "revision_no") => 1,
            // evaluation (0059) closes completeness, outcome, decision and mode to the evaluator's wire
            // tokens, and its two content addresses to the 00 §7 sha256 shape: the generic text candidate
            // satisfies none of them. `missing`/`reasons` keep their '{}' default (a CHECK rejects the
            // generic {"probe"} element), and the live key is satisfiable because every generated row gets
            // a freshly created run and policy revision.
            // release_decision (0129) closes completeness and decision, wants a JSON array of components and a
            // content address that is unique per row (the dedupe key is (org, release, policy revision, hash)).
            ("public.release_decision", "completeness") => "complete",
            ("public.release_decision", "decision") => "PASS",
            ("public.release_decision", "component_evaluations") => "[]",
            ("public.release_decision", "inputs_hash") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.evaluation", "completeness") => "complete",
            ("public.evaluation", "outcome") => "all_passed",
            ("public.evaluation", "decision") => "PASS",
            ("public.evaluation", "mode") => "live",
            // A fresh frozen revision per generated row: evaluation's live key is
            // (org_id, run_id, evidence_revision) where mode = 'live', and the corrupt row reuses the valid
            // row's run, so a constant would collide on that index (23505) before the composite FK under test
            // is reached.
            ("public.evaluation", "evidence_revision") => Interlocked.Increment(ref _evaluationRevision),
            ("public.evaluation", "policy_hash" or "exceptions_hash") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            // The LLM gateway tables (0054) close `purpose`, `status` and `period` in CHECKs the generic
            // text candidate cannot satisfy. `purpose` is deliberately the one value whose row needs NO
            // incident: `incident_id`/`candidate_id` are nullable and therefore left unset, so
            // healing_llm_call_incident_required_check holds (it demands an incident only for the other
            // purposes) together with the authoring CHECK that wants both attribution columns null.
            ("public.healing_llm_call", "purpose") => "authoring_generation",
            ("public.healing_llm_call", "status") => "ok",
            // healing_optin's live key is (org_id, provider) while state is requested/active, so a fresh lowercase
            // provider per generated row keeps generated siblings from colliding on that key first.
            ("public.healing_optin", "provider") =>
                "mock" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8],
            ("public.healing_optin", "scope") => "{\"all\": true}",
            // evidence's redaction_report_hash is the content-address grammar; provider and categories are generic.
            ("public.cross_border_transfer_evidence", "redaction_report_hash") => "sha256:" + new string('a', 64),
            // healing_redaction_report (0136) closes `purpose` like the call ledger and wants a sha256 content address.
            ("public.healing_redaction_report", "purpose") => "authoring_generation",
            // ai_transfer_intent (0147) closes `purpose` the same way.
            ("public.ai_transfer_intent", "purpose") => "authoring_generation",
            ("public.healing_redaction_report", "report_hash") => "sha256:" + new string('a', 64),
            ("public.healing_llm_budget", "period") => "daily",
            // planned_execution's execution_key is the 00 §7 sha256 hex and its unique key is
            // (org_id, run_id, execution_key), so a constant would collide with the valid row the
            // corrupt attempt inserts just before it: a fresh 64-hex value per generated row.
            ("public.planned_execution", "execution_key") =>
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.planned_execution", "variant_hash") => "sha256:" + new string('a', 64),
            ("public.planned_execution", "shard_id") => "shard-1",
            // case_attempt's execution_key is the 00 §7 sha256 hex and its unique key is
            // (org_id, run_id, execution_key, attempt_no), so a constant would collide with the valid
            // row the corrupt attempt inserts just before it: a fresh 64-hex value per generated row.
            // Its composite FK to planned_execution fills the column from the parent, so this rule is
            // only reached when the parent lookup did not set it.
            ("public.case_attempt", "execution_key") =>
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            // case_attempt's unique key is (org_id, run_id, execution_key, attempt_no) and the corrupt
            // row reuses the valid row's run_id and execution_key, so a constant attempt_no would
            // collide on that key (23505) before the composite FK under test is reached: a fresh
            // number per generated row, like planned_execution's execution_key above.
            ("public.case_attempt", "attempt_no") => Interlocked.Increment(ref _attemptNo),
            ("public.case_attempt", "raw_status") => "passed",
            ("public.case_attempt", "normalized_status") => "passed",
            // incident's execution_key is the sha256 hex (CHECK ^[0-9a-f]{64}$) and part of its run key, so
            // a fresh value per generated row keeps the corrupt sibling from colliding on that key first.
            ("public.incident", "execution_key") =>
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.incident_label", "label") => "unknown", // closed CHECKs; a human row has an author and no rule
            ("public.incident_label", "label_source") => "human",
            ("public.incident_label", "evidence_refs") => "[]", // the generic '{}' is not an array
            ("public.incident_attempt", "result") => "failed",
            // healing_candidate checks these; its unique key holds candidate_hash, so each row gets a fresh one.
            ("public.healing_candidate", "strategy") => "role",
            ("public.healing_candidate", "uniqueness") => "proven",
            ("public.healing_candidate", "rule_version") => "locator-rules-v1",
            ("public.healing_candidate", "candidate_hash") => $"sha256:{Guid.NewGuid():N}{Guid.NewGuid():N}",
            ("public.healing_candidate", "base_content_hash" or "context_hash") => "sha256:" + new string('a', 64),
            ("public.healing_candidate", "confidence") => 0.5m,
            // event's execution_key is the 00 §7 sha256 hex (0034 CHECK ^[0-9a-f]{64}$), its type is the
            // envelope's dotted lower_snake shape and its payload_hash is the 00 §7 RFC 8785 content
            // address (0034 CHECK ^sha256:[0-9a-f]{64}$): the generic text rule satisfies none of the three.
            ("public.event", "execution_key") => new string('a', 64),
            ("public.event", "type") => "test.step",
            ("public.event", "payload_hash") => "sha256:" + new string('a', 64),
            // event's unique key is (org_id, run_id, producer_id, sequence) and the corrupt row reuses the
            // valid row's run_id and producer_id, so a constant sequence would collide on that key (23505)
            // before the composite FK under test is reached: a fresh number per generated row, like
            // case_attempt's attempt_no above.
            ("public.event", "sequence") => Interlocked.Increment(ref _sequence),
            // project_ai_settings (0064) is the append-only guidance chain. Its `content_hash` is the 00 §7 content
            // address (CHECK ^sha256:[0-9a-f]{64}$) and `languages` is closed to the two G1 locales with a
            // cardinality 1..2 / `<@ {vi,en}` CHECK, so the generic text and text[] candidates are both rejected by
            // the table before a composite FK under test is reached. Every other constrained member has a default
            // (`description`, `writing_style`, … are `not null default ''`), and `template_code`/`template_version`
            // are nullable and written as a pair, so leaving them unset satisfies `project_ai_settings_template_check`.
            // `version_no` stays the generic 1: the unique key is (org_id, project_id, version_no) and the corrupt row
            // differs from the valid one in its org and parent, never only in the version.
            ("public.project_ai_settings", "content_hash") => "sha256:" + new string('d', 64),
            ("public.project_ai_settings", "languages") => new[] { "en" },
            // Role profiles (0145): the version's content is a JSON object (the generic '{}' satisfies the
            // type and size CHECK) and its hash is the content address; `role_profile_use` closes `source`
            // to the two backing tokens and its exclusive CHECK binds the visible profile id to the version
            // key the resolver fills in. The catalogue's closed tokens matter only if a row is ever generated.
            ("public.role_prompt_template", "output_kind") => "checklist",
            ("public.role_prompt_template", "locale") => "en",
            ("public.role_prompt_template", "content_hash") => "sha256:" + new string('a', 64),
            ("public.role_profile_version", "content_hash") => "sha256:" + new string('e', 64),
            ("public.role_profile_use", "source") => "custom",
            ("public.role_profile_use", "run_note_hash") => "sha256:" + new string('f', 64),
            // ai_settings_use (0163) closes source to the two backing tokens and its exclusive CHECK binds the
            // saved shape to a real settings version, which the resolver fills from the parent pin row.
            ("public.ai_settings_use", "source") => "saved",
            // masking_event (0066) closes `pattern_class` to the scanner's three classes and `action` to the scan's
            // two decisions, so the generic text candidate satisfies neither CHECK; `hit_count`'s generic 1 already
            // satisfies `hit_count > 0`. The composite FK fills `artifact_id` from the parent's tenant.
            ("public.masking_event", "pattern_class") => "aws_access_key",
            ("public.masking_event", "action") => "flagged",
            // release_component (0072) closes `digest` to the content-address grammar (CHECK
            // ^sha256:[0-9a-f]{64}$), which the generic text candidate satisfies nowhere. `component_key`'s
            // candidate is 13 lowercase alphanumerics and fits the key grammar; the composite FKs fill
            // `release_id` and `environment_revision_id` from parents of the same org, and the trigger allows
            // the insert because every generated parent release is a draft.
            ("public.release_component", "digest") => "sha256:" + new string('e', 64),
            // billing_statement closes `kind` to the one statement kind, `period` to the `YYYY-MM` shape,
            // `currency` to three uppercase letters and `content_hash` to the lowercase sha256 hex, so the
            // generic text candidate satisfies none of them. The generic `{}` candidate is an object and
            // inside the document's size cap, and `total_amount`/`line_count` accept the generic numbers.
            ("public.billing_statement", "kind") => "invoice",
            ("public.billing_statement", "period") => "2026-10",
            ("public.billing_statement", "currency") => "USD",
            ("public.billing_statement", "content_hash") => new string('a', 64),
            // webhook_endpoint (0131) closes `url` to https, `secret_hint` to exactly four characters and holds a
            // partial unique key on (org_id, project_id, url): a fresh URL per row keeps a corrupt sibling from
            // colliding on that key before the composite FK under test is reached. The delivery's one event type
            // is a closed list.
            ("public.webhook_endpoint", "url") =>
                "https://probe" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12] + ".example/hook",
            ("public.webhook_endpoint", "secret_hint") => "abcd",
            ("public.webhook_outbound_delivery", "event_type") => "evaluation.created",
            // support_grant.scopes has a shape CHECK and expires_at must fall within 72 hours of creation, so
            // the generic "probe" and the 400-day timestamp are both refused.
            // platform_operator.issuer must be https; the grant's separation guard only accepts Google's.
            ("public.platform_operator", "issuer") => "https://accounts.google.com",
            ("public.platform_operator", "subject") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.support_grant", "scopes") => new[] { "case:read" },
            // An assignment copies its revision's ceilings (a composite foreign key), its seq must pass the newest
            // of the org and its request hash is a SHA-256; a revision's (code, seq) is unique.
            ("public.usage_plan_revision", "code") => "p" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.usage_plan_revision" or "public.usage_plan_assignment", "results_limit") => 5L,
            ("public.usage_plan_revision" or "public.usage_plan_assignment", "ai_credit_limit_micro") => 0L,
            ("public.usage_plan_assignment", "seq") => Interlocked.Increment(ref _sequence),
            ("public.legal_acceptance", var name) when AcceptanceValues.TryGetValue(name, out var accepted) => accepted,
            ("public.usage_plan_assignment", "request_key") => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ("public.usage_plan_assignment", "request_hash") =>
                (byte[])[.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()],
            ("public.support_grant", "expires_at") => DateTimeOffset.UtcNow.AddHours(1),
            ("public.tracker_oauth_state", "state_hash") =>
                (byte[])[.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()],
            // The tracker tables (0139) close provider, kind and the item digest in CHECKs the generic text candidate
            // cannot satisfy; every other constrained member is generic (13 characters sit inside its length bounds).
            ("public.tracker_connection" or "public.tracker_oauth_state" or "public.tracker_issue_operation", "provider") => "jira_cloud",
            // A filing's content address and evidence link are closed shapes (0183); its state stays the default reserved.
            ("public.tracker_issue_operation", "content_hash") => "sha256:" + new string('a', 64),
            ("public.tracker_issue_operation", "evidence_url") => "https://evidgate.test/projects/probe/runs/probe",
            // A bug, because only a bug item may be linked (0149).
            ("public.tracker_item", "kind") => "bug",
            ("public.tracker_item", "content_hash") => "sha256:" + new string('a', 64),
            // tracker_sync (0143) closes the selection address in a CHECK the generic text candidate cannot satisfy;
            // its selection jsonb keeps the generic '{}' object and next_sync_at stays in the future.
            ("public.tracker_sync", "selection_hash") => "sha256:" + new string('a', 64),
            // imported test identities (0157): name_hash is the content address and state is closed; a fresh
            // insert is unmapped with every decision column null, which satisfies the decision CHECK.
            ("public.case_import_identity", "name_hash") => "sha256:" + new string('a', 64),
            ("public.case_import_identity", "state") => "unmapped",
            // notification (0166) closes template, locale and the recipient shape in CHECKs; its params stay the generic
            // '{}' object, which the table's validator accepts, and the recipient carries the bare address shape.
            ("public.notification", "template") => "invite",
            ("public.notification", "locale") => "en",
            ("public.notification", "recipient_email") =>
                "probe" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8] + "@example.test",
            // notification_preference (0170) closes category to the one optional category.
            ("public.notification_preference", "category") => "quota_warning",
            // generated_script (0174) closes the hashes to the content-address grammar and lint_state to its
            // three tokens; the counts and the case version are inside their CHECKs at the generic 1. The
            // revision guard (0186) demands unbound_count = 0, so the valid row has none unbound (sum 1 + 0 + 1).
            ("public.generated_script", "environment_url_hash" or "content_hash") => "sha256:" + new string('a', 64),
            // generated_script_run (0191) is born excluded so its build CHECK passes without a whole build: an
            // excluded row carries a reason, and the evidence row of one revision is one row per script and run.
            ("public.generated_script_run", "outcome") => "excluded",
            ("public.generated_script_run", "reason") => "origin_not_ci",
            ("public.generated_script_run", "run_origin") => "unknown",
            ("public.generated_script_run", "revision_no") => Interlocked.Increment(ref _scriptRunRevisionNo),
            ("public.generated_script", "lint_state") => "unavailable",
            ("public.generated_script", "unbound_count") => 0,
            // generated_script_step's unbound shape carries a closed reason and no locator; the reason is set
            // as a required nullable column in the resolver.
            ("public.generated_script_step", "binding_state") => "unbound",
            ("public.generated_script_step", "binding_source") => "none",
            ("public.generated_script_step", "reason") => "no_candidate",
            // invite_mail_secret's sealed_token is any text not starting with the token prefix; the generic text
            // candidate satisfies both bounds, and invite_version's generic 1 satisfies its floor.
            // manual_result (0172) closes its status in a CHECK the generic text cannot satisfy.
            ("public.manual_result", "status") => "passed",
            // A second result of one run case needs its own seq (a filing sibling takes a result of its own).
            ("public.manual_result", "seq") => Interlocked.Increment(ref _sequence),
            // manual_evidence_revision (0176) bounds results to a non-empty array and hashes content as sha256.
            ("public.manual_evidence_revision", "results") =>
                "[{\"manual_test_case_id\":\"018f0000-0000-7000-8000-000000000001\","
                + "\"authoring_version_id\":\"018f0000-0000-7000-8000-000000000002\","
                + "\"run_case_id\":\"018f0000-0000-7000-8000-000000000003\","
                + "\"result_id\":null,\"status\":null,\"executed_at\":null}]",
            ("public.manual_evidence_revision", "content_hash") => "sha256:" + new string('c', 64),
            // job_spec (0189) holds one row per (org, hash) and closes the hash to the sha256 grammar;
            // a fresh hash per generated row keeps the corrupt sibling from colliding on that key, and
            // the generic '{}' jsonb document satisfies the object check.
            ("public.job_spec" or "public.job", "job_spec_hash") =>
                "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
                    + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            // service_identity (0195) holds a DER SubjectPublicKeyInfo of exactly 91 bytes and an expiry inside
            // 8760 hours of creation: the generic 32 bytes and the 400-day timestamp are both refused.
            ("public.service_identity", "public_key") => new byte[91],
            ("public.service_identity", "expires_at") => DateTimeOffset.UtcNow.AddDays(30),
            ("public.agent_token_issue", "expires_at") => DateTimeOffset.UtcNow.AddDays(30),
            // job (0198) closes the shard grammar and holds one row per (org, run, shard, attempt).
            ("public.job", "shard_id") => "shard-" + Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture),
            // hosted_egress_origin (0204) closes the host to a dotted lower-case name and holds one live site per project.
            ("public.hosted_egress_origin", "host") =>
                "site" + Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture) + ".example.test",
            _ => (object?)null,
        };

        if (special is not null)
        {
            return special;
        }

        return WithoutTypeModifier(column.StoreType) switch
        {
            "bytea" => new byte[32],
            "uuid" => Guid.CreateVersion7(),
            "text" or "character varying" => "probe" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8],
            "jsonb" => "{}",
            "timestamp with time zone" => DateTimeOffset.UtcNow.AddDays(400),
            "date" => DateOnly.FromDateTime(DateTime.UtcNow),
            "integer" => 1,
            "smallint" => (short)1,
            "bigint" => 1L,
            "numeric" => 1m,
            "boolean" => false,
            "text[]" => new[] { "probe" },
            _ => throw new InvalidOperationException(
                $"TenantRowFactory has no value rule for {table}.{column.Name} of type '{column.StoreType}', which is NOT NULL "
                + "without a default: add its store type to the generator instead of skipping the table"),
        };
    }

    /// <summary>
    /// The store type without its modifier, so one rule covers every precision and length:
    /// <c>numeric(12,6)</c> (0054's caps and costs) and the parameterised <c>character varying(64)</c> or
    /// <c>timestamp(3) with time zone</c> forms match the <c>numeric</c>/<c>character varying</c>/
    /// <c>timestamp with time zone</c> arms instead of falling through to the "no value rule" error.
    /// </summary>
    private static string WithoutTypeModifier(string storeType)
    {
        var open = storeType.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
        {
            return storeType;
        }

        var close = storeType.IndexOf(')', open);
        return close < 0
            ? storeType
            : (storeType[..open] + storeType[(close + 1)..]).Trim();
    }

    /// <summary>The parent row for <paramref name="org"/>: the generated one, or (when allowed) a freshly created and inserted one.</summary>
    private async Task<GeneratedRow> ResolveParentAsync(
        string table,
        Guid org,
        Guid? forcedId,
        bool createMissingParents,
        CancellationToken cancellationToken)
    {
        if (_created.TryGetValue((table, org), out var existing))
        {
            return existing;
        }

        if (!createMissingParents)
        {
            throw new InvalidOperationException(
                $"no {table} row was generated for org {org}: the corrupt row's parents must already exist "
                + "(create the valid row for both orgs before asking for the corruption)");
        }

        return await CreateAsync(table, org, forcedId, cancellationToken);
    }

    /// <summary>
    /// A corrupt row that reuses the valid row's parent would answer 23505 before the composite foreign key under
    /// test: a generated_script_step repeats its script and step number, a job_lease its job's one active lease.
    /// A sibling parent of its own org keeps that key distinct unless that parent's foreign key is the corruption.
    /// </summary>
    private async Task KeepUniqueKeyDistinctAsync(
        string table, Guid org, string? corruptedForeignKey, Dictionary<string, object> values, CancellationToken cancellationToken)
    {
        (string Parent, string Column, string ForeignKey)? shared = table switch
        {
            "public.generated_script_step" =>
                ("public.generated_script", "script_id", "generated_script_step_script_fk"),
            "public.job_lease" => ("public.job", "job_id", "job_lease_job_fk"),
            _ => null,
        };
        if (shared is { } key
            && corruptedForeignKey is not null
            && !string.Equals(corruptedForeignKey, key.ForeignKey, StringComparison.Ordinal))
        {
            var sibling = await CreateBesideCacheAsync(key.Parent, org, cancellationToken);
            values[key.Column] = sibling.Values[TenantFkScan.TenantKeyColumn];
        }
    }
}
