using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// Database boundaries of the operator usage policy: a grant whose expires_at equals the
/// statement timestamp is not live while one microsecond later it is, and a grant that mixes usage:read with
/// project:read opens the organization's usage rows and only the project it names, never a project counter.
/// </summary>
[Collection(IsolationSuite.Name)]
[Trait("Category", "Docker")]
public sealed class OperatorUsageGrantBoundaryRlsTests
{
    private static readonly Guid OrgA = Guid.Parse("44444444-4444-7444-8444-4444444444d1");
    private static readonly Guid OrgB = Guid.Parse("44444444-4444-7444-8444-4444444444d2");
    private static readonly Guid ProjectA1 = Guid.Parse("44444444-4444-7444-8444-4444444444e1");
    private static readonly Guid ProjectA2 = Guid.Parse("44444444-4444-7444-8444-4444444444e2");
    private static readonly Guid ProjectB1 = Guid.Parse("44444444-4444-7444-8444-4444444444e3");
    private static readonly Guid Operator = Guid.Parse("66666666-6666-7666-8666-6666666666a1");
    private static readonly Guid Approver = Guid.Parse("66666666-6666-7666-8666-6666666666a2");
    private static readonly Guid MixedGrant = Guid.Parse("77777777-7777-7777-8777-7777777777a1");
    private static readonly Guid BoundaryGrant = Guid.Parse("77777777-7777-7777-8777-7777777777a2");
    private static readonly Guid Revision = Guid.Parse("88888888-8888-7888-8888-8888888888a1");
    private const string Period = "2026-12";

    private static readonly object Gate = new();
    private static Task<string>? _world;

    private readonly PostgresIsolationFixture _fixture;

    public OperatorUsageGrantBoundaryRlsTests(PostgresIsolationFixture fixture) => _fixture = fixture;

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
              ('{OrgA}', 'Org A', 'boundary-usage-rls-a'), ('{OrgB}', 'Org B', 'boundary-usage-rls-b');
            insert into public.platform_operator (id, issuer, subject) values
              ('{Operator}', 'https://accounts.google.com', 'boundary-usage-rls-op');
            insert into public."user" (id, email) values ('{Approver}', 'admin@boundary-usage-rls.test');
            insert into public.project (id, org_id, name, slug, case_prefix) values
              ('{ProjectA1}', '{OrgA}', 'A1', 'boundary-usage-a1', 'QA'),
              ('{ProjectA2}', '{OrgA}', 'A2', 'boundary-usage-a2', 'QB'),
              ('{ProjectB1}', '{OrgB}', 'B1', 'boundary-usage-b1', 'QC');
            insert into public.support_grant
              (id, org_id, operator_user_id, scopes, project_ids, reason, approved_by, approved_at, expires_at, created_at)
            values
              ('{MixedGrant}', '{OrgA}', '{Operator}', array['usage:read', 'project:read'],
               array['{ProjectA1}']::uuid[], 'mixed', '{Approver}', now() - interval '90 minutes',
               now() + interval '1 hour', now() - interval '2 hours'),
              ('{BoundaryGrant}', '{OrgA}', '{Operator}', array['usage:read'], array[]::uuid[],
               'boundary', '{Approver}', now() - interval '90 minutes', now() + interval '1 hour',
               now() - interval '2 hours');
            insert into public.usage_plan_revision
              (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values ('{Revision}', 'boundary-usage-rls-rev', 1, 'seeded', 1000, 0, '{Operator}');
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            values
              (uuidv7(), '{OrgA}', 1, '{Revision}', 1000, 0, '{MixedGrant}', '{Operator}', 'boundary-usage-plan-a',
               decode(repeat('00', 32), 'hex')),
              (uuidv7(), '{OrgB}', 1, '{Revision}', 2000, 0, '{MixedGrant}', '{Operator}', 'boundary-usage-plan-b',
               decode(repeat('01', 32), 'hex'));
            insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit) values
              (uuidv7(), '{OrgA}', null, '{Period}', 'results', 10, 100),
              (uuidv7(), '{OrgA}', '{ProjectA1}', '{Period}', 'results', 5, 50),
              (uuidv7(), '{OrgA}', '{ProjectA2}', '{Period}', 'results', 3, 50),
              (uuidv7(), '{OrgB}', null, '{Period}', 'results', 20, 200);
            insert into public.usage_rollup
              (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values
              (uuidv7(), '{OrgA}', null, '{Period}', 'results', 10, 1, now()),
              (uuidv7(), '{OrgA}', '{ProjectA1}', '{Period}', 'results', 5, 1, now()),
              (uuidv7(), '{OrgB}', null, '{Period}', 'results', 20, 1, now());
            set session_replication_role = origin;
            """);
        (await _fixture.ScalarAsync<int>(database, "select count(*)::int from public.support_grant")).ShouldBe(2);
        return database;
    }

    [Fact]
    public async Task GrantExpiryBoundary_AtTheExactStatementInstant_IsNotLive_OneMicrosecondBeforeIs()
    {
        var database = await WorldAsync();
        await _fixture.ExecuteAsync(database, """
            create or replace function public.probe_grant_boundary(
              p_grant uuid, p_operator uuid, p_org uuid, p_offset interval)
            returns table (same_instant boolean, active boolean, stored_text text, checked_text text)
            language plpgsql
            as $$
            declare
              v_stored timestamptz;
              v_checked timestamptz;
              v_active boolean;
            begin
              update public.support_grant
                 set expires_at = statement_timestamp() + p_offset
               where id = p_grant;
              select g.expires_at into v_stored from public.support_grant g where g.id = p_grant;
              select l.active, statement_timestamp() into v_active, v_checked
                from evidgate.operator_grant_lookup(p_operator, p_org) l
               where l.grant_id = p_grant;
              return query select v_stored = v_checked, coalesce(v_active, false),
                                  v_stored::text, v_checked::text;
            end
            $$;
            """);

        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await ExecuteAsync(connection, "set session_replication_role = replica");

        var oneMicrosecondBefore = await BoundaryAsync(connection, "1 microsecond");
        oneMicrosecondBefore.SameInstant.ShouldBeFalse(
            "an expiry one microsecond later is not the checking instant: " + oneMicrosecondBefore);
        oneMicrosecondBefore.Active.ShouldBeTrue(
            "a grant expiring one microsecond after the check is still live: " + oneMicrosecondBefore);

        var exactlyAt = await BoundaryAsync(connection, "0");
        exactlyAt.SameInstant.ShouldBeTrue(
            "the stored expires_at must equal the lookup's statement timestamp: " + exactlyAt);
        exactlyAt.Active.ShouldBeFalse(
            "a grant expiring at the checking statement's instant is already refused: " + exactlyAt);

        var oneMicrosecondAfter = await BoundaryAsync(connection, "-1 microsecond");
        oneMicrosecondAfter.Active.ShouldBeFalse(
            "a grant that expired one microsecond before the check is refused: " + oneMicrosecondAfter);

        // Restore a live boundary grant so no later test on the shared world sees it ended.
        (await BoundaryAsync(connection, "1 hour")).Active.ShouldBeTrue();
    }

    [Fact]
    public async Task MixedUsageAndProjectReadGrant_OpensOrgUsageAndOnlyTheNamedProject()
    {
        var database = await WorldAsync();
        await using var scope = await TenantScope.BeginAsync(_fixture.OperatorConnectionString(database));
        await scope.SetAsync("evidgate.support_grant_id", MixedGrant.ToString("D"));
        await scope.SetAsync("evidgate.operator_user_id", Operator.ToString("D"));

        // usage:read opens the organization's usage rows; the named project stays visible through project:read.
        (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter")).ShouldBe(1);
        (await scope.ScalarAsync<int>(
            "select count(*)::int from public.quota_counter where project_id is not null"))
            .ShouldBe(0, "usage:read never opens a project counter, even beside project:read");
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup")).ShouldBe(2);
        (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment")).ShouldBe(1);
        (await scope.ScalarAsync<int>("select count(*)::int from public.project")).ShouldBe(1);
        (await scope.ScalarAsync<int>("select count(*)::int from public.project where id = @p", ("p", ProjectA1)))
            .ShouldBe(1);
        (await scope.ScalarAsync<int>("select count(*)::int from public.project where id = @p", ("p", ProjectA2)))
            .ShouldBe(0, "a project:read grant only opens the projects it names");
        // project:read is the generic read scope the pre-existing organization policy uses; it opens
        // the granted organization row, while usage:read adds only the usage tables.
        (await scope.ScalarAsync<int>("select count(*)::int from public.organization")).ShouldBe(1);
        (await scope.ScalarAsync<string>("select coalesce(evidgate.operator_grant_usage_org()::text, '')"))
            .ShouldBe(OrgA.ToString("D"));
        (await scope.ScalarAsync<string>("select array_to_string(evidgate.operator_grant_read_projects(), ',')"))
            .ShouldBe(ProjectA1.ToString("D"));
    }

    private static async Task<(bool SameInstant, bool Active, string Stored, string Checked)> BoundaryAsync(
        NpgsqlConnection connection, string offset)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select same_instant, active, stored_text, checked_text from public.probe_grant_boundary(@grant, @op, @org, @offset::interval)";
        command.Parameters.AddWithValue("grant", BoundaryGrant);
        command.Parameters.AddWithValue("op", Operator);
        command.Parameters.AddWithValue("org", OrgA);
        command.Parameters.AddWithValue("offset", offset);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        return (
            reader.GetBoolean(0),
            reader.GetBoolean(1),
            reader.GetString(2),
            reader.GetString(3));
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
