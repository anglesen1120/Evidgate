namespace Isolation.Tests;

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
public sealed partial class ResolverTests
{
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
        ["evidgate.operator_current_grant"] = "0158_identity_operator_support_access.sql",
        ["evidgate.operator_grant_lookup"] = "0158_identity_operator_support_access.sql",
        ["evidgate.invite_recipient_locale"] = "0166_notification_email.sql",
        ["evidgate.notification_retention"] = "0166_notification_email.sql",
        ["evidgate.support_grant_separation_guard"] = "0158_identity_operator_support_access.sql",
        ["evidgate.support_read_record"] = "0158_identity_operator_support_access.sql",
        ["evidgate.support_access_refused"] = "0158_identity_operator_support_access.sql",
        ["evidgate.operator_session_holder"] = "0158_identity_operator_support_access.sql",
        ["evidgate.support_grant_file"] = "0158_identity_operator_support_access.sql",
        ["evidgate.support_grant_mine"] = "0158_identity_operator_support_access.sql",
        ["evidgate.support_grant_relinquish"] = "0184_identity_support_grant_relinquish.sql",
        ["evidgate.tracker_sync_due"] = "0143_tracker_sync.sql",
        ["evidgate.tracker_consent_sweep"] = "0143_tracker_sync.sql",
        ["evidgate.artifact_sweep_org_ids"] = "0153_evidence_artifact_retention.sql",
        ["evidgate.purge_artifact_metadata"] = "0153_evidence_artifact_retention.sql",
        ["evidgate.platform_operator_manage"] = "0154_operator_identity.sql",
        ["evidgate.operator_session_open"] = "0154_operator_identity.sql",
        ["evidgate.operator_session_use"] = "0154_operator_identity.sql",
        ["evidgate.operator_session_sign_out"] = "0154_operator_identity.sql",
        ["evidgate.operator_sign_in_refused"] = "0154_operator_identity.sql",
        ["evidgate.gate_metric_org_ids"] = "0155_usage_gate_metric_snapshot.sql",
        ["evidgate.record_gate_metric_snapshot"] = "0155_usage_gate_metric_snapshot.sql",
        ["evidgate.read_gate_metric_snapshots"] = "0155_usage_gate_metric_snapshot.sql",
        ["evidgate.platform_setting_bootstrap"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_secret_stage"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_setting_publish"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_setting_view"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_setting_history"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_setting_effective"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_secret_read"] = "0162_identity_platform_settings.sql",
        ["evidgate.platform_secret_retire_unused"] = "0162_identity_platform_settings.sql",
        ["evidgate.healing_switch_set_system_operator"] = "0164_healing_console_switch.sql",
        ["evidgate.magic_link_cleanup"] = "0167_identity_email_magic_link.sql",
        ["evidgate.operator_signed_in_recently"] = "0169_healing_console_switch_recent_sign_in.sql",
        ["evidgate.email_suppression_lift"] = "0170_notification_suppression_preference_invite_cap.sql",
        ["evidgate.api_token_creator_disabled"] = "0171_identity_api_token_audit_actor.sql",
        ["evidgate.stuck_runs"] = "0173_orchestration_run_rerun_and_stuck_repair.sql",
        ["evidgate.mail_diagnostic_request"] = "0177_identity_mail_diagnostic.sql",
        ["evidgate.mail_diagnostic_view"] = "0177_identity_mail_diagnostic.sql",
        ["evidgate.mail_diagnostic_read"] = "0177_identity_mail_diagnostic.sql",
        ["evidgate.mail_diagnostic_finish"] = "0177_identity_mail_diagnostic.sql",
        ["evidgate.usage_plan_publish"] = "0178_usage_plan.sql",
        ["evidgate.usage_plan_list"] = "0178_usage_plan.sql",
        ["evidgate.usage_plan_history"] = "0178_usage_plan.sql",
        ["evidgate.usage_plan_assign"] = "0178_usage_plan.sql",
        ["evidgate.usage_plan_assignment_view"] = "0178_usage_plan.sql",
        ["evidgate.tenant_admin_mail_recipients"] = "0181_support_grant_mail.sql",
        ["evidgate.operator_organization_directory"] = "0182_identity_tenant_directory.sql",
        ["evidgate.operator_grant_usage_org"] = "0182_identity_tenant_directory.sql",
        ["evidgate.script_stability_due"] = "0191_authoring_script_stability.sql",
        ["evidgate.incident_fingerprint_due"] = "0194_healing_incident_fingerprint.sql",
        ["evidgate.incident_context_settle_due"] = "0199_healing_incident_settle.sql",
        ["evidgate.purge_expired_agent_token_issue"] = "0195_identity_service_identity.sql",
        ["evidgate.orgs_with_job_lease_work"] = "0200_orchestration_agent_ingest.sql",
        ["evidgate.service_identity_revoke_all_operator"] = "0203_identity_agent_key_rotation.sql",
    };
}
