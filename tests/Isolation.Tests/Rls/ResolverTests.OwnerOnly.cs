namespace Isolation.Tests;

/// <summary>
/// The registrations the definer sweep compares the catalogue with. The one resolver the app role may not execute: the inner link writer, which the audited link definer calls as
/// its owner so the link and the audit rows it owes commit together. Every other resolver is the app role's own
/// entry point, so both directions of the grant are checked.
/// </summary>
public sealed partial class ResolverTests
{
    /// <summary>The resolver registrations whose EXECUTE the app role must NOT hold.</summary>
    private static readonly HashSet<string> OwnerOnlyResolvers = new(StringComparer.Ordinal)
    {
        "evidgate_resolve.login_link_identity",
    };

    /// <summary>The failure for an owner-only registration that names no documented resolver, or null.</summary>
    private static string? OwnerOnlyRegistrationFailure(string[] documented)
    {
        var unknown = OwnerOnlyResolvers.Except(documented, StringComparer.Ordinal).ToArray();

        return unknown.Length == 0
            ? null
            : $"the owner-only set names [{string.Join(", ", unknown)}], which is not a documented resolver — "
              + "an owner-only exception must name a real resolver";
    }

    /// <summary>The failure for a resolver whose app grant is the reverse of its registration, or null.</summary>
    private static string? AppGrantFailure(ResolverFunction resolver, string key) =>
        resolver.AppCanExecute == OwnerOnlyResolvers.Contains(key)
            ? $"{resolver.Signature}: evidgate_app {(resolver.AppCanExecute ? "executes" : "cannot execute")} it, "
              + "which is backwards: an ordinary resolver is the pre-tenant path's way in, and only the inner link "
              + "writer stays behind its audited definer"
            : null;

    /// <summary>
    /// The <c>SECURITY DEFINER</c> functions outside <c>evidgate_resolve</c>: the owner-side definers of
    /// <c>evidgate</c> — the platform sweeps and the platform-scope writers — which return a count, a set of
    /// ids or stored rows rather than the tenant tuple. Every definer in any non-system schema that is
    /// not in <c>evidgate_resolve</c> must be named here or the suite fails by name, so a new definer
    /// cannot be added without being classified. The value is the migration that creates it.
    /// The operator's dead-letter pair (0104) is the same shape: the page answers rows of the
    /// caller's own tenant scope and the replay answers one transition plus the audit row it
    /// appends, while the org comes from <c>evidgate.current_org_id()</c> rather than an argument,
    /// so neither carries the tenant tuple of a resolver.
    /// </summary>
    private static readonly Dictionary<string, string> OwnerDefinerAllowlist = new(StringComparer.Ordinal)
    {
        ["evidgate.purge_expired_idempotency"] = "0007_platform_idempotency_record.sql:137",
        ["evidgate.audit_org_ids"] = "0015_identity_audit_log.sql:132",
        ["evidgate.expire_pending_invites"] = "0043_identity_invite_flow.sql:177",
        ["evidgate.session_cleanup"] = "0048_identity_session_routes.sql:479",
        ["evidgate.healing_switch_set_system"] =
            "0105_platform_operator_role.sql:244 (first created 0052_healing_switch.sql:211)",
        ["evidgate.reconcile_overdue_runs"] = "0058_reconcile_overdue_running.sql:65",
        ["evidgate.purge_expired_authoring_changes"] = "0067_authoring_authoring_change.sql:283",
        ["evidgate.usage_price_insert_global"] = "0073_usage_price.sql:185",
        ["evidgate.usage_ledger_org_ids"] = "0076_usage_rollup_job.sql:126",
        ["evidgate.orchestration_run_state_event_append"] = "0082_orchestration_run_state_event.sql:120",
        ["evidgate.record_sweep_audit"] = "0088_platform_sweep_audit.sql:138",
        ["evidgate.roll_healing_llm_budget"] = "0107_healing_llm_budget_roll.sql",
        ["evidgate.stale_ai_credit_reserves"] = "0141_ai_credit_consumption.sql",
        ["evidgate.ai_credit_entry_spend"] = "0147_ai_spend_global.sql",
        ["evidgate.stale_ai_transfer_intents"] = "0147_ai_spend_global.sql",
        ["evidgate.exception_expiry_org_ids"] = "0126_policy_expiry_sweep.sql",
        ["evidgate.sweep_expired_exceptions"] = "0126_policy_expiry_sweep.sql",
        ["evidgate.replay_webhook_delivery"] = "0131_policy_webhooks.sql",
        ["evidgate.list_dead_letter_tasks"] = "0104_platform_worker_role.sql:291",
        ["evidgate.replay_dead_letter_task"] = "0104_platform_worker_role.sql:352",
        ["evidgate.operator_grant_org"] = "0115_identity_support_grant.sql:208",
        ["evidgate.operator_grant_id"] = "0115_identity_support_grant.sql:240",
        ["evidgate.operator_grant_read_projects"] = "0115_identity_support_grant.sql:272",
        ["evidgate.operator_grant_ok"] = "0115_identity_support_grant.sql:309",
        ["evidgate.resolve_active_grant"] = "0115_identity_support_grant.sql:348",
        ["evidgate.tracker_sync_due"] = "0143_tracker_sync.sql",
        ["evidgate.tracker_consent_sweep"] = "0143_tracker_sync.sql",
        ["evidgate.gate_metric_org_ids"] = "0155_usage_gate_metric_snapshot.sql",
        ["evidgate.record_gate_metric_snapshot"] = "0155_usage_gate_metric_snapshot.sql",
        ["evidgate.read_gate_metric_snapshots"] = "0155_usage_gate_metric_snapshot.sql",
    };
}
