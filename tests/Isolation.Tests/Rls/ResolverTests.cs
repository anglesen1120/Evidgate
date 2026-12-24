using Evidgate.Testing;
using Shouldly;
using Xunit;
namespace Isolation.Tests;
/// <summary>
/// 02.9.1-T3.2 (story 02.9.1 §8 T1, §9 "Resolver surface"; 00 §5.4.8, TL T1/T80):
/// the pre-tenant resolver surface. A request authenticates before any tenant exists, so the
/// resolvers of <c>evidgate_resolve</c> are the one sanctioned way across the tenant boundary —
/// and they must be exactly that: owner-owned, <c>SECURITY DEFINER</c>, pinned to an empty
/// <c>search_path</c>, executable by <c>evidgate_app</c> and nobody else, returning only the
/// documented tuple, while the tables they read stay org-scoped for a direct read. The inner
/// identity-link writer is the one registered exception: its audited definer calls it as the
/// owner, so the app role reaches it only through that definer.
/// <para>
/// The function set is read from <c>pg_proc</c> across every non-system schema, so a definer
/// added by a later migration is covered the moment it lands; the documented tuple per function
/// is the contract of 00 §5.4.8 ("return only <c>(org_id, project_id, binding_id, status)</c>"),
/// and a resolver that is not registered here fails the suite by name. A definer outside
/// <c>evidgate_resolve</c> is an owner-side definer — a TL T80 sweep or a platform-scope writer such as
/// the operator's healing-switch writer — and must be on the allowlist below, so a new definer
/// cannot be added without being classified.
/// </para>
/// </summary>
[Collection(HarnessSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class ResolverTests : HarnessTest
{
    /// <summary>
    /// The documented result tuple of every resolver, keyed by <c>schema.name</c>. A resolver is
    /// a <c>SECURITY DEFINER</c> function of <c>evidgate_resolve</c>; the tuple is the only
    /// thing it may return (00 §5.4.8, TL T1), never a column of the table it reads.
    /// </summary>
    private static readonly Dictionary<string, string[]> DocumentedResolvers = new(StringComparer.Ordinal)
    {
        ["evidgate_resolve.member_org"] = ["org_id", "project_id", "binding_id", "status"],
        ["evidgate_resolve.member_orgs"] = ["org_id", "project_id", "binding_id", "status"],
        ["evidgate_resolve.member_organizations"] = ["org_id", "slug", "name", "status"],
        ["evidgate_resolve.resolve_ingest_token"] = ["org_id", "project_id", "binding_id", "status"],
        ["evidgate_resolve.resolve_api_token"] = ["org_id", "project_id", "token_id", "status"],
        ["evidgate_resolve.resolve_report_share"] = ["org_id", "project_id", "share_id"],
        ["evidgate_resolve.login_upsert_identity"] = ["user_id", "status"],
        ["evidgate_resolve.session_create"] = ["session_id", "expires_at", "status"],
        ["evidgate_resolve.invite_by_secret"] = ["org_id", "membership_id"],
        ["evidgate_resolve.invite_autobind_candidates"] = ["org_id", "membership_id"],
        ["evidgate_resolve.session_authenticate"] =
            ["status", "session_id", "user_id", "rotation_required", "slid", "rehashed"],
        ["evidgate_resolve.session_rotate"] = ["session_id", "expires_at", "absolute_expires_at", "status"],
        ["evidgate_resolve.session_revoke_all_for_user"] = ["revoked_count"],
        ["evidgate_resolve.session_require_rotation"] = ["marked_count"],
        ["evidgate_resolve.session_list"] =
        [
            "session_id", "is_current", "created_at", "last_seen_at", "expires_at", "absolute_expires_at",
            "ip", "user_agent", "status",
        ],
        ["evidgate_resolve.session_revoke_current"] = ["status"],
        ["evidgate_resolve.session_revoke_one"] = ["status"],
        ["evidgate_resolve.session_revoke_others"] = ["status", "revoked_count"],
        ["evidgate_resolve.session_revoke_all_admin"] = ["status", "revoked_count"],
        ["evidgate_resolve.login_link_identity"] = ["outcome", "moved_from_user_id"],
        ["evidgate_resolve.login_link_identity_audited"] = ["outcome", "moved_from_user_id"],
        ["evidgate_resolve.user_profile_read"] =
            ["status", "user_id", "email", "display_name", "preferred_locale", "version"],
        ["evidgate_resolve.user_profile_update"] =
            ["status", "user_id", "email", "display_name", "preferred_locale", "version"],
        ["evidgate_resolve.data_protection_key_list"] = ["friendly_name", "key_xml"],
        ["evidgate_resolve.data_protection_key_store"] = [],
        ["evidgate_resolve.login_state_replay_consume"] = [],
        // Both overloads after 0112 — the six-argument form and the five-argument cost-1 wrapper — return this tuple.
        ["evidgate_resolve.rate_limit_acquire"] = ["allowed", "retry_after_seconds"],
        ["evidgate_resolve.entra_tenant_admits_user"] = [],
        ["evidgate_resolve.magic_link_issue"] = ["outcome", "recipient", "preferred_locale"],
        ["evidgate_resolve.magic_link_consume"] = ["outcome", "user_id"],
        ["evidgate_resolve.email_is_suppressed"] = [],
        ["evidgate_resolve.email_suppression_record"] = [],
    };

    /// <summary>
    /// Platform-scope rows (<c>user</c>, <c>user_identity</c>, <c>session</c>, own profiles, the shared key
    /// ring, login replay set, rate-limit windows, magic-link challenges and suppressed mail addresses) have no <c>org_id</c>: their
    /// first result column is not a tenant tuple; admin revocation authorizes inside <c>session_revoke_one</c>.
    /// </summary>
    private static readonly HashSet<string> PlatformScopeResolvers = new(StringComparer.Ordinal)
    {
        "evidgate_resolve.login_upsert_identity", "evidgate_resolve.session_create",
        "evidgate_resolve.session_authenticate", "evidgate_resolve.session_rotate",
        "evidgate_resolve.session_revoke_all_for_user", "evidgate_resolve.session_require_rotation",
        "evidgate_resolve.session_list", "evidgate_resolve.session_revoke_current",
        "evidgate_resolve.session_revoke_one", "evidgate_resolve.session_revoke_others",
        "evidgate_resolve.session_revoke_all_admin", "evidgate_resolve.login_link_identity",
        "evidgate_resolve.login_link_identity_audited",
        "evidgate_resolve.user_profile_read", "evidgate_resolve.user_profile_update",
        "evidgate_resolve.data_protection_key_list", "evidgate_resolve.data_protection_key_store",
        "evidgate_resolve.login_state_replay_consume",
        "evidgate_resolve.rate_limit_acquire",
        "evidgate_resolve.entra_tenant_admits_user",
        "evidgate_resolve.magic_link_issue",
        "evidgate_resolve.magic_link_consume",
        "evidgate_resolve.email_is_suppressed",
        "evidgate_resolve.email_suppression_record",
    };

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
    };

    private readonly ITestOutputHelper _output;

    /// <summary>Binds the test to the shared harness fixture (container, migrations, Respawn).</summary>
    public ResolverTests(DatabaseFixture fixture, ITestOutputHelper output)
        : base(fixture)
    {
        _output = output;
    }

    /// <summary>
    /// AC5 / §8 T1: every resolver is owner-owned, <c>SECURITY DEFINER</c>, <c>search_path</c>-pinned,
    /// PUBLIC-closed and app-executable, returns exactly its documented tuple, and the tables it
    /// reads are org-scoped for a direct read — so the resolver is the only path that crosses the
    /// tenant boundary.
    /// </summary>
    [Fact]
    public async Task AppRole_ExecuteOnly_NoDirectReads()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);

        var functions = await RlsTableCatalog.ReadResolversAsync(connection, Token);
        functions.ShouldNotBeEmpty(
            "no SECURITY DEFINER function was found in any non-system schema: the resolver surface is empty");

        var failures = new List<string>();

        // 1. Hygiene of every SECURITY DEFINER function (TL T80). The owner-side definers of
        //    evidgate (purge_expired_*, audit_org_ids, the operator's healing-switch writer) are in
        //    this set too: PUBLIC must not be able to call any of them.
        foreach (var function in functions)
        {
            if (!string.Equals(function.Owner, "evidgate_owner", StringComparison.Ordinal))
            {
                failures.Add($"{function.Signature}: owner is {function.Owner}, expected evidgate_owner");
            }

            if (!function.EmptySearchPath)
            {
                failures.Add(
                    $"{function.Signature}: search_path is not pinned to '' (proconfig = '{function.Configuration}') — "
                    + "a definer function must not resolve an object the caller could shadow (TL T80)");
            }

            if (function.PublicCanExecute)
            {
                failures.Add($"{function.Signature}: PUBLIC still has EXECUTE — every definer function is owner-only plus explicit grants");
            }
        }

        // 2. The resolver surface: exactly the documented set, each in evidgate_resolve, each
        //    executable by the app role, each returning only its documented tuple.
        var resolvers = functions.Where(function => function.IsResolver).ToList();
        resolvers.ShouldNotBeEmpty(
            "no SECURITY DEFINER function was found in evidgate_resolve: the pre-tenant path would have no sanctioned way to resolve a tenant");

        // 2b. Every definer outside evidgate_resolve is an owner-side definer and must be allowlisted by
        //     name. The schema, not the result shape, decides (SEC3): a definer in evidgate_resolve
        //     returning a different tuple is a resolver and is compared below; a definer anywhere else
        //     — a T80 sweep or a platform-scope writer — must be registered here.
        var ownerDefiners = functions.Where(function => !function.IsResolver).ToList();
        foreach (var ownerDefiner in ownerDefiners)
        {
            var ownerDefinerKey = $"{ownerDefiner.Schema}.{ownerDefiner.Name}";
            if (!OwnerDefinerAllowlist.ContainsKey(ownerDefinerKey))
            {
                failures.Add(
                    $"{ownerDefiner.Signature}: a SECURITY DEFINER function outside evidgate_resolve that is not on the "
                    + "definer allowlist — a resolver belongs in evidgate_resolve, and an owner-side definer must be "
                    + "registered with the migration that creates it");
            }
        }

        var allowlistWithoutFunction = OwnerDefinerAllowlist.Keys
            .Except(ownerDefiners.Select(ownerDefiner => $"{ownerDefiner.Schema}.{ownerDefiner.Name}"), StringComparer.Ordinal)
            .ToArray();
        if (allowlistWithoutFunction.Length > 0)
        {
            failures.Add(
                $"the definer allowlist names [{string.Join(", ", allowlistWithoutFunction)}] but no such SECURITY DEFINER "
                + "function exists — remove the stale entry");
        }

        var discovered = resolvers.Select(resolver => $"{resolver.Schema}.{resolver.Name}").ToArray();
        var documented = DocumentedResolvers.Keys.ToArray();
        var missing = documented.Except(discovered, StringComparer.Ordinal).ToArray();
        var unregistered = discovered.Except(documented, StringComparer.Ordinal).ToArray();
        if (missing.Length > 0 || unregistered.Length > 0)
        {
            failures.Add(
                $"the resolver set does not match the documented one — missing [{string.Join(", ", missing)}], "
                + $"unregistered [{string.Join(", ", unregistered)}]: register a new resolver with its documented tuple");
        }

        if (OwnerOnlyRegistrationFailure(documented) is { } registrationFailure)
        {
            failures.Add(registrationFailure);
        }

        foreach (var resolver in resolvers)
        {
            var key = $"{resolver.Schema}.{resolver.Name}";

            if (!string.Equals(resolver.Schema, "evidgate_resolve", StringComparison.Ordinal))
            {
                failures.Add($"{resolver.Signature}: a resolver must live in evidgate_resolve (00 §5.4.8)");
            }

            if (AppGrantFailure(resolver, key) is { } grantFailure)
            {
                failures.Add(grantFailure);
            }

            if (!PlatformScopeResolvers.Contains(key)
                && (resolver.ResultColumns.Count == 0
                    || !string.Equals(resolver.ResultColumns[0], "org_id", StringComparison.Ordinal)))
            {
                failures.Add($"{resolver.Signature}: the first result column must be org_id (the tenant tuple of 00 §5.4.8)");
            }

            if (DocumentedResolvers.TryGetValue(key, out var expected)
                && !resolver.ResultColumns.SequenceEqual(expected, StringComparer.Ordinal))
            {
                failures.Add(
                    $"{resolver.Signature}: returns ({string.Join(", ", resolver.ResultColumns)}), expected the documented tuple "
                    + $"({string.Join(", ", expected)}) — a resolver returns the tuple, never a column of the table it reads");
            }

            _output.WriteLine(
                "{0}: owner={1} search_path='' public_execute={2} app_execute={3} returns ({4})",
                resolver.Signature,
                resolver.Owner,
                resolver.PublicCanExecute,
                resolver.AppCanExecute,
                string.Join(", ", resolver.ResultColumns));
        }

        // 3. "No direct read on the resolved tables": the app role may hold SELECT on them, but
        //    only under FORCE row level security with an org-scoped policy — otherwise the
        //    resolver would not be the only path that crosses the tenant boundary.
        var tables = await RlsTableCatalog.ReadTablesAsync(connection, Token);
        var policies = await RlsTableCatalog.ReadPoliciesAsync(connection, Token);
        var tablesByName = tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        var policiesByTable = policies
            .GroupBy(policy => policy.Table, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        foreach (var (table, predicate) in ResolvedTables)
        {
            if (!tablesByName.TryGetValue(table, out var info))
            {
                failures.Add($"{table}: a resolver reads it but the table does not exist in the catalogue");
                continue;
            }

            var tableSelect = await RlsTableCatalog.HasTablePrivilegeAsync(connection, "evidgate_app", table, "SELECT", Token);
            var columnSelect = await RlsTableCatalog.HasAnyColumnPrivilegeAsync(connection, "evidgate_app", table, "SELECT", Token);
            if (!tableSelect && !columnSelect)
            {
                _output.WriteLine("{0}: evidgate_app has no direct SELECT — reached only through the resolver", table);
                continue;
            }

            if (!info.RowLevelSecurityForced)
            {
                failures.Add(
                    $"{table}: evidgate_app holds a direct SELECT and row level security is not FORCED — a direct read could cross orgs");
            }

            var scoped = (policiesByTable.GetValueOrDefault(table) ?? [])
                .Any(policy => RlsTableCatalog.Matches(policy, predicate));
            if (!scoped)
            {
                failures.Add(
                    $"{table}: evidgate_app holds a direct SELECT and no policy matches '{predicate}' — the resolver would not be "
                    + "the only path across the tenant boundary");
            }

            _output.WriteLine(
                "{0}: evidgate_app SELECT is org-scoped (table={1}, column={2}, force={3}, predicate matched={4})",
                table,
                tableSelect,
                columnSelect,
                info.RowLevelSecurityForced,
                scoped);
        }

        // 4. The platform identity tables: absent ones are inert (the exception list allows the
        //    entry first); a present one the app role can read or write at all is a hole. These
        //    tables are reached only through evidgate_resolve and membership, so no FORCE flag
        //    and no policy makes a direct SELECT acceptable, and no write privilege is either —
        //    the resolver must be the only path across the tenant boundary (00 §5.4.8, TL T1;
        //    02.9.1 §8 T1).
        foreach (var table in PlatformIdentityTables)
        {
            if (!await RlsTableCatalog.TableExistsAsync(connection, table, Token))
            {
                _output.WriteLine("{0}: inert — the table does not exist yet", table);
                continue;
            }

            var tableSelect = await RlsTableCatalog.HasTablePrivilegeAsync(connection, "evidgate_app", table, "SELECT", Token);
            var columnSelect = await RlsTableCatalog.HasAnyColumnPrivilegeAsync(connection, "evidgate_app", table, "SELECT", Token);
            if (tableSelect || columnSelect)
            {
                failures.Add(
                    $"{table}: evidgate_app holds a direct SELECT (table={tableSelect}, column={columnSelect}) on a platform "
                    + "identity table — it is reached only through evidgate_resolve and membership, so the resolver would not "
                    + "be the only path across the tenant boundary (00 §5.4.8, TL T1)");
            }

            foreach (var privilege in PlatformIdentityWritePrivileges)
            {
                if (await RlsTableCatalog.HasTablePrivilegeAsync(connection, "evidgate_app", table, privilege, Token))
                {
                    failures.Add(
                        $"{table}: evidgate_app holds {privilege} on a platform identity table — the app role must not write "
                        + "an identity row outside the resolver and the membership path (02.9.1 §8 T1)");
                }
            }

            _output.WriteLine(
                "{0}: evidgate_app SELECT table={1} column={2} force={3} policies={4}",
                table,
                tableSelect,
                columnSelect,
                tablesByName.GetValueOrDefault(table)?.RowLevelSecurityForced ?? false,
                (policiesByTable.GetValueOrDefault(table) ?? []).Count);
        }

        failures.ShouldBeEmpty(
            $"the resolver surface is not the only path across the tenant boundary:{Environment.NewLine}"
            + string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// F55 (0050): the one resolver that ends ANOTHER member's session is also the one that records it,
    /// inside its own transaction — the <c>definer_audit</c> rule of <c>scripts/check-rls.py</c> is now a
    /// property of the live catalogue, not only of the file. The append uses the application writer's own
    /// advisory lock key (<c>AuditSql.AdvisoryLock</c>), and the bounded wait is a FUNCTION setting
    /// (<c>set lock_timeout = '2000'</c> in the header beside the pinned <c>search_path</c>), so it covers the
    /// session row lock as well as the advisory lock and is restored when the call returns. Only the app role
    /// holds EXECUTE beyond the owner, and only the admin branch writes: a self revoke records nothing.
    /// </summary>
    [Fact]
    public async Task The_Admin_Revoke_Resolver_Carries_Its_Own_Audit_Row()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);
        await using var command = connection.CreateCommand();

        // One catalogue read: the body, the function's configured settings, every EXECUTE grantee that is
        // neither the owner nor PUBLIC, and the signature (0051's two defaulted correlation ids). proconfig and
        // the ACL are the deployed facts; the body text alone cannot prove that the bounded wait is in force
        // for the whole call (S120 review S1).
        command.CommandText =
            """
            select p.prosrc,
                   coalesce(array_to_string(p.proconfig, ','), ''),
                   coalesce((select string_agg(
                                      case when a.grantee = 0 then 'PUBLIC'
                                           else pg_catalog.pg_get_userbyid(a.grantee) end
                                      || ':' || a.privilege_type, ',' order by a.grantee)
                               from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                              where a.privilege_type = 'EXECUTE'
                                and a.grantee <> p.proowner), ''),
                   pg_catalog.pg_get_function_identity_arguments(p.oid) || '|' || p.pronargdefaults::text
              from pg_catalog.pg_proc p
              join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate_resolve' and p.proname = 'session_revoke_one'
            """;

        string body;
        string configuration;
        string grantees;
        string signature;
        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            (await reader.ReadAsync(Token)).ShouldBeTrue("evidgate_resolve.session_revoke_one is in the catalogue");
            body = reader.GetString(0);
            configuration = reader.GetString(1);
            grantees = reader.GetString(2);
            signature = reader.GetString(3);
        }

        signature.ShouldBe(
            "p_cookie_hmacs bytea[], p_session_id uuid, p_org_id uuid, p_now timestamp with time zone, "
            + "p_request_id text, p_trace_id text|2",
            "0051's signature: 0050's four named arguments plus the two defaulted correlation ids, so a "
            + "four-argument caller still binds");

        body.ShouldContain("perform evidgate.session_revoke_audit_append(", Case.Sensitive,
            "the row is written inside the definer through the shared helper, so it commits or rolls back with the revoke");
        body.ShouldContain("evidgate.session_admin_may_revoke_all(", Case.Sensitive,
            "the membership:write join and the rank comparison are the shared helper's, not a second copy");
        body.ShouldContain("v_target_user <> v_actor", Case.Sensitive,
            "the row is the administrative act only: a self revoke writes nothing");
        body.ShouldNotContain("insert into public.audit_log", Case.Sensitive,
            "the chain append lives in the helper alone");

        // proconfig spells a numeric value as the catalogue likes (`2000` or `"2000"`), so the values are
        // compared quote-stripped: what the assertions pin is the SETTING and its value, not its spelling.
        var settings = configuration
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(entry => entry.Split('=', 2))
            .Select(parts => (Name: parts[0], Value: parts.Length > 1 ? parts[1].Trim('"', '\'') : string.Empty))
            .ToDictionary(setting => setting.Name, setting => setting.Value, StringComparer.Ordinal);

        settings.ShouldContainKey("search_path", "every definer keeps the pinned empty search path (TL T80)");
        settings["search_path"].ShouldBeEmpty("`search_path` is pinned to the empty string (TL T80)");
        settings.ShouldContainKey("lock_timeout",
            "the writer's bounded wait (AuditTrail.cs AuditSql.LockTimeout, 2000 ms) is a function setting, so it "
            + "bounds the session row lock and the advisory lock alike and cannot leak into the caller's transaction");
        settings["lock_timeout"].ShouldBe("2000",
            "the same 2000 ms bound the application writer takes (S120 review S1: 2000 ms here, not a bare statement)");
        body.ShouldNotContain("set_config('lock_timeout'", Case.Sensitive,
            "the bound belongs to the function header: a statement-local set_config would run after the update and "
            + "persist in the caller's transaction (S120 review S1)");

        grantees.ShouldBe("evidgate_app:EXECUTE",
            "EXECUTE is held by evidgate_app alone among non-owner roles — never PUBLIC, never the operator or sweep role");

        await using var count = connection.CreateCommand();
        count.CommandText =
            """
            select count(*)
              from pg_catalog.pg_proc p
              join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate_resolve' and p.proname = 'session_revoke_one'
            """;

        ((long)(await count.ExecuteScalarAsync(Token))!).ShouldBe(1L,
            "0051 replaced the four-argument definition; two overloads would leave an ungranted copy behind");
    }
}
