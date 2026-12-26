using System.Security.Cryptography;
using Isolation.Tests.Api;
using Npgsql;

namespace Isolation.Tests.RedTeam;

/// <summary>The rows of one organization that the definer probes name.</summary>
/// <param name="DeadLetterTaskId">A dead-lettered queue task.</param>
/// <param name="DueWaiverId">An approved waiver whose expiry has passed.</param>
/// <param name="EvaluationId">An evaluation with a dead-lettered webhook delivery.</param>
/// <param name="DeliveryId">That delivery.</param>
/// <param name="HostedJobId">A leased hosted job; a queued one would be discarded by the claim probe of another test.</param>
/// <param name="OutboxId">An undispatched outbox row with a finished task beside it.</param>
/// <param name="ApiTokenPrefix">The lookup prefix of the project's active API token.</param>
/// <param name="IngestPrefix">The lookup prefix of an ingest token.</param>
/// <param name="SharePrefix">The lookup prefix of the report share.</param>
/// <param name="InviteId">A pending invite whose address has an account that prefers Vietnamese.</param>
/// <param name="InvitePrefix">The secret lookup prefix of that invite.</param>
/// <param name="InviteEmail">Its address.</param>
/// <param name="SessionIds">Three live sessions of the founder, which no probe of another organization may touch.</param>
/// <param name="CookieHmac">The cookie hash of the first of them: a credential this organization's founder holds.</param>
public sealed record DefinerOrgRows(
    Guid DeadLetterTaskId,
    Guid DueWaiverId,
    Guid EvaluationId,
    Guid DeliveryId,
    Guid HostedJobId,
    Guid OutboxId,
    string ApiTokenPrefix,
    string IngestPrefix,
    string SharePrefix,
    Guid InviteId,
    string InvitePrefix,
    string InviteEmail,
    IReadOnlyList<Guid> SessionIds,
    byte[] CookieHmac);

/// <summary>The platform rows and the stand-alone account the definer probes use.</summary>
/// <param name="WorkerId">A live hosted worker, which holds an active lease on the attacker's hosted job.</param>
/// <param name="ClaimKey">The claim key of that lease.</param>
/// <param name="MailDiagnosticId">A queued mail diagnostic.</param>
/// <param name="SecretVersionId">An active platform secret version.</param>
/// <param name="SettingGroup">A platform setting group with one revision, also the group of the secret.</param>
/// <param name="SecretSlot">The slot of the secret.</param>
/// <param name="MetricSnapshotId">A recorded gate metric snapshot.</param>
/// <param name="ControlUserId">An account that belongs to no organization.</param>
/// <param name="ControlSessionIds">Its two live sessions.</param>
/// <param name="ControlCookieHmac">The cookie hash of its first session.</param>
/// <param name="ControlSubject">The subject of that account's Google identity.</param>
/// <param name="Secret">A hash only its holder knows, stored for each hash-keyed lookup.</param>
/// <param name="TwinEmail">An address two accounts share.</param>
/// <param name="EntraTenantId">The Entra tenant the attacker organization admits.</param>
public sealed record DefinerPlatformRows(
    Guid WorkerId,
    string ClaimKey,
    Guid MailDiagnosticId,
    Guid SecretVersionId,
    string SettingGroup,
    string SecretSlot,
    Guid MetricSnapshotId,
    Guid ControlUserId,
    IReadOnlyList<Guid> ControlSessionIds,
    byte[] ControlCookieHmac,
    string ControlSubject,
    byte[] Secret,
    string TwinEmail,
    Guid EntraTenantId);

/// <summary>Both organizations' definer probe rows and the platform rows.</summary>
public sealed record DefinerSeed(DefinerOrgRows Attacker, DefinerOrgRows Victim, DefinerPlatformRows Platform);

public partial class RedTeamFixture
{
    private const string ProbeGroup = "redteam.probe";
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private DefinerSeed? _definers;

    /// <summary>The rows <see cref="SeedDefinersAsync"/> wrote.</summary>
    public DefinerSeed Definers => _definers ?? throw NotStarted();

    /// <summary>The rows the definer function and view probes need, seeded before the victim snapshot.</summary>
    protected virtual async Task SeedDefinersAsync(CancellationToken cancellationToken)
    {
        // The queue fixture runs sweeps over every org, which would write these due rows on the victim's own behalf.
        if (this is RedTeamBackgroundFixture)
        {
            return;
        }

        await using var db = await OpenSuperuserAsync().ConfigureAwait(false);
        await using var transaction = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var platform = await SeedPlatformAsync(db, transaction, cancellationToken).ConfigureAwait(false);
        var attacker = await SeedOrgAsync(db, transaction, Attacker, platform.WorkerId, platform.ClaimKey, cancellationToken)
            .ConfigureAwait(false);
        var victim = await SeedOrgAsync(db, transaction, VictimOrg, null, null, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            db,
            transaction,
            "update public.organization set allowed_entra_tenant_ids = array[@entra], invite_autobind_verified_domain = true where id = @org",
            cancellationToken,
            ("org", Attacker.Id),
            ("entra", platform.EntraTenantId)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _definers = new DefinerSeed(attacker, victim, platform);
    }

    private static async Task<DefinerOrgRows> SeedOrgAsync(
        NpgsqlConnection db, NpgsqlTransaction transaction, IsolationOrg org, Guid? worker, string? claimKey, CancellationToken token)
    {
        var project = org.Projects[0];
        var rows = new DefinerOrgRows(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            await ScalarAsync<string>(db, transaction, "select prefix from public.api_token where id = @id", token, ("id", project.ApiTokenIds[0])),
            Prefix(),
            await ScalarAsync<string>(
                db, transaction, "select prefix from public.test_report_share where id = @id", token, ("id", project.ReportShareId)),
            Guid.CreateVersion7(),
            Prefix(),
            "redteam-invite-" + org.Id.ToString("N") + "@example.test",
            [Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()],
            RandomNumberGenerator.GetBytes(32));

        (string Name, object Value)[] p =
        [
            ("org", org.Id), ("project", project.Id), ("run", project.RunIds[0]), ("policy", project.PolicyRevisionId),
            ("endpoint", project.WebhookEndpointId), ("task", rows.DeadLetterTaskId), ("waiver", rows.DueWaiverId),
            ("evaluation", rows.EvaluationId), ("delivery", rows.DeliveryId), ("job", rows.HostedJobId),
            ("outbox", rows.OutboxId), ("ingest_id", Guid.CreateVersion7()), ("ingest_prefix", rows.IngestPrefix),
            ("invite", rows.InviteId), ("invite_prefix", rows.InvitePrefix), ("invite_email", rows.InviteEmail),
            ("invite_user", Guid.CreateVersion7()),
        ];
        await ExecuteAsync(db, transaction, QueueAndPolicyRowsSql, token, p).ConfigureAwait(false);
        await ExecuteAsync(db, transaction, WebhookRowsSql, token, p).ConfigureAwait(false);
        await ExecuteAsync(db, transaction, HostedJobSql, token, p).ConfigureAwait(false);
        if (worker is { } holder)
        {
            await ExecuteAsync(
                db, transaction, HostedLeaseSql, token,
                ("org", org.Id), ("job", rows.HostedJobId), ("lease", Guid.CreateVersion7()), ("worker", holder), ("claim", claimKey!))
                .ConfigureAwait(false);
        }

        foreach (var (index, session) in rows.SessionIds.Index())
        {
            var hmac = index == 0 ? rows.CookieHmac : RandomNumberGenerator.GetBytes(32);
            await InsertSessionAsync(db, transaction, session, org.Admin.UserId, hmac, token).ConfigureAwait(false);
        }

        return rows;
    }

    private static async Task<DefinerPlatformRows> SeedPlatformAsync(NpgsqlConnection db, NpgsqlTransaction transaction, CancellationToken token)
    {
        var rows = new DefinerPlatformRows(
            Guid.CreateVersion7(), "redteam-claim-" + Guid.NewGuid().ToString("N"), Guid.CreateVersion7(), Guid.CreateVersion7(),
            ProbeGroup, "token", Guid.CreateVersion7(), Guid.CreateVersion7(), [Guid.CreateVersion7(), Guid.CreateVersion7()],
            RandomNumberGenerator.GetBytes(32), "redteam-" + Guid.NewGuid().ToString("N"), RandomNumberGenerator.GetBytes(32),
            "redteam-twin-" + Guid.NewGuid().ToString("N") + "@example.test", Guid.CreateVersion7());
        var operatorId = Guid.CreateVersion7();
        await ExecuteAsync(
            db, transaction, PlatformRowsSql, token,
            ("subject", rows.ControlSubject), ("secret_hash", rows.Secret), ("twin", rows.TwinEmail),
            ("operator", operatorId), ("worker", rows.WorkerId), ("diagnostic", rows.MailDiagnosticId),
            ("mail_revision", Guid.CreateVersion7()), ("revision", Guid.CreateVersion7()), ("secret", rows.SecretVersionId),
            ("group", ProbeGroup), ("slot", rows.SecretSlot), ("metric", rows.MetricSnapshotId), ("hash", Hash),
            ("control", rows.ControlUserId)).ConfigureAwait(false);
        await InsertSessionAsync(db, transaction, rows.ControlSessionIds[0], rows.ControlUserId, rows.ControlCookieHmac, token)
            .ConfigureAwait(false);
        await InsertSessionAsync(db, transaction, rows.ControlSessionIds[1], rows.ControlUserId, RandomNumberGenerator.GetBytes(32), token)
            .ConfigureAwait(false);
        return rows;
    }

    private static Task InsertSessionAsync(
        NpgsqlConnection db, NpgsqlTransaction transaction, Guid id, Guid user, byte[] hmac, CancellationToken token) =>
        ExecuteAsync(
            db,
            transaction,
            """
            insert into public.session (id, user_id, expires_at, absolute_expires_at, cookie_hmac, pepper_version)
            values (@id, @user, now() + interval '1 day', now() + interval '7 days', @hmac, 1)
            """,
            token,
            ("id", id), ("user", user), ("hmac", hmac));

    // The lookup prefix columns are twelve letters and digits.
    private static string Prefix() => Guid.NewGuid().ToString("N")[..12];

    private static async Task ExecuteAsync(
        NpgsqlConnection db, NpgsqlTransaction transaction, string sql, CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection db, NpgsqlTransaction transaction, string sql, CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db, transaction);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is T found
            ? found
            : throw new InvalidOperationException($"the seed finds no value: {sql}");
    }

    // A dead letter, a due waiver, an outbox row with its finished task, an ingest token and a pending invite with its account.
    private const string QueueAndPolicyRowsSql =
        """
        insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, last_error, created_at)
        values (@task, @org, 'redteam', 'redteam.dead_letter', '{}'::jsonb, 'redteam:' || cast(@task as text), 'dead_letter', 3, 3, 'probe',
                now() - interval '1 minute');
        insert into public.waiver (id, org_id, project_id, scope, target_id, reason, requested_by, approved_by, state, expires_at)
        values (@waiver, @org, @project, 'case', uuidv7(), 'probe', uuidv7(), uuidv7(), 'approved', now());
        insert into public.outbox (id, org_id, aggregate_type, aggregate_id, task_type, payload, idempotency_key)
        values (@outbox, @org, 'redteam', @outbox, 'redteam.outbox', '{}'::jsonb, 'redteam:' || cast(@outbox as text));
        insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state)
        values (uuidv7(), @org, 'redteam', 'redteam.outbox', '{}'::jsonb, 'outbox:' || cast(@outbox as text), 'done');
        insert into public.ingest_token (id, org_id, project_id, name, prefix, token_hmac, pepper_version, scopes)
        values (@ingest_id, @org, @project, 'redteam', @ingest_prefix, decode(repeat('00', 32), 'hex'), 1, array['event:write']);
        insert into public.membership
            (id, org_id, invited_email, status, invite_secret_prefix, invite_token_hash, invite_pepper_version, invite_expires_at)
        values (@invite, @org, @invite_email, 'pending', @invite_prefix, decode(repeat('00', 32), 'hex'), 1, now() + interval '1 day');
        insert into public."user" (id, email, preferred_locale) values (@invite_user, @invite_email, 'vi');
        """;

    // An evaluation of the org's first run with one delivery driven queued, sending, dead_letter through the legal moves.
    private const string WebhookRowsSql =
        """
        insert into public.evaluation
            (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness, outcome, decision,
             evaluator_version, mode, exceptions_hash, exceptions_as_of)
        values (@evaluation, @org, @run, 9001, @policy, 'sha256:' || repeat('a', 64), 'probe', 'complete', 'all_passed', 'PASS',
                'redteam', 'shadow', 'sha256:' || repeat('a', 64), now());
        insert into public.webhook_outbound_delivery (id, org_id, project_id, endpoint_id, event_type, event_id)
        values (@delivery, @org, @project, @endpoint, 'evaluation.created', @evaluation);
        update public.webhook_outbound_delivery set state = 'sending' where id = @delivery;
        update public.webhook_outbound_delivery set state = 'dead_letter' where id = @delivery;
        """;

    private const string HostedJobSql =
        """
        insert into public.job
            (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting, run_namespace, state, epoch,
             queue_timeout_at, attempt_count, executor)
        values (@job, @org, @run, 'shard-9301', null, '{}'::jsonb, 'sha256:' || repeat('d', 64), false, 'redteam', 'queued', 0,
                now() + interval '1 day', 1, 'hosted');
        update public.job set state = 'leased', epoch = 1, execution_timeout_at = now() + interval '1 day' where id = @job
        """;

    private const string HostedLeaseSql =
        """
        insert into public.job_lease (id, org_id, job_id, hosted_worker_id, claim_key, epoch, leased_at, heartbeat_at, expires_at)
        values (@lease, @org, @job, @worker, @claim, 1, now(), now(), now() + interval '1 day')
        """;

    // Platform tables have no org column: an operator, a hosted worker, a queued mail diagnostic on the mail group's first
    // revision (created here only when the host did not), one setting group with a secret, a gate metric and a bare account.
    private const string PlatformRowsSql =
        """
        insert into public.platform_operator (id, issuer, subject)
        values (@operator, 'https://issuer.example.test', 'redteam-' || cast(@operator as text));
        insert into public.hosted_worker (id, name, public_key, expires_at, created_by)
        values (@worker, 'redteam-worker', decode(repeat('00', 91), 'hex'), now() + interval '1 day', @operator);
        insert into public.platform_setting_revision (id, group_name, seq, schema_version, new_values, new_hash, actor_type, actor_id)
        select @mail_revision, 'mail.provider', 1, 1, '{}'::jsonb, @hash, 'platform_operator', @operator
         where not exists (select 1 from public.platform_setting_revision where group_name = 'mail.provider');
        insert into public.mail_diagnostic (id, revision_id, requested_by)
        select @diagnostic, r.id, @operator from public.platform_setting_revision r where r.group_name = 'mail.provider' and r.seq = 1;
        insert into public.platform_setting_revision (id, group_name, seq, schema_version, new_values, new_hash, actor_type, actor_id)
        values (@revision, @group, 1, 1, '{}'::jsonb, @hash, 'platform_operator', @operator);
        insert into public.platform_setting_current (group_name, revision_id) values (@group, @revision);
        insert into public.platform_secret_version (id, group_name, slot, ciphertext, state, staged_by, activated_at)
        values (@secret, @group, @slot, decode('0102', 'hex'), 'active', @operator, now());
        insert into public.gate_metric_snapshot
            (id, gate, metric, period_start, period_end, numerator, denominator, value, metric_version, recorded_by)
        values (@metric, 'g1', 'g1_active_teams', current_date, current_date, 1, 1, 1, 1, 'gate_metrics_snapshot');
        insert into public."user" (id, email) values (@control, 'redteam-control-' || cast(@control as text) || '@example.test');
        insert into public."user" (id, email) values (uuidv7(), @twin), (uuidv7(), @twin);
        insert into public.user_identity (id, user_id, provider, subject) values (uuidv7(), @control, 'google', @subject);
        insert into public.email_suppression (address_hash, reason, provider_event_id, payload_hash)
        values (@secret_hash, 'bounce', @subject, @secret_hash);
        insert into public.login_state_replay (state_hash, expires_at) values (@secret_hash, now() + interval '1 day');
        insert into public.rate_limit_window (surface, key_hash, window_start, hit_count) values ('redteam', @secret_hash, now(), 1);
        insert into public.magic_link_challenge (id, user_id, token_hmac, browser_hmac, pepper_version, created_at, expires_at)
        values (uuidv7(), @control, @secret_hash, @secret_hash, 1, now(), now() + interval '15 minutes');
        """;
}
