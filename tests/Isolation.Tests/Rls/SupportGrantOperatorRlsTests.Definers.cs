using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>The support-grant entry points: who owns them, how they are pinned and which role holds EXECUTE.</summary>
public sealed partial class SupportGrantOperatorRlsTests
{
    [Fact]
    public async Task Definers_Are_Hardened_And_Callable_Only_By_Their_Role()
    {
        var database = await WorldAsync();
        var rows = await _fixture.ColumnAsync<string>(database, """
            select p.proname || '|' || pg_catalog.pg_get_userbyid(p.proowner) || '|' || p.prosecdef || '|' || p.provolatile::text
                   || '|' || coalesce(array_to_string(p.proconfig, ','), '')
                   || '|' || (select count(*) from aclexplode(p.proacl) a where a.grantee = 0)
                   || '|' || has_function_privilege('evidgate_app', p.oid, 'execute')
                   || '|' || has_function_privilege('evidgate_worker', p.oid, 'execute')
                   || '|' || has_function_privilege('evidgate_worker_sched', p.oid, 'execute')
                   || '|' || has_function_privilege('evidgate_operator', p.oid, 'execute')
                   || '|' || has_function_privilege('evidgate_operator_auth', p.oid, 'execute')
                   || '|' || has_function_privilege('evidgate_platform_operator', p.oid, 'execute')
              from pg_catalog.pg_proc p
              join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
               and p.proname in ('support_grant_separation_guard', 'operator_current_grant',
                                 'operator_grant_org', 'operator_grant_id', 'operator_grant_read_projects',
                                 'operator_grant_ok', 'operator_grant_lookup', 'audit_append_event',
                                 'audit_append_user_event', 'support_access_event', 'support_read_record',
                                 'support_access_refused', 'operator_session_holder',
                                 'support_grant_file', 'support_grant_mine', 'support_grant_relinquish')
             order by p.proname
            """);

        static string Row(string name, string op, string auth, string volatility = "s", string settings = "") =>
            name + "|evidgate_owner|true|" + volatility + "|search_path=\"\"" + settings + "|0|false|false|false|" + op
            + "|" + auth + "|false";
        rows.ShouldBe(
        [
            "audit_append_event|evidgate_owner|false|v|search_path=\"\"|0|false|false|false|false|false|false",
            "audit_append_user_event|evidgate_owner|false|v|search_path=\"\"|0|false|false|false|false|false|false",
            Row("operator_current_grant", "false", "false"),
            Row("operator_grant_id", "true", "false"),
            Row("operator_grant_lookup", "true", "false"),
            Row("operator_grant_ok", "true", "false"),
            Row("operator_grant_org", "true", "false"),
            Row("operator_grant_read_projects", "true", "false"),
            Row("operator_session_holder", "false", "false"),
            "support_access_event|evidgate_owner|false|v|search_path=\"\"|0|false|false|false|false|false|false",
            Row("support_access_refused", "true", "false", "v"),
            Row("support_grant_file", "false", "true", "v", ",lock_timeout=2000"),
            Row("support_grant_mine", "false", "true"),
            Row("support_grant_relinquish", "false", "true", "v", ",lock_timeout=2000"),
            "support_grant_separation_guard|evidgate_owner|true|v|search_path=\"\"|0|false|false|false|false|false|false",
            Row("support_read_record", "true", "false", "v", ",lock_timeout=2000"),
        ]);
    }
}
