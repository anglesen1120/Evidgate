using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// The operator usage-read policies of migration 0182, asserted as the evidgate_operator login by direct SQL:
/// a live usage:read grant opens only the granted organization's usage_rollup and usage_plan_assignment rows and
/// its organization-level quota_counter rows, while every other grant or no grant opens none.
/// </summary>
[Collection(IsolationSuite.Name)]
[Trait("Category", "Docker")]
public sealed class OperatorUsageReadRlsTests
{
    private static readonly Guid OrgA = Guid.Parse("44444444-4444-7444-8444-4444444444a1");
    private static readonly Guid OrgB = Guid.Parse("55555555-5555-7555-8555-5555555555b1");
    private static readonly Guid ProjectA1 = Guid.Parse("44444444-4444-7444-8444-4444444444c1");
    private static readonly Guid ProjectA2 = Guid.Parse("44444444-4444-7444-8444-4444444444c2");
    private static readonly Guid ProjectB1 = Guid.Parse("55555555-5555-7555-8555-5555555555c1");
    private static readonly Guid Operator = Guid.Parse("66666666-6666-7666-8666-666666666601");
    private static readonly Guid OtherOperator = Guid.Parse("66666666-6666-7666-8666-666666666602");
    private static readonly Guid Approver = Guid.Parse("66666666-6666-7666-8666-666666666603");

    private static readonly Guid UsageGrantA = Guid.Parse("77777777-7777-7777-8777-777777777701");
    private static readonly Guid UsageGrantB = Guid.Parse("77777777-7777-7777-8777-777777777702");
    private static readonly Guid ProjectGrantA = Guid.Parse("77777777-7777-7777-8777-777777777703");
    private static readonly Guid OtherOperatorGrantA = Guid.Parse("77777777-7777-7777-8777-777777777704");
    private static readonly Guid ExpiredGrantA = Guid.Parse("77777777-7777-7777-8777-777777777705");
    private static readonly Guid RevokedGrantA = Guid.Parse("77777777-7777-7777-8777-777777777706");
    private static readonly Guid RequestedGrantA = Guid.Parse("77777777-7777-7777-8777-777777777707");
    private static readonly Guid ExpiringGrantA = Guid.Parse("77777777-7777-7777-8777-777777777708");
    private static readonly Guid RevisionA = Guid.Parse("88888888-8888-7888-8888-888888888801");
    private static readonly Guid RevisionB = Guid.Parse("88888888-8888-7888-8888-888888888802");

    private const string Period = "2026-12";

    private static readonly object Gate = new();
    private static Task<string>? _world;

    private readonly PostgresIsolationFixture _fixture;

    public OperatorUsageReadRlsTests(PostgresIsolationFixture fixture) => _fixture = fixture;

    /// <summary>One migrated, seeded database for every fact of this class.</summary>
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
              ('{OrgA}', 'A', 'usage-rls-org-a'), ('{OrgB}', 'B', 'usage-rls-org-b');
            insert into public.platform_operator (id, issuer, subject) values
              ('{Operator}', 'https://accounts.google.com', 'usage-rls-op-1'),
              ('{OtherOperator}', 'https://accounts.google.com', 'usage-rls-op-2');
            insert into public."user" (id, email) values ('{Approver}', 'admin@usage-rls.test');
            insert into public.project (id, org_id, name, slug, case_prefix) values
              ('{ProjectA1}', '{OrgA}', 'A1', 'usage-rls-a1', 'UA'),
              ('{ProjectA2}', '{OrgA}', 'A2', 'usage-rls-a2', 'UB'),
              ('{ProjectB1}', '{OrgB}', 'B1', 'usage-rls-b1', 'UC');
            insert into public.support_grant
              (id, org_id, operator_user_id, scopes, project_ids, reason, approved_by, approved_at, expires_at,
               revoked_at, created_at)
            values
              ('{UsageGrantA}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() + interval '1 hour', null, now() - interval '2 hours'),
              ('{UsageGrantB}', '{OrgB}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() + interval '1 hour', null, now() - interval '2 hours'),
              ('{ProjectGrantA}', '{OrgA}', '{Operator}', array['project:read'], array['{ProjectA1}']::uuid[], 'project',
               '{Approver}', now() - interval '90 minutes', now() + interval '1 hour', null, now() - interval '2 hours'),
              ('{OtherOperatorGrantA}', '{OrgA}', '{OtherOperator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() + interval '1 hour', null, now() - interval '2 hours'),
              ('{ExpiredGrantA}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() - interval '30 minutes', null, now() - interval '2 hours'),
              ('{RevokedGrantA}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() + interval '1 hour', now() - interval '10 minutes',
               now() - interval '2 hours'),
              ('{RequestedGrantA}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', null,
               null, now() + interval '1 hour', null, now() - interval '2 hours'),
              ('{ExpiringGrantA}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[], 'usage', '{Approver}',
               now() - interval '90 minutes', now() + interval '1 hour', null, now() - interval '2 hours');
            insert into public.usage_plan_revision
              (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values
              ('{RevisionA}', 'usage-rls-rev-a', 1, 'seeded', 1000, 0, '{Operator}'),
              ('{RevisionB}', 'usage-rls-rev-b', 1, 'seeded', 2000, 0, '{Operator}');
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            values
              (uuidv7(), '{OrgA}', 1, '{RevisionA}', 1000, 0, '{UsageGrantA}', '{Operator}', 'usage-rls-a',
               decode(repeat('00', 32), 'hex')),
              (uuidv7(), '{OrgB}', 1, '{RevisionB}', 2000, 0, '{UsageGrantB}', '{Operator}', 'usage-rls-b',
               decode(repeat('00', 32), 'hex'));
            insert into public.quota_counter
              (id, org_id, project_id, period, metric, used, quota_limit)
            values
              (uuidv7(), '{OrgA}', null, '{Period}', 'results', 10, 100),
              (uuidv7(), '{OrgA}', '{ProjectA1}', '{Period}', 'results', 5, 50),
              (uuidv7(), '{OrgB}', null, '{Period}', 'results', 20, 200);
            insert into public.usage_rollup
              (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values
              (uuidv7(), '{OrgA}', null, '{Period}', 'results', 10, 1, now()),
              (uuidv7(), '{OrgA}', '{ProjectA1}', '{Period}', 'results', 5, 1, now()),
              (uuidv7(), '{OrgB}', null, '{Period}', 'results', 20, 1, now());
            set session_replication_role = origin;
            """);
        (await _fixture.ScalarAsync<int>(database, "select count(*)::int from public.support_grant")).ShouldBe(8);
        return database;
    }

    private async Task<TenantScope> ScopeAsync(string database, Guid? grant, Guid? operatorId)
    {
        var scope = await TenantScope.BeginAsync(_fixture.OperatorConnectionString(database));
        if (grant is { } grantId)
        {
            await scope.SetAsync("evidgate.support_grant_id", grantId.ToString("D"));
        }

        if (operatorId is { } operatorUser)
        {
            await scope.SetAsync("evidgate.operator_user_id", operatorUser.ToString("D"));
        }

        return scope;
    }

    private static async Task<int[]> UsageCountsAsync(TenantScope scope)
    {
        var counts = new[]
        {
            await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter"),
            await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter where project_id is not null"),
            await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup"),
            await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment"),
        };
        return counts;
    }

    [Fact]
    public async Task UsageReadGrant_SeesGrantedOrgTenantCountersRollupsAndAssignmentOnly()
    {
        var database = await WorldAsync();
        await using var scope = await ScopeAsync(database, UsageGrantA, Operator);

        (await UsageCountsAsync(scope)).ShouldBe([1, 0, 2, 1]);
        (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter where org_id = @o", ("o", OrgB))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup where org_id = @o", ("o", OrgB))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment where org_id = @o", ("o", OrgB))).ShouldBe(0);
        (await scope.ScalarAsync<int>(
            """
            select count(*)::int from public.quota_counter
             where metric = 'results' and used = 10 and quota_limit = 100 and warned_at is null and blocked_at is null
            """)).ShouldBe(1);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment where seq = 1 and results_limit = 1000"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task UsageReadGrant_ForAnotherOrg_SeesOnlyThatOrganizationsRows()
    {
        var database = await WorldAsync();
        await using var scope = await ScopeAsync(database, UsageGrantB, Operator);

        (await UsageCountsAsync(scope)).ShouldBe([1, 0, 1, 1]);
        (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter where org_id = @o", ("o", OrgA))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup where org_id = @o", ("o", OrgA))).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment where org_id = @o", ("o", OrgA))).ShouldBe(0);
    }

    [Fact]
    public async Task ProjectReadGrant_SeesNoUsageRows()
    {
        var database = await WorldAsync();
        await using var scope = await ScopeAsync(database, ProjectGrantA, Operator);

        (await UsageCountsAsync(scope)).ShouldBe([0, 0, 0, 0]);
        // Positive control: the same grant is live and opens the project it names.
        (await scope.ScalarAsync<int>("select count(*)::int from public.project where id = @p", ("p", ProjectA1))).ShouldBe(1);
    }

    [Fact]
    public async Task MissingOtherOperatorOrEndedGrant_SeesNoUsageRows()
    {
        var database = await WorldAsync();
        foreach (var (grant, operatorId) in new (Guid?, Guid?)[]
        {
            (null, null),
            (null, Operator),
            (UsageGrantA, OtherOperator),
            (OtherOperatorGrantA, Operator),
            (ExpiredGrantA, Operator),
            (RevokedGrantA, Operator),
            (RequestedGrantA, Operator),
            (Guid.CreateVersion7(), Operator),
        })
        {
            await using var scope = await ScopeAsync(database, grant, operatorId);
            (await UsageCountsAsync(scope)).ShouldBe([0, 0, 0, 0], $"{grant}/{operatorId}");
        }

        await using var positive = await ScopeAsync(database, UsageGrantA, Operator);
        (await UsageCountsAsync(positive)).ShouldBe([1, 0, 2, 1], "positive control");
    }

    [Fact]
    public async Task UsageReadGrantExpiringBeforeNextStatement_StopsReading()
    {
        var database = await WorldAsync();
        await using var scope = await ScopeAsync(database, ExpiringGrantA, Operator);
        (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter")).ShouldBe(1);

        await _fixture.ExecuteAsync(database, $"""
            set session_replication_role = replica;
            update public.support_grant set expires_at = statement_timestamp() where id = '{ExpiringGrantA}';
            """);

        (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter")).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup")).ShouldBe(0);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment")).ShouldBe(0);
    }

    [Fact]
    public async Task OperatorRole_HasNoBypassRlsAndGrantsOnlyTheUsageColumns()
    {
        var database = await WorldAsync();
        (await _fixture.ScalarAsync<bool>(
            database, "select rolbypassrls from pg_catalog.pg_roles where rolname = 'evidgate_operator'")).ShouldBeFalse();
        (await _fixture.ScalarAsync<bool>(
            database, "select pg_catalog.has_column_privilege('evidgate_operator', 'public.quota_counter'::regclass, 'used', 'SELECT')")).ShouldBeTrue();
        (await _fixture.ScalarAsync<bool>(
            database, "select pg_catalog.has_column_privilege('evidgate_operator', 'public.quota_counter'::regclass, 'warn_ratio', 'SELECT')")).ShouldBeFalse();
        (await _fixture.ScalarAsync<bool>(
            database, "select pg_catalog.has_column_privilege('evidgate_operator', 'public.usage_plan_assignment'::regclass, 'results_limit', 'SELECT')")).ShouldBeTrue();
        (await _fixture.ScalarAsync<bool>(
            database, "select pg_catalog.has_column_privilege('evidgate_operator', 'public.usage_plan_assignment'::regclass, 'ai_credit_limit_micro', 'SELECT')")).ShouldBeFalse();
        (await _fixture.ScalarAsync<int>(database, """
            select count(*)::int from pg_catalog.pg_policies
             where schemaname = 'public'
               and policyname in ('usage_rollup_operator_usage_read',
                                  'quota_counter_operator_usage_read',
                                  'usage_plan_assignment_operator_usage_read')
            """)).ShouldBe(3);

        await using var write = await ScopeAsync(database, UsageGrantA, Operator);
        (await write.CaptureErrorAsync("update public.quota_counter set used = 99")).SqlState.ShouldBe("42501");
    }
}
