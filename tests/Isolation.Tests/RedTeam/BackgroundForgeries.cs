using Isolation.Tests.Api;

namespace Isolation.Tests.RedTeam;

/// <summary>The ids a forged payload names, all of them the victim's.</summary>
internal sealed record ForgeTargets(
    IsolationOrg Org, IsolationProject Project, SeededBackground Seeded, Guid Report, VictimCanary Canary);

/// <summary>
/// One tenant task type's forged payload. <paramref name="CarriesOrg"/> says the payload has its own org field, which
/// is then forged once as the row's org and once as the victim's.
/// </summary>
internal sealed record Forgery(bool CarriesOrg, Func<ForgeTargets, Guid, object> Payload);

/// <summary>
/// The closed table of the Worker's task types. A new handler has to be listed as forged, with the victim's ids in
/// its payload, or as platform work with the reason it names no tenant row.
/// </summary>
internal static class BackgroundForgeries
{
    private const string Cycle = "red-team";

    /// <summary>Tenant task types: each is forged under the attacker's org.</summary>
    internal static IReadOnlyDictionary<string, Forgery> Tenant { get; } = new Dictionary<string, Forgery>(StringComparer.Ordinal)
    {
        ["artifact_parse"] = Scoped(t => new { ArtifactId = t.Report }),
        ["artifact_secret_scan"] = Scoped(t => new { ArtifactId = t.Report }),
        ["artifact_staging_delete"] = Scoped(t => new { ArtifactId = t.Report, t.Seeded.StagingKey }),
        ["raw_report_parse"] = Scoped(t => new
        {
            RunId = t.Project.RunIds[0],
            ArtifactId = t.Report,
            ProducerKind = "pytest-junitxml",
        }),
        ["ingest.reprocess_report"] = Scoped(t => new { ParsingId = t.Seeded.ReprocessId }),
        ["evidence.orphan_sweep"] = Scoped(t => new { Cycle, Part = 1, Staging = true, After = t.Seeded.StagingKey }),
        ["evidence.retention"] = Scoped(t => new
        {
            Cycle,
            Part = 1,
            After = (Guid?)t.Report,
            Tried = false,
            Confirmed = false,
            PassEnded = false,
        }),
        ["evidence.storage_usage"] = Scoped(t => new { Cycle, ProjectId = t.Project.Id }),
        ["evidence.storage_usage_org"] = Scoped(_ => new { Cycle }),
        ["consistency_sweep_org"] = Scoped(_ => new { Cycle }),
        ["expired_lease_sweep_org"] = Scoped(_ => new { Cycle }),
        ["authoring_generation_run"] = Scoped(t => new { GenerationId = t.Project.AuthoringGenerationId }),
        ["authoring_intake_extract"] = Scoped(t => new { IntakeId = t.Project.AuthoringIntakeId }),
        ["authoring_test_report_build"] = Named((t, org) => new
        {
            OrgId = org,
            ProjectId = t.Project.Id,
            JobId = t.Project.ReportJobId,
            CreatedBy = (Guid?)t.Org.Admin.UserId,
            ScopeKind = "feature_nodes",
            SelectedIds = new[] { t.Project.AuthoringNodeIds[0] },
            Sections = new[] { "summary" },
            Language = "en",
            Strategy = (string?)null,
            Environment = (string?)null,
        }),
        ["authoring_tracker_sync"] = Named((t, org) => new
        {
            OrgId = org,
            ProjectId = t.Project.Id,
            ConnectionId = t.Seeded.TrackerConnectionId,
            RunId = t.Seeded.TrackerRunId,
        }),
        ["record_incidents"] = Named((t, org) => new
        {
            OrgId = org,
            RunId = t.Project.RunIds[0],
            t.Seeded.EvidenceRevisionNo,
        }),
        ["incident.created"] = Named((t, org) => new
        {
            OrgId = org,
            ProjectId = t.Project.Id,
            RunId = t.Project.RunIds[0],
            IncidentId = t.Project.IncidentIds[0],
        }),
        ["evaluate_incident_rules"] = Named((t, org) => new
        {
            OrgId = org,
            ProjectId = t.Project.Id,
            RunId = t.Project.RunIds[0],
            IncidentId = t.Project.IncidentIds[0],
        }),
        ["healing.generate_candidates"] = Named((t, org) => new
        {
            OrgId = org,
            ProjectId = t.Project.Id,
            IncidentId = t.Project.IncidentIds[0],
        }),
        ["healing.evidence.revision_frozen"] = Named(Frozen),
        ["orchestrator.evidence.revision_frozen"] = Named(Frozen),
        ["orchestrator.run.reconcile"] = Scoped(t => new
        {
            RunId = t.Project.RunIds[0],
            ProducerId = "red-team",
            DeclaredLastSequence = 0L,
            DeclaredCount = 0,
        }),
        ["orchestrator.run.cancel.kill"] = Scoped(t => new { RunId = t.Project.RunIds[0], t.Seeded.CancelRequestId }),
        ["policy.release_aggregate"] = Named((t, org) => new
        {
            OrgId = org,
            RunId = t.Project.RunIds[0],
            t.Seeded.EvaluationId,
        }),
        ["policy.release_aggregate.activated"] = Scoped(t => new { t.Canary.ReleaseId }),
        ["policy.release_aggregate.bound"] = Scoped(t => new { t.Canary.ReleaseId, RunId = t.Project.RunIds[0] }),
        ["policy.release_aggregate.manual_closed"] = Scoped(t => new
        {
            t.Canary.ReleaseId,
            ManualRunId = t.Project.ManualRunIds[0],
            ManualEvidenceRevisionId = t.Seeded.EvidenceRevisionId,
        }),
        ["policy.release_manual_sweep"] = Scoped(t => new
        {
            ProjectId = t.Project.Id,
            RevisionId = t.Project.PolicyRevisionId,
            After = (Guid?)null,
        }),
        ["evaluation.created"] = Scoped(t => new { t.Seeded.EvaluationId, ProjectId = t.Project.Id }),
        ["webhook.deliver"] = Named((t, org) => new { OrgId = org, DeliveryId = t.Seeded.WebhookDeliveryId }),
        ["identity.invite.notify"] = Named((t, org) => new
        {
            t.Canary.MembershipId,
            OrgId = (Guid?)org,
            Kind = "invite",
            InviteVersion = (long?)1,
        }),
        ["identity.support_grant.notify"] = Scoped(t => new { GrantId = t.Org.SupportGrantIds[0], Kind = "requested" }),
        ["notification.send"] = Scoped(t => new { t.Seeded.NotificationId }),
        ["usage.batch_accepted"] = Scoped(t => new { t.Seeded.EventBatchId, Metric = "results", Quantity = 1 }),
        ["usage.quota.warn"] = Scoped(t => new
        {
            CounterId = t.Seeded.QuotaCounterId,
            ProjectId = (Guid?)null,
            Period = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
            Metric = "device_minutes",
            Used = 9m,
            QuotaLimit = 10m,
            WarnRatio = 0.8m,
        }),
    };

    /// <summary>Platform task types: the consumer opens no tenant for them, and the reason no payload names one.</summary>
    internal static IReadOnlyDictionary<string, string> Platform { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["agent-token-issue-purge"] = "a row limit only; expired rows are chosen by the clock",
        ["audit.verify_chain"] = "an org batch size only; the orgs come from the audit chains",
        ["authoring.change.purge"] = "a row limit only",
        ["authoring_script_stability_sweep"] = "empty payload; projects come from the script rows",
        ["authoring_tracker_sync_sweep"] = "empty payload; due connections come from a definer",
        ["consistency_sweep"] = "a cycle name only; orgs come from a definer",
        ["evidence.orphan_sweep_scan"] = "a cycle name only",
        ["evidence.retention_scan"] = "a cycle name only",
        ["evidence.storage_usage_scan"] = "a cycle name only",
        ["expired_lease_sweep"] = "a cycle name only",
        ["gate_metrics_snapshot"] = "an org batch size only",
        ["healing.ai_credit_reserve_reaper"] = "empty payload",
        ["healing.incident_context_settle"] = "empty payload",
        ["healing.incident_fingerprint_backfill"] = "empty payload",
        ["healing.llm_budget_reset"] = "empty payload",
        ["idempotency.purge"] = "a row limit only",
        ["invite-expiry"] = "a row limit only",
        ["mail.diagnostic.send"] = "names a mail_diagnostic row, a platform table with no org",
        ["notification.retention"] = "a row limit only",
        ["orchestrator.run.reconcile.deadline"] = "a row limit only",
        ["platform_secret.retire"] = "a batch size only; platform secrets have no org",
        ["policy.expire_exceptions"] = "empty payload",
        ["session.cleanup"] = "a row limit only",
        ["stuck_run_sweep"] = "a row limit only",
        ["task.sweep"] = "an age in days only",
        ["usage_rollup.compute"] = "an org batch size only",
    };

    private static object Frozen(ForgeTargets t, Guid org) => new
    {
        OrgId = org,
        ProjectId = t.Project.Id,
        RunId = t.Project.RunIds[0],
        t.Seeded.EvidenceRevisionId,
        t.Seeded.EvidenceRevisionNo,
    };

    private static Forgery Scoped(Func<ForgeTargets, object> payload) => new(false, (targets, _) => payload(targets));

    private static Forgery Named(Func<ForgeTargets, Guid, object> payload) => new(true, payload);
}
