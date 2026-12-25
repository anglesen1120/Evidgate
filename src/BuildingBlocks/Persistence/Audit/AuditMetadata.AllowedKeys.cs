namespace Evidgate.BuildingBlocks.Persistence.Audit;

// The key list lives beside the main file so that file stays under the size limit.
public static partial class AuditMetadata
{
    /// <summary>The keys handlers may record. Adding one is a review decision.</summary>
    public static readonly IReadOnlySet<string> AllowedKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "email_domain",
        "role_code",
        "role_id",
        "membership_id",
        "slug",
        "status",
        "fields",
        "count",
        "format",
        "range_days",
        "reason",
        "outcome",
        "run_id",
        // Written by the operator definers: which tenant-approved grant admitted the act.
        "support_grant_id",
        // 05.5.1: a rerun audit row names its parent, scope and the evidence revision a subset selected from.
        "parent_run_id",
        "rerun_scope",
        "source_evidence_revision_id",
        // 07.1.1-T4.1: the activation records which revision it moved the pointer from and the mode it stored.
        "previous_id",
        "mode",
        // 02.3.1-T2: login/link/bind rows record which provider authenticated the identity and how an invite bound (names, never an address or subject).
        "provider",
        "via",
        // 02.3.1-T3: the own-profile write records which language the account chose (`vi` / `en`), never free text.
        "locale",
        // F55 (02.3.2-T2.1 AC6): the administrative session revoke records whose session it ended — the member's user id, never the session's credential.
        "target_user_id",
        // The all-sessions admin revoke records how many live sessions one call ended, as a decimal string.
        "revoked_count",
        // The append-only version chain records which version the audited save produced; a number, never content.
        "version_no",
        // 06.2.1: the kind-policy override records the sensitivity the row carried before the write.
        "previous_default_sensitivity",
        // 06.2.2: the kind-policy override records how many redaction rules the write left on the kind — a count, never
        // a pattern — and, when it replaced the declared set, how many it replaced.
        "redaction_rule_count",
        "redaction_rule_count_before",
        // The audited billing reads record which slice of an org's accounting records was read: the period and metric
        // filters (enumerated values), the page bound and whether a continuation was used. None of them is an
        // amount, a price or a free-text name — and never the opaque continuation itself, which is why the row
        // records that one was present instead of its value — so an audit row names the query without recording
        // what it billed.
        "period",
        "metric",
        "limit",
        "has_cursor",
        // A late ledger row the insert guard re-dated records the month it was metered for next to the month it was
        // billed in; both are `YYYY-MM` shapes, never an amount or a key.
        "original_period",
        // A call the redaction gate refused names the catalogue rule that still matched, the 1-based segment it sat in
        // (0 when it sat outside a segment) and the digest of the redaction report that describes it. All three are
        // identifiers or numbers; the text that matched never reaches the row.
        "rule_id",
        "segment_ordinal",
        "report_hash",
        // A tracker import page records which upstream site or team it read and how many issues and requirement writes
        // it made: an opaque id and counts, never issue text.
        "resource_id",
        "issues",
        "requirements_created",
        "requirements_updated",
        // A role profile save records the seed it was cloned from, when it has one: the reviewed seed code and
        // version number, never the profile text or a name.
        "seed_code",
        "seed_version",
        // A generation run records what it produced and under which pins: ids, tier, state, outcome, cost, count
        // and content digests only, never requirement text, profile text, prompt or model output.
        "action",
        "state",
        "model_tier",
        "cost_micro",
        "input_hash",
        "ai_settings_hash",
        "role_profile_hash",
        // An accept of generated drafts records how many links it wrote per kind; counts, never titles.
        "requirement_link_count",
        "bug_link_count",
        // A manual result names the run case it was recorded for and its own row id; a release bind names the release.
        // Ids only, never the tester's note.
        "run_case_id",
        "result_id",
        "release_id",
        // A script generation context read records the case and environment it answered for and how many steps it
        // returned: ids, key and count only, never step text.
        "manual_test_case_id",
        "environment_key",
        "step_count",
        // A registered script records its binding counts and state: counts only, never content or a locator.
        "bound_count",
        "unbound_count",
        "not_applicable_count",
        // An approval records which immutable revision it stored and the lint outcome it accepted.
        "revision_id",
        "lint_state",
        // The evidence revision a close froze the run into.
        "manual_evidence_revision_id",
        // A script stability record names the closed states it moved between, the signal code, the green run count
        // and how many evidence rows it projected: states, codes and counts only, never content or a locator.
        "from_state",
        "to_state",
        "signal",
        "greens",
        "projected",
        // A job's claim, expiry and finish rows name the lease epoch; an expiry also the identity that held it and
        // which path freed it (claim or sweep).
        "epoch",
        "holder_id",
        "source",
        // A hosted run request records which declared origin it named, by id; never the URL.
        "origin_id",

        // A service-identity rotation names the successor row it created; an id only, never key material.
        "rotated_to_id",
    };
}
