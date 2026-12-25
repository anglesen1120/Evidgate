using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// The privilege boundary of the staff-identity functions: only <c>evidgate_operator_auth</c> may
/// execute the four session functions and only <c>evidgate_platform_operator</c> may execute the
/// provisioning definer; every security-definer body pins an empty <c>search_path</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseGrantTests(DatabaseFixture fixture) : DatabaseOperatorAuthTestBase(fixture)
{
    private static readonly string[] RuntimeRoles =
    [
        "evidgate_app",
        "evidgate_worker",
        "evidgate_worker_sched",
        "evidgate_operator",
        "evidgate_platform_operator",
        "evidgate_operator_auth",
    ];

    private static readonly string[] Functions =
    [
        "evidgate.platform_operator_manage(text, text, text, uuid)",
        "evidgate.operator_session_open(text, text, bytea, bytea[])",
        "evidgate.operator_session_use(bytea[])",
        "evidgate.operator_session_sign_out(bytea[])",
        "evidgate.operator_sign_in_refused(text, text, text)",
        "evidgate.operator_sessions_end(uuid, uuid)",
        "evidgate.platform_operator_guard()",
        "evidgate.platform_operator_session_guard()",
        "evidgate.service_identity_revoke_all_operator(bytea[], uuid, text, text, text)",
    ];

    private static readonly string[] OperatorAuthFunctions =
    [
        "evidgate.operator_session_open(text, text, bytea, bytea[])",
        "evidgate.operator_session_use(bytea[])",
        "evidgate.operator_session_sign_out(bytea[])",
        "evidgate.operator_sign_in_refused(text, text, text)",
        "evidgate.service_identity_revoke_all_operator(bytea[], uuid, text, text, text)",
    ];

    private static readonly string[] Tables =
    [
        "public.platform_operator",
        "public.platform_operator_session",
        "public.platform_operator_audit",
    ];

    private static readonly string[] DefinerRows =
    [
        "operator_session_open|true|true",
        "operator_session_sign_out|true|true",
        "operator_session_use|true|true",
        "operator_sessions_end|false|true",
        "operator_sign_in_refused|true|true",
        "platform_operator_guard|false|true",
        "platform_operator_manage|true|true",
        "platform_operator_session_guard|false|true",
        "service_identity_revoke_all_operator|true|true",
    ];

    private static readonly string[] Privileges =
    [
        "SELECT",
        "INSERT",
        "UPDATE",
        "DELETE",
        "TRUNCATE",
        "REFERENCES",
    ];

    [Fact]
    public async Task Function_Execute_Is_Held_Only_By_The_Narrow_Roles()
    {
        await using var owner = await OpenOwnerAsync();

        var actual = await ColumnAsync(
            owner,
            """
            select r.role || '|' || f.sig || '|' || has_function_privilege(r.role, f.sig::regprocedure, 'EXECUTE')
              from unnest(@roles::text[]) as r(role)
             cross join unnest(@functions::text[]) as f(sig)
            """,
            ("roles", (object?)(RuntimeRoles)),
            ("functions", (object?)(Functions)));

        var expected = RuntimeRoles
            .SelectMany(role => Functions.Select(sig => $"{role}|{sig}|{PgBool(ExpectedExecute(role, sig))}"))
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();
        actual.OrderBy(row => row, StringComparer.Ordinal).ShouldBe(expected);
    }

    [Fact]
    public async Task Table_Privileges_Are_Only_The_Operators_Audit_Read()
    {
        await using var owner = await OpenOwnerAsync();

        var actual = await ColumnAsync(
            owner,
            """
            select r.role || '|' || t.tbl || '|' || p.privilege || '|'
                   || has_table_privilege(r.role, t.tbl, p.privilege)
              from unnest(@roles::text[]) as r(role)
             cross join unnest(@tables::text[]) as t(tbl)
             cross join unnest(@privileges::text[]) as p(privilege)
            """,
            ("roles", (object?)(RuntimeRoles)),
            ("tables", (object?)(Tables)),
            ("privileges", (object?)(Privileges)));

        var expected = RuntimeRoles
            .SelectMany(role => Tables.SelectMany(tbl => Privileges.Select(privilege =>
                $"{role}|{tbl}|{privilege}|{PgBool(role == "evidgate_operator" && tbl == "public.platform_operator_audit" && privilege == "SELECT")}")))
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();
        actual.OrderBy(row => row, StringComparer.Ordinal).ShouldBe(expected);
    }

    [Fact]
    public async Task No_Public_Grant_Remains_On_The_Tables_Or_Functions()
    {
        await using var owner = await OpenOwnerAsync();

        var publicGrants = await ScalarAsync<long>(
            owner,
            """
            select
              (select count(*)
                 from pg_proc p
                 join pg_namespace n on n.oid = p.pronamespace
                cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                where n.nspname = 'evidgate'
                  and p.proname in ('platform_operator_manage', 'operator_session_open', 'operator_session_use',
                                    'operator_session_sign_out', 'operator_sign_in_refused', 'operator_sessions_end',
                                    'platform_operator_guard', 'platform_operator_session_guard',
                                    'service_identity_revoke_all_operator')
                  and a.grantee = 0)
              +
              (select count(*)
                 from pg_class c
                 join pg_namespace n on n.oid = c.relnamespace
                cross join lateral aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a
                where n.nspname = 'public'
                  and c.relname in ('platform_operator', 'platform_operator_session', 'platform_operator_audit')
                  and a.grantee = 0)
            """);

        publicGrants.ShouldBe(0L, "PUBLIC must hold no table or function privilege (0001/0105/0154 posture)");
    }

    [Fact]
    public async Task Definers_And_Guards_Pin_An_Empty_Search_Path()
    {
        await using var owner = await OpenOwnerAsync();

        var rows = await ColumnAsync(
            owner,
            """
            select p.proname || '|' || p.prosecdef || '|' || coalesce('search_path=""' = any(p.proconfig), false)
              from pg_proc p
              join pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
               and p.proname in ('platform_operator_manage', 'operator_session_open', 'operator_session_use',
                                 'operator_session_sign_out', 'operator_sign_in_refused', 'operator_sessions_end',
                                 'platform_operator_guard', 'platform_operator_session_guard',
                                 'service_identity_revoke_all_operator')
             order by 1
            """);

        rows.OrderBy(row => row, StringComparer.Ordinal)
            .ShouldBe(DefinerRows.OrderBy(row => row, StringComparer.Ordinal));
    }

    [Fact]
    public async Task App_And_Worker_Connections_Cannot_Reach_Functions_Or_Tables()
    {
        var hash = TokenHash();
        await using var app = await OpenRoleAsync(Fixture.AppConnectionString);
        await using var worker = await OpenRoleAsync(Fixture.WorkerConnectionString);

        foreach (var (connection, role) in new[] { (app, "evidgate_app"), (worker, "evidgate_worker") })
        {
            foreach (var sql in new[]
            {
                "select * from evidgate.operator_session_use(array[@hash]::bytea[])",
                "select * from evidgate.platform_operator_manage('list', null, null, null)",
                "select * from evidgate.service_identity_revoke_all_operator(array[@hash]::bytea[], null::uuid, 'r', null, null)",
                "select count(*) from public.platform_operator",
                "select count(*) from public.platform_operator_session",
            })
            {
                var error = await ExpectFailureAsync(connection, sql, ("hash", (object?)(hash)));
                error.SqlState.ShouldBe(
                    PostgresErrorCodes.InsufficientPrivilege,
                    $"'{sql}' must be refused for {role}");
            }
        }
    }

    private static bool ExpectedExecute(string role, string signature) =>
        (role == "evidgate_platform_operator" && signature == "evidgate.platform_operator_manage(text, text, text, uuid)")
        || (role == "evidgate_operator_auth" && OperatorAuthFunctions.Contains(signature, StringComparer.Ordinal));

    private static string PgBool(bool value) => value ? "true" : "false";
}
