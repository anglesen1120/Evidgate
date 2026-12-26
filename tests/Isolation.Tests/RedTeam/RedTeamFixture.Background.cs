using System.Globalization;
using System.Security.Cryptography;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>The victim rows that a forged task can name, beside the ones the isolation world already holds.</summary>
/// <param name="TrackerConnectionId">An active tracker connection of the victim's project.</param>
/// <param name="TrackerRunId">The queued sync run that connection holds, so a claim by any task finds it.</param>
/// <param name="NotificationId">A pending mail request.</param>
/// <param name="EvidenceRevisionId">A frozen revision of the victim's first run.</param>
/// <param name="EvidenceRevisionNo">Its revision number.</param>
/// <param name="EvaluationId">A verdict over that revision.</param>
/// <param name="WebhookDeliveryId">A queued webhook delivery of that verdict.</param>
/// <param name="CancelRequestId">A cancel request of the first run whose kill time passed.</param>
/// <param name="EventBatchId">An accepted event batch that no usage row covers.</param>
/// <param name="QuotaCounterId">A quota counter of the current month.</param>
/// <param name="ReprocessId">A requested re-parse of a stored report.</param>
/// <param name="StagingKey">The staging key of the victim's report, with an object under it.</param>
public sealed record SeededBackground(
    Guid TrackerConnectionId,
    Guid TrackerRunId,
    Guid NotificationId,
    Guid EvidenceRevisionId,
    int EvidenceRevisionNo,
    Guid EvaluationId,
    Guid WebhookDeliveryId,
    Guid CancelRequestId,
    Guid EventBatchId,
    Guid QuotaCounterId,
    Guid ReprocessId,
    string StagingKey);

public partial class RedTeamFixture
{
    private SeededBackground? _victimBackground;

    private Dictionary<string, Guid>? _victimRouteIds;

    /// <summary>Victim rows a route path can name that the isolation world does not hold, by row kind.</summary>
    public IReadOnlyDictionary<string, Guid> VictimRouteIds => _victimRouteIds ?? throw NotStarted();

    /// <summary>The victim's rows for the background-work attacks; only the queue world seeds them.</summary>
    public SeededBackground VictimBackground => _victimBackground ?? throw NotStarted();

    /// <summary>The rows the background work probes need, seeded before the victim snapshot.</summary>
    protected virtual async Task SeedBackgroundAsync(CancellationToken cancellationToken)
    {
        // Only the queue world runs tasks; the other worlds keep their row counts.
        if (this is not RedTeamBackgroundFixture)
        {
            return;
        }

        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);
        var seeded = new SeededBackground(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 0,
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(),
            string.Create(CultureInfo.InvariantCulture, $"pending/{VictimOrg.Id:D}/{VictimFiles.Report.Id:D}"));

        await SeedTrackerRunAsync(db, VictimOrg.Id, VictimProject.Id, seeded.TrackerConnectionId, seeded.TrackerRunId, cancellationToken)
            .ConfigureAwait(false);
        var revisionNo = await SeedVerdictRowsAsync(db, seeded, cancellationToken).ConfigureAwait(false);
        var cancel = await SeedRunRowsAsync(db, seeded, cancellationToken).ConfigureAwait(false);
        await SeedOrgRowsAsync(db, seeded, cancellationToken).ConfigureAwait(false);
        await Store.PutAsync(seeded.StagingKey, ReportBytes).ConfigureAwait(false);

        _victimBackground = seeded with { EvidenceRevisionNo = revisionNo, CancelRequestId = cancel };
        _victimRouteIds = await SeedRouteRowsAsync(db, _victimBackground, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A tracker connection with one queued sync run, the state a sync task claims.</summary>
    public static Task SeedTrackerRunAsync(
        NpgsqlConnection db, Guid org, Guid project, Guid connection, Guid run, CancellationToken cancellationToken) =>
        ExecuteAsync(
            db,
            """
            insert into public.tracker_connection (id, org_id, project_id, provider, state, access_token_cipher,
              token_expires_at, granted_scopes)
            values (@connection, @org, @project, 'jira_cloud', 'active', 'synthetic-cipher',
              now() + interval '365 days', 'read');
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values (@org, @project, @connection, '{}'::jsonb, 'sha256:' || repeat('a', 64), now());
            update public.tracker_sync
               set run_id = @run, run_state = 'queued', run_trigger = 'manual', lease_until = now() + interval '15 minutes'
             where org_id = @org and connection_id = @connection;
            """,
            cancellationToken,
            ("org", org),
            ("project", project),
            ("connection", connection),
            ("run", run));

    private async Task<int> SeedVerdictRowsAsync(
        NpgsqlConnection db, SeededBackground seeded, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            db,
            """
            insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, outcome,
              event_watermark, manifest_hash)
            select @revision, @org, @run, coalesce(max(revision_no), 0) + 1, 'complete', 'all_passed', 0, 'red-team'
              from public.evidence_revision where org_id = @org and run_id = @run;
            insert into public.evaluation (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash,
              manifest_hash, completeness, outcome, decision, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            select @evaluation, @org, @run, revision_no, @policy, 'sha256:' || repeat('b', 64), 'red-team', 'complete',
                   'all_passed', 'PASS', 'red-team', 'shadow', 'sha256:' || repeat('c', 64), now()
              from public.evidence_revision where id = @revision;
            insert into public.webhook_outbound_delivery (id, org_id, project_id, endpoint_id, event_type, event_id)
            values (@delivery, @org, @project, @endpoint, 'evaluation.created', @evaluation);
            """,
            cancellationToken,
            ("revision", seeded.EvidenceRevisionId),
            ("evaluation", seeded.EvaluationId),
            ("delivery", seeded.WebhookDeliveryId),
            ("org", VictimOrg.Id),
            ("project", VictimProject.Id),
            ("run", VictimProject.RunIds[0]),
            ("policy", VictimProject.PolicyRevisionId),
            ("endpoint", VictimProject.WebhookEndpointId)).ConfigureAwait(false);

        await using var command = new NpgsqlCommand("select revision_no from public.evidence_revision where id = @id", db);
        command.Parameters.AddWithValue("id", seeded.EvidenceRevisionId);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private async Task<Guid> SeedRunRowsAsync(
        NpgsqlConnection db, SeededBackground seeded, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            db,
            """
            insert into public.run_cancel_request (id, org_id, run_id, requested_by, requested_at,
              soft_stop_deadline_at, kill_at)
            values (@cancel, @org, @run, @user, now() - interval '1 hour', now() - interval '30 minutes',
              now() - interval '10 minutes')
            on conflict (org_id, run_id) do nothing;
            insert into public.event_batch (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded,
              accepted, duplicate, request_id)
            values (@batch, @org, @run, 'red-team', 1, 1, 1, 1, 0, 'red-team');
            insert into public.raw_report (id, org_id, run_id, artifact_id, producer_kind, outcome, reason)
            values (@report, @org, @run, @artifact, 'red-team', 'unsupported', 'unsupported_producer');
            insert into public.raw_report_reprocess (id, org_id, run_id, artifact_id, source_raw_report_id,
              parser_id, parser_version)
            values (@reprocess, @org, @run, @artifact, @report, 'junit-pytest', '1.0.0');
            """,
            cancellationToken,
            ("cancel", seeded.CancelRequestId),
            ("batch", seeded.EventBatchId),
            ("report", Guid.CreateVersion7()),
            ("reprocess", seeded.ReprocessId),
            ("org", VictimOrg.Id),
            ("run", VictimProject.RunIds[0]),
            ("user", VictimOrg.Admin.UserId),
            ("artifact", VictimFiles.Report.Id)).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            "select id from public.run_cancel_request where org_id = @org and run_id = @run", db);
        command.Parameters.AddWithValue("org", VictimOrg.Id);
        command.Parameters.AddWithValue("run", VictimProject.RunIds[0]);
        return (Guid)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private Task SeedOrgRowsAsync(NpgsqlConnection db, SeededBackground seeded, CancellationToken cancellationToken) =>
        ExecuteAsync(
            db,
            """
            insert into public.quota_counter (id, org_id, period, metric, used, quota_limit, warned_at)
            values (@counter, @org, to_char(now() at time zone 'utc', 'YYYY-MM'), 'device_minutes', 9, 10, now());
            insert into public.notification (id, org_id, notification_key, template, locale, recipient_email, params,
              expires_at)
            values (@notification, @org, 'red-team-victim-' || @notification::text, 'invite', 'en',
              'victim.invitee@example.test', '{}'::jsonb, now() + interval '30 days');
            """,
            cancellationToken,
            ("counter", seeded.QuotaCounterId),
            ("notification", seeded.NotificationId),
            ("org", VictimOrg.Id));

    // Replica mode skips triggers and foreign keys: these rows only have to exist for a route to name them.
    private const string RouteRowsSql =
        """
        set session_replication_role = replica;
        insert into public.role (id, org_id, code, name, is_builtin, kind)
        values (@role, @org, 'red_team_victim', 'victim-only role', false, 'member');
        insert into public.template (id, org_id, kind, name, version, body_ref, conformance_rules)
        values (@template, @org, 'web', 'red-team-victim', 1, 'sha256:' || repeat('d', 64), '[]'::jsonb);
        insert into public.deploy_target (id, org_id, project_id, name)
        values (@target, @org, @project, 'red-team-victim');
        insert into public.tracker_item (id, org_id, project_id, connection_id, provider_id, provider_key, kind,
          content_hash)
        values (@item, @org, @project, @connection, 'red-team-1', 'RT-1', 'story', 'sha256:' || repeat('e', 64));
        insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id)
        values (@link, @org, @project, @item, @manual);
        insert into public.job (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash,
          side_effecting, run_namespace)
        values (@job, @org, @run, 'shard-99', @pool, '{}'::jsonb, 'sha256:' || repeat('f', 64), false, 'red-team');
        insert into public.session (id, user_id, expires_at, absolute_expires_at, cookie_hmac, pepper_version)
        values (@session, @user, now() + interval '1 day', now() + interval '2 days', @hmac, 1);
        insert into public.hosted_egress_origin (id, org_id, project_id, host, port)
        values (@origin, @org, @project, 'victim.example.test', 443);
        insert into public.tracker_issue_operation (id, org_id, project_id, connection_id, provider,
          requested_by_membership_id, manual_result_id, client_issue_id, target_resource_id, content_hash,
          evidence_url)
        values (@operation, @org, @project, @connection, 'jira_cloud', @member, @operation, @operation, 'red-team',
          'sha256:' || repeat('a', 64), 'https://victim.example.test/evidence');
        set session_replication_role = origin;
        """;

    private async Task<Dictionary<string, Guid>> SeedRouteRowsAsync(
        NpgsqlConnection db, SeededBackground seeded, CancellationToken cancellationToken)
    {
        string[] kinds = ["role", "template", "target", "item", "link", "job", "session", "origin", "operation"];
        var ids = kinds.ToDictionary(kind => kind, _ => Guid.CreateVersion7(), StringComparer.Ordinal);
        (string, object)[] parameters =
        [
            .. ids.Select(pair => (pair.Key, (object)pair.Value)),
            ("org", VictimOrg.Id),
            ("project", VictimProject.Id),
            ("connection", seeded.TrackerConnectionId),
            ("manual", VictimProject.AuthoringManualCaseId),
            ("pool", VictimOrg.AgentPoolId),
            ("run", VictimProject.RunIds[0]),
            ("user", VictimOrg.Admin.UserId),
            ("member", VictimOrg.Admin.MembershipId),
            ("hmac", RandomNumberGenerator.GetBytes(32)),
        ];

        await ExecuteAsync(db, RouteRowsSql, cancellationToken, parameters).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            "select id from public.healing_optin where org_id = @org order by id limit 1", db);
        command.Parameters.AddWithValue("org", VictimOrg.Id);
        ids["connection"] = seeded.TrackerConnectionId;
        ids["optin"] = (Guid)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;

        await using var report = new NpgsqlCommand(
            "select id from public.raw_report where org_id = @org and producer_kind = 'red-team'", db);
        report.Parameters.AddWithValue("org", VictimOrg.Id);
        ids["report"] = (Guid)(await report.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        return ids;
    }

    /// <summary>Runs one statement batch on a superuser connection.</summary>
    public static async Task ExecuteAsync(
        NpgsqlConnection db, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
