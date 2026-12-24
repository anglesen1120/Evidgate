using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// The support grant and the operator read policies of its first table set (<c>support_grant</c>,
/// <c>organization</c>, <c>project</c>, <c>test_case</c>), asserted as the audited-read role by direct SQL.
/// The table is unreachable from HTTP in this slice, so these facts are the only thing that makes each rule fire:
/// every refusal is asserted as zero rows or a server error, and a positive control proves the fixture can read.
/// </summary>
[Collection(IsolationSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class SupportGrantOperatorRlsTests
{
    private static readonly Guid OrgA = Guid.Parse("11111111-1111-7111-8111-1111111111a1");
    private static readonly Guid OrgB = Guid.Parse("22222222-2222-7222-8222-2222222222b2");
    private static readonly Guid ProjectA1 = Guid.Parse("11111111-1111-7111-8111-1111111111c1");
    private static readonly Guid ProjectA2 = Guid.Parse("11111111-1111-7111-8111-1111111111c2");
    private static readonly Guid ProjectB1 = Guid.Parse("22222222-2222-7222-8222-2222222222c1");
    private static readonly Guid Operator = Guid.Parse("33333333-3333-7333-8333-333333333301");
    private static readonly Guid OtherOperator = Guid.Parse("33333333-3333-7333-8333-333333333302");
    private static readonly Guid Approver = Guid.Parse("33333333-3333-7333-8333-333333333303");

    private const string CaseRead = "{case:read}";

    private const string CaseAndUsageRead = "{case:read,usage:read}";

    private static readonly Guid PlanRevisionA = Guid.Parse("44444444-4444-7444-8444-4444444444a1");
    private static readonly Guid PlanRevisionB = Guid.Parse("44444444-4444-7444-8444-4444444444b2");
    private static readonly Guid PlanGrantA = Guid.Parse("55555555-5555-7555-8555-5555555555a1");
    private static readonly Guid PlanGrantB = Guid.Parse("55555555-5555-7555-8555-5555555555b2");

    private static readonly object Gate = new();
    private static Task<string>? _world;

    private readonly PostgresIsolationFixture _fixture;

    public SupportGrantOperatorRlsTests(PostgresIsolationFixture fixture) => _fixture = fixture;

    /// <summary>One migrated, seeded database for every fact: grants are added per fact under fresh ids.</summary>
    private Task<string> WorldAsync()
    {
        lock (Gate)
        {
            return _world ??= SeedAsync();
        }
    }

    private async Task<string> SeedAsync()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await _fixture.ExecuteAsync(database, $"""
            set session_replication_role = replica;
            insert into public.organization (id, name, slug) values
              ('{OrgA}', 'A', 'sg-org-a'), ('{OrgB}', 'B', 'sg-org-b');
            insert into public.platform_operator (id, issuer, subject) values
              ('{Operator}', 'https://accounts.google.com', 'op-sg-1'),
              ('{OtherOperator}', 'https://accounts.google.com', 'op-sg-2');
            insert into public."user" (id, email) values ('{Approver}', 'admin@sg.test');
            insert into public.project (id, org_id, name, slug, case_prefix) values
              ('{ProjectA1}', '{OrgA}', 'A1', 'a1', 'AA'),
              ('{ProjectA2}', '{OrgA}', 'A2', 'a2', 'AB'),
              ('{ProjectB1}', '{OrgB}', 'B1', 'b1', 'BA');
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit) values
              (uuidv7(), '{OrgA}', '{ProjectA1}', uuidv7(), 'a1', 'pytest', 'aaaaaaa'),
              (uuidv7(), '{OrgA}', '{ProjectA2}', uuidv7(), 'a2', 'pytest', 'aaaaaaa'),
              (uuidv7(), '{OrgB}', '{ProjectB1}', uuidv7(), 'b1', 'pytest', 'aaaaaaa');
            insert into public.membership (id, org_id, user_id, invited_email, status) values
              (uuidv7(), '{OrgA}', '{Approver}', 'admin@sg.test', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select uuidv7(), m.org_id, m.id, r.id
              from public.membership m
              join public.role r on r.org_id is null and r.is_builtin and r.code = 'tenant_admin'
             where m.org_id = '{OrgA}' and m.user_id = '{Approver}';
            insert into public.quota_counter
              (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
            values
              (uuidv7(), '{OrgA}', null, '2026-10', 'results', 3, 100, 0.8),
              (uuidv7(), '{OrgA}', '{ProjectA1}', '2026-10', 'results', 2, 50, 0.8),
              (uuidv7(), '{OrgB}', null, '2026-10', 'results', 4, 100, 0.8);
            insert into public.usage_rollup
              (id, org_id, project_id, period, metric, total_quantity, currency, row_count, computed_at)
            values
              (uuidv7(), '{OrgA}', null, '2026-10', 'results', 3, 'USD', 3, now()),
              (uuidv7(), '{OrgB}', null, '2026-10', 'results', 4, 'USD', 4, now());
            insert into public.usage_plan_revision
              (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values
              ('{PlanRevisionA}', 'sg-a', 1, 'SG plan A', 5, 0, '{Operator}'),
              ('{PlanRevisionB}', 'sg-b', 1, 'SG plan B', 9, 0, '{Operator}');
            insert into public.support_grant
              (id, org_id, operator_user_id, scopes, project_ids, reason, approved_by, approved_at, expires_at, created_at)
            values
              ('{PlanGrantA}', '{OrgA}', '{Operator}', array['billing:write'], array['{ProjectA1}']::uuid[], 'plan', '{Approver}',
               now() - interval '1 minute', now() + interval '1 hour', now() - interval '2 hours'),
              ('{PlanGrantB}', '{OrgB}', '{Operator}', array['billing:write'], array['{ProjectB1}']::uuid[], 'plan', '{Approver}',
               now() - interval '1 minute', now() + interval '1 hour', now() - interval '2 hours');
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            values
              (uuidv7(), '{OrgA}', 1, '{PlanRevisionA}', 5, 0, '{PlanGrantA}', '{Operator}', 'sg-plan-a', decode(repeat('01', 32), 'hex')),
              (uuidv7(), '{OrgB}', 1, '{PlanRevisionB}', 9, 0, '{PlanGrantB}', '{Operator}', 'sg-plan-b', decode(repeat('02', 32), 'hex'));
            """);
        (await _fixture.ScalarAsync<int>(database, $"""
            select count(*)::int from public.membership_role mr
              join public.role r on r.id = mr.role_id
             where mr.org_id = '{OrgA}' and r.code = 'tenant_admin'
            """)).ShouldBe(1, "the world must hold the approver the approval facts need");
        return database;
    }

    private enum State { Requested, Approved, Expired, Revoked }

    /// <summary>
    /// Files a grant on the superuser connection. Past timestamps are seeded with the user triggers off,
    /// because the guard (rightly) refuses approving an expired grant.
    /// </summary>
    private async Task<Guid> GrantAsync(
        string database,
        Guid org,
        Guid operatorId,
        State state,
        string scopes = "{case:read}",
        Guid[]? projects = null)
    {
        var id = Guid.CreateVersion7();
        var projectList = projects is null ? "{}" : "{" + string.Join(",", projects) + "}";
        var approver = state == State.Requested ? "null" : $"'{Approver}'";
        var approvedAt = state switch
        {
            State.Requested => "null",
            State.Expired => "now() - interval '90 minutes'",
            _ => "now() - interval '1 minute'",
        };
        var expiresAt = state == State.Expired ? "now() - interval '30 minutes'" : "now() + interval '1 hour'";
        var revokedAt = state == State.Revoked ? "now() - interval '30 seconds'" : "null";

        await _fixture.ExecuteAsync(database, $"""
            set session_replication_role = replica;
            insert into public.support_grant
              (id, org_id, operator_user_id, scopes, project_ids, reason, approved_by, approved_at, expires_at, revoked_at, created_at)
            values
              ('{id}', '{org}', '{operatorId}', '{scopes}', '{projectList}', 'investigate', {approver}, {approvedAt},
               {expiresAt}, {revokedAt}, now() - interval '2 hours');
            """);
        return id;
    }

    private static async Task<TenantScope> OperatorAsync(PostgresIsolationFixture fixture, string database, Guid? grant, Guid? user)
    {
        var scope = await TenantScope.BeginAsync(fixture.OperatorConnectionString(database));
        if (grant is { } g)
        {
            await scope.SetAsync("evidgate.support_grant_id", g.ToString("D"));
        }

        if (user is { } u)
        {
            await scope.SetAsync("evidgate.operator_user_id", u.ToString("D"));
        }

        return scope;
    }

    private async Task<int[]> CountsAsync(string database, Guid? grant, Guid? user)
    {
        await using var scope = await OperatorAsync(_fixture, database, grant, user);
        return
        [
            await scope.ScalarAsync<int>("select count(*)::int from public.test_case"),
            await scope.ScalarAsync<int>("select count(*)::int from public.project"),
            await scope.ScalarAsync<int>("select count(*)::int from public.organization"),
            await scope.ScalarAsync<int>("select count(*)::int from public.support_grant"),
        ];
    }

    [Fact]
    public async Task OperatorRls_NoGrant_ZeroRows()
    {
        var database = await WorldAsync();
        (await CountsAsync(database, null, null)).ShouldBe([0, 0, 0, 0]);
        (await CountsAsync(database, Guid.CreateVersion7(), Operator)).ShouldBe([0, 0, 0, 0], "an unknown grant id");

        // A malformed setting is "no grant", never a server error that would tell the two apart.
        await using var scope = await TenantScope.BeginAsync(_fixture.OperatorConnectionString(database));
        await scope.SetAsync("evidgate.support_grant_id", "not-a-uuid");
        await scope.SetAsync("evidgate.operator_user_id", Operator.ToString("D"));
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case")).ShouldBe(0);
    }

    [Fact]
    public async Task OperatorRls_ValidGrant_ReadsOnlyItsOrgAndProject()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, projects: [ProjectA1]);

        // test_case: project A1 only; project: A1 only; organization: A; support_grant: the grant itself.
        (await CountsAsync(database, grant, Operator)).ShouldBe([1, 1, 1, 1]);
    }

    [Fact]
    public async Task OperatorRls_OrgScopedGrantWithoutProjects_ReadsOrgTablesOnly()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved);

        // No project listed: org-scoped tables answer, project-keyed tables stay empty (fail closed).
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 1, 1]);
    }

    [Fact]
    public async Task OperatorRls_WildcardScope_Reads()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{case:*}", [ProjectA1, ProjectA2]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([2, 2, 1, 1]);
    }

    [Fact]
    public async Task OperatorRls_WriteOnlyScope_ReadsNothingButItsOwnGrantRow()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{case:write}", [ProjectA1]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 0, 1]);
    }

    [Fact]
    public async Task OperatorRls_ExpiredGrant_ZeroRows()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Expired, projects: [ProjectA1]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 0, 0]);
    }

    [Fact]
    public async Task OperatorRls_RevokedGrant_ZeroRows()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Revoked, projects: [ProjectA1]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 0, 0]);
    }

    [Fact]
    public async Task OperatorRls_RequestedGrant_ZeroRows()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Requested, projects: [ProjectA1]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 0, 0]);
    }

    [Fact]
    public async Task OperatorRls_GrantOfAnotherOperator_ZeroRows()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, OtherOperator, State.Approved, projects: [ProjectA1]);
        (await CountsAsync(database, grant, Operator)).ShouldBe([0, 0, 0, 0]);
        (await CountsAsync(database, grant, OtherOperator)).ShouldBe([1, 1, 1, 1], "the owner of the grant still reads");
    }

    [Fact]
    public async Task OperatorRls_GrantOfAnotherOrg_NeverReadsThisOrg()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgB, Operator, State.Approved, projects: [ProjectB1]);

        await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case where org_id = @o", ("o", OrgA))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.project where org_id = @o", ("o", OrgA))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.organization where id = @o", ("o", OrgA))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case where org_id = @o", ("o", OrgB))).ShouldBe(1);
    }

    [Fact]
    public async Task OperatorRls_GrantListingAnotherProject_ZeroRowsOfThisProject()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, projects: [ProjectA2]);

        await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case where project_id = @p", ("p", ProjectA1))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.project where id = @p", ("p", ProjectA1))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case where project_id = @p", ("p", ProjectA2))).ShouldBe(1);
    }

    [Fact]
    public async Task OperatorRls_WriteOutsideScope_Denied()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{case:*}", [ProjectA1]);

        foreach (var sql in new[]
        {
            "update public.test_case set name = 'x'",
            "delete from public.test_case",
            "insert into public.project (id, org_id, name, slug, case_prefix) values (uuidv7(), '" + OrgA + "', 'n', 'n', 'ZZ')",
            "update public.support_grant set reason = 'x'",
            "delete from public.support_grant",
        })
        {
            await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
            var error = await scope.CaptureErrorAsync(sql);
            error.SqlState.ShouldBe("42501", sql);
        }
    }

    [Fact]
    public async Task OperatorRls_ForgedSettingWithoutRow_StillZeroRows()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Requested, projects: [ProjectA1]);

        // Approval cannot be claimed through the setting: only the stored row counts.
        await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
        await scope.SetAsync("evidgate.org_id", OrgA.ToString("D"));
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case")).ShouldBe(0);
    }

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
                                 'support_grant_file', 'support_grant_mine')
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
            "support_grant_separation_guard|evidgate_owner|true|v|search_path=\"\"|0|false|false|false|false|false|false",
            Row("support_read_record", "true", "false", "v", ",lock_timeout=2000"),
        ]);
    }

    [Fact]
    public async Task OperatorGrantLookup_ReturnsApprovedRowsOfOneOperatorAndOrg()
    {
        var database = await WorldAsync();
        var org = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(database, $"insert into public.organization (id, name, slug) values ('{org}', 'R', 'sg-r-{org.ToString("N")[..8]}')");
        var valid = await GrantAsync(database, org, Operator, State.Approved, projects: [ProjectA1]);
        var expired = await GrantAsync(database, org, Operator, State.Expired);
        var revoked = await GrantAsync(database, org, Operator, State.Revoked);
        await GrantAsync(database, org, Operator, State.Requested);
        var other = await GrantAsync(database, org, OtherOperator, State.Approved);

        await using var scope = await OperatorAsync(_fixture, database, null, Operator);
        var rows = await _fixture.ColumnAsync<string>(database, $"""
            select grant_id::text || ':' || active::text
              from evidgate.operator_grant_lookup('{Operator}', '{org}')
             order by grant_id
            """);
        // Every live grant and only the ended one that expires last (the revoked one outlives the expired one).
        rows.ShouldBe([$"{revoked}:false", $"{valid}:true"], ignoreOrder: true);
        rows.ShouldNotContain($"{expired}:false");
        (await _fixture.ScalarAsync<int>(database, $"""
            select count(*)::int from evidgate.operator_grant_lookup('{Operator}', '{Guid.CreateVersion7()}')
            """)).ShouldBe(0);
        rows.ShouldNotContain(row => row.StartsWith(other.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OperatorGrantLookup_GrantExpiringAtExactStatementBoundary_IsClosed()
    {
        var database = await WorldAsync();
        // Its own org: the lookup reports every live grant of the pair, and the shared world holds others.
        var org = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(database, $"insert into public.organization (id, name, slug) values ('{org}', 'S', 'sg-s-{org.ToString("N")[^8..]}')");
        var grant = await GrantAsync(database, org, Operator, State.Approved, projects: [ProjectA1]);
        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            set local session_replication_role = replica;
            do $$
            declare
              v_active boolean;
              v_current integer;
            begin
              update public.support_grant set expires_at = statement_timestamp() where id = '{grant}';
              select bool_or(active) into v_active
                from evidgate.operator_grant_lookup('{Operator}', '{org}');
              if v_active is not false then
                raise exception 'a grant expiring at the statement boundary stayed active';
              end if;
              perform set_config('evidgate.support_grant_id', '{grant}', true);
              perform set_config('evidgate.operator_user_id', '{Operator}', true);
              select count(*) into v_current from evidgate.operator_current_grant();
              if v_current <> 0 then
                raise exception 'operator_current_grant admitted a grant expiring at the statement boundary';
              end if;
            end
            $$;
            """;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task App_Role_Is_Tenant_Scoped_On_SupportGrant_And_Cannot_Call_The_Definers()
    {
        var database = await WorldAsync();
        var a = await GrantAsync(database, OrgA, Operator, State.Approved);
        var b = await GrantAsync(database, OrgB, Operator, State.Approved);

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), OrgA))
        {
            (await scope.ScalarAsync<int>("select count(*)::int from public.support_grant where id = @i", ("i", a))).ShouldBe(1);
            (await scope.ScalarAsync<int>("select count(*)::int from public.support_grant where id = @i", ("i", b))).ShouldBe(0);
        }

        // A refused statement aborts its transaction, so each refusal gets its own scope.
        foreach (var sql in new[]
        {
            "delete from public.support_grant",
            "select evidgate.operator_grant_org()",
            "select evidgate.operator_grant_ok(null, null, 'read')",
            "select evidgate.operator_grant_usage_org()",
            "select * from evidgate.operator_organization_directory(array[]::bytea[], null, 10, 'x')",
        })
        {
            await using var refused = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), OrgA);
            (await refused.CaptureErrorAsync(sql)).SqlState.ShouldBe("42501", sql);
        }

        // The approval path the next task builds: the app role may set exactly the three decision columns.
        await using var approve = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), OrgA);
        var requested = Guid.CreateVersion7();
        await approve.ExecuteAsync(
            "insert into public.support_grant (id, org_id, operator_user_id, scopes, reason, expires_at) values (@i, @o, @u, '{case:read}', 'r', now() + interval '1 hour')",
            ("i", requested), ("o", OrgA), ("u", Operator));
        (await approve.ExecuteAsync(
            "update public.support_grant set approved_at = now(), approved_by = @a where id = @i", ("a", Approver), ("i", requested))).ShouldBe(1);
        await approve.CommitAsync();

        await using var rewrite = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), OrgA);
        (await rewrite.CaptureErrorAsync("update public.support_grant set reason = 'x' where id = @i", ("i", requested))).SqlState.ShouldBe("42501");
    }

    [Fact]
    public async Task App_Role_Cannot_Choose_Audit_Columns_On_Insert()
    {
        var database = await WorldAsync();
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), OrgA);
        var error = await scope.CaptureErrorAsync(
            "insert into public.support_grant (org_id, operator_user_id, scopes, reason, expires_at, created_at) values (@o, @u, '{case:read}', 'r', now() + interval '1 hour', now() - interval '1 day')",
            ("o", OrgA), ("u", Operator));
        error.SqlState.ShouldBe("42501");
    }

    [Fact]
    public async Task OperatorRls_OpenTransaction_StopsReadingWhenTheGrantExpires()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, projects: [ProjectA1]);

        await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case")).ShouldBe(1);

        // The expiry moves to a statement clock that is later than this transaction's start and earlier than
        // the next read, with no sleep: a policy that froze time at transaction start would still see the row.
        await _fixture.ExecuteAsync(database, $"""
            set session_replication_role = replica;
            update public.support_grant set expires_at = statement_timestamp() where id = '{grant}';
            """);
        (await scope.ScalarAsync<int>("select count(*)::int from public.test_case")).ShouldBe(0);
    }
}
