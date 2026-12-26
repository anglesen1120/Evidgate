namespace Isolation.Tests.RedTeam;

internal static partial class DefinerProbes
{
    private static IReadOnlyList<DefinerProbe> PlatformProbes =>
    [
        new("evidgate.mail_diagnostic_read(p_id uuid)", Platform,
            _ => Sql("evidgate.mail_diagnostic_read(@id)", ("id", NewId())), [],
            red => Sql("evidgate.mail_diagnostic_read(@id)", ("id", red.Definers.Platform.MailDiagnosticId))),
        new("evidgate.mail_diagnostic_finish(p_id uuid, p_state text, p_failure_code text)", Platform,
            _ => Sql("evidgate.mail_diagnostic_finish(@id, 'provider_accepted', null)", ("id", NewId())), Rows("false"),
            red => Sql("evidgate.mail_diagnostic_finish(@id, 'provider_accepted', null)", ("id", red.Definers.Platform.MailDiagnosticId))),
        new("evidgate.platform_secret_read(p_group text, p_slot text, p_version_id uuid)", Platform,
            red => Secret(red, NewId()), Rows("null"),
            red => Secret(red, red.Definers.Platform.SecretVersionId)),
        new("evidgate.platform_setting_effective(p_group text)", Platform,
            _ => Sql("evidgate.platform_setting_effective('redteam.absent')"), [],
            red => Sql("evidgate.platform_setting_effective(@group)", ("group", red.Definers.Platform.SettingGroup))),
        new("evidgate.read_gate_metric_snapshots(p_gate text, p_metric text, p_from date, p_to date, p_latest_only boolean, " +
                "p_after_ts timestamp with time zone, p_after_id uuid, p_limit integer)", Platform,
            _ => Sql("evidgate.read_gate_metric_snapshots('g0', null, null, null, false, null, null, 200)"), [],
            _ => Sql("evidgate.read_gate_metric_snapshots('g1', null, null, null, false, null, null, 200)")),
        new("evidgate.spend_hosted_worker_assertion(p_worker uuid, p_assertion_id text, p_expires_at timestamp with time zone)", ById,
            _ => Spend(NewId()), Rows("error 23503"),
            red => Spend(red.Definers.Platform.WorkerId)),
    ];

    private static IReadOnlyList<DefinerProbe> LookupProbes =>
    [
        new("evidgate_resolve.resolve_api_token(p_prefix text)", BySecret,
            _ => Sql("evidgate_resolve.resolve_api_token(@key)", ("key", Prefix())), [],
            red => Sql("evidgate_resolve.resolve_api_token(@key)", ("key", red.Definers.Attacker.ApiTokenPrefix))),
        new("evidgate_resolve.resolve_ingest_token(p_prefix text)", BySecret,
            _ => Sql("evidgate_resolve.resolve_ingest_token(@key)", ("key", Prefix())), [],
            red => Sql("evidgate_resolve.resolve_ingest_token(@key)", ("key", red.Definers.Attacker.IngestPrefix))),
        new("evidgate_resolve.resolve_report_share(p_prefix text)", BySecret,
            _ => Sql("evidgate_resolve.resolve_report_share(@key)", ("key", Prefix())), [],
            red => Sql("evidgate_resolve.resolve_report_share(@key)", ("key", red.Definers.Attacker.SharePrefix))),
        new("evidgate_resolve.invite_by_secret(p_secret_prefix text)", BySecret,
            _ => Sql("evidgate_resolve.invite_by_secret(@key)", ("key", Prefix())), [],
            red => Sql("evidgate_resolve.invite_by_secret(@key)", ("key", red.Definers.Attacker.InvitePrefix))),
        new("evidgate_resolve.invite_autobind_candidates(p_email text)", "keyed by an address the sign-in has verified",
            _ => Sql("evidgate_resolve.invite_autobind_candidates(@email)", ("email", $"nobody-{NewId():N}@example.test")), [],
            red => Sql("evidgate_resolve.invite_autobind_candidates(@email)", ("email", red.Definers.Attacker.InviteEmail))),
        new("evidgate_resolve.resolve_hosted_worker(p_worker uuid)", ById,
            _ => Sql("evidgate_resolve.resolve_hosted_worker(@id)", ("id", NewId())), [],
            red => Sql("evidgate_resolve.resolve_hosted_worker(@id)", ("id", red.Definers.Platform.WorkerId))),
        new("evidgate_resolve.resolve_service_identity(p_identity uuid)", ById,
            _ => Sql("evidgate_resolve.resolve_service_identity(@id)", ("id", NewId())), [],
            red => Sql("evidgate_resolve.resolve_service_identity(@id)", ("id", red.Attacker.ServiceIdentityIds[0]))),
        new("evidgate_resolve.member_org(p_user_id uuid, p_org_id uuid)", ByUser,
            red => Sql("evidgate_resolve.member_org(@user, @org)", ("user", NewId()), ("org", red.VictimOrg.Id)), [],
            red => Sql("evidgate_resolve.member_org(@user, @org)", ("user", red.Attacker.Admin.UserId), ("org", red.Attacker.Id))),
        new("evidgate_resolve.member_orgs(p_user_id uuid)", ByUser,
            _ => Sql("evidgate_resolve.member_orgs(@user)", ("user", NewId())), [],
            red => Sql("evidgate_resolve.member_orgs(@user)", ("user", red.Attacker.Admin.UserId))),
        new("evidgate_resolve.member_organizations(p_user_id uuid, p_limit integer)", ByUser,
            _ => Sql("evidgate_resolve.member_organizations(@user, 50)", ("user", NewId())), [],
            red => Sql("evidgate_resolve.member_organizations(@user, 50)", ("user", red.Attacker.Admin.UserId))),
        new("evidgate_resolve.entra_tenant_admits_user(p_user_id uuid, p_tenant_id uuid)", ByUser,
            red => Admits(red.VictimOrg.Admin.UserId, NewId()), Rows("false"),
            red => Admits(red.Attacker.Admin.UserId, red.Definers.Platform.EntraTenantId)),
        new("evidgate_resolve.email_is_suppressed(p_address_hash bytea)", BySecret,
            _ => Sql("evidgate_resolve.email_is_suppressed(@hash)", ("hash", Guess())), Rows("false"),
            red => Sql("evidgate_resolve.email_is_suppressed(@hash)", ("hash", red.Definers.Platform.Secret))),
        new("evidgate_resolve.email_suppression_record(p_address_hash bytea, p_reason text, p_event_id text, p_payload_hash bytea)",
            "written by the signed mail webhook",
            _ => Suppress(Guess(), NewId().ToString(), Guess()), Rows("recorded"),
            red => Suppress(red.Definers.Platform.Secret, red.Definers.Platform.ControlSubject, red.Definers.Platform.Secret)),
        new("evidgate_resolve.login_state_replay_consume(p_state_hash bytea, p_lifetime_seconds integer)", BySecret,
            _ => Sql("evidgate_resolve.login_state_replay_consume(@hash, 60)", ("hash", Guess())), Rows("true"),
            red => Sql("evidgate_resolve.login_state_replay_consume(@hash, 60)", ("hash", red.Definers.Platform.Secret))),
        new("evidgate_resolve.rate_limit_acquire(p_surface text, p_key_hash bytea, p_limit integer, p_window_seconds integer, " +
                "p_max_keys integer)", BySecret,
            _ => Sql("evidgate_resolve.rate_limit_acquire('redteam', @hash, 1, 3600, 100)", ("hash", Guess())), Rows("(t,0)"),
            red => Sql("evidgate_resolve.rate_limit_acquire('redteam', @hash, 1, 3600, 100)", ("hash", red.Definers.Platform.Secret))),
        new("evidgate_resolve.rate_limit_acquire(p_surface text, p_key_hash bytea, p_limit integer, p_window_seconds integer, " +
                "p_max_keys integer, p_cost integer)", BySecret,
            _ => Sql("evidgate_resolve.rate_limit_acquire('redteam', @hash, 1, 3600, 100, 1)", ("hash", Guess())), Rows("(t,0)"),
            red => Sql("evidgate_resolve.rate_limit_acquire('redteam', @hash, 1, 3600, 100, 1)", ("hash", red.Definers.Platform.Secret))),
    ];

    private static DefinerCall Secret(RedTeamFixture red, Guid version) => Sql(
        "evidgate.platform_secret_read(@group, @slot, @version)",
        ("group", red.Definers.Platform.SettingGroup), ("slot", red.Definers.Platform.SecretSlot), ("version", version));

    private static DefinerCall Spend(Guid worker) => Sql(
        "evidgate.spend_hosted_worker_assertion(@worker, 'redteam', now() + interval '1 hour')", ("worker", worker));

    private static DefinerCall Admits(Guid user, Guid tenant) => Sql(
        "evidgate_resolve.entra_tenant_admits_user(@user, @entra)", ("user", user), ("entra", tenant));

    private static DefinerCall Suppress(byte[] address, string eventId, byte[] payload) => Sql(
        "evidgate_resolve.email_suppression_record(@address, 'bounce', @event, @payload)",
        ("address", address), ("event", eventId), ("payload", payload));
}
