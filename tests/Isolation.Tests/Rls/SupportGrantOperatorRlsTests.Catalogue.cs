using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// The operator policies as a catalogue read from <c>pg_policies</c>, not from a list in this file: a table that
/// gains an operator policy joins every fact below at once, and a table whose policy vanishes turns the known-four
/// check red. Each table must hold rows the valid grant can read, otherwise a zero-row answer proves nothing.
/// </summary>
public sealed partial class SupportGrantOperatorRlsTests
{
    private static readonly string[] OperatorPolicyTables =
    [
        "public.support_grant",
        "public.organization",
        "public.project",
        "public.test_case",
        "public.quota_counter",
        "public.usage_plan_assignment",
        "public.usage_rollup",
    ];

    private async Task<IReadOnlyList<string>> OperatorPolicyCatalogueAsync(string database)
    {
        var tables = await _fixture.ColumnAsync<string>(database, """
            select distinct quote_ident(schemaname) || '.' || quote_ident(tablename)
              from pg_catalog.pg_policies
             where 'evidgate_operator'::name = any (roles)
               and tablename <> 'rls_probe' -- the test template of 0003: no tenant data, its policy predates grants
             order by 1
            """);
        tables.ShouldNotBeEmpty("no table names a policy for evidgate_operator");
        foreach (var known in OperatorPolicyTables)
        {
            tables.ShouldContain(known, "an operator read policy has disappeared");
        }

        return tables;
    }

    private async Task<Dictionary<string, int>> VisibleRowsAsync(
        string database, IReadOnlyList<string> tables, Guid? grant, Guid? user)
    {
        await using var scope = await OperatorAsync(_fixture, database, grant, user);
        var counts = new Dictionary<string, int>();
        foreach (var table in tables)
        {
            counts[table] = await scope.ScalarAsync<int>($"select count(*)::int from {table}");
        }

        return counts;
    }

    [Fact]
    public async Task OperatorPolicyCatalogue_EveryTable_ReadsOnlyUnderTheValidGrant()
    {
        var database = await WorldAsync();
        var tables = await OperatorPolicyCatalogueAsync(database);

        var own = await GrantAsync(database, OrgA, Operator, State.Approved, CaseAndUsageRead, projects: [ProjectA1]);
        var foreign = await GrantAsync(database, OrgA, OtherOperator, State.Approved, CaseAndUsageRead, projects: [ProjectA1]);
        var expired = await GrantAsync(database, OrgA, Operator, State.Expired, CaseAndUsageRead, projects: [ProjectA1]);
        var revoked = await GrantAsync(database, OrgA, Operator, State.Revoked, CaseAndUsageRead, projects: [ProjectA1]);
        var requested = await GrantAsync(database, OrgA, Operator, State.Requested, CaseAndUsageRead, projects: [ProjectA1]);

        foreach (var table in tables)
        {
            (await _fixture.ScalarAsync<int>(database, $"select count(*)::int from {table}"))
                .ShouldBeGreaterThan(0, $"{table} holds no row: seed one so the zero-row facts mean something");
        }

        var control = await VisibleRowsAsync(database, tables, own, Operator);
        foreach (var table in tables)
        {
            control[table].ShouldBeGreaterThan(0, $"{table}: the valid grant reads no row, so the refusals below prove nothing");
        }

        var refused = new (string Case, Guid? Grant, Guid? User)[]
        {
            ("no settings", null, null),
            ("a forged grant id", Guid.CreateVersion7(), Operator),
            ("another operator's grant", foreign, Operator),
            ("an expired grant", expired, Operator),
            ("a revoked grant", revoked, Operator),
            ("a requested grant", requested, Operator),
        };
        foreach (var (name, grant, user) in refused)
        {
            var visible = await VisibleRowsAsync(database, tables, grant, user);
            visible.Where(pair => pair.Value != 0).Select(pair => $"{pair.Key}={pair.Value}")
                .ShouldBeEmpty($"{name} must read no row of any operator-policy table");
        }
    }

    [Fact]
    public async Task OperatorPolicyCatalogue_EveryTable_RefusesInsertUpdateAndDeleteEvenWithAValidGrant()
    {
        var database = await WorldAsync();
        var tables = await OperatorPolicyCatalogueAsync(database);
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{case:*,usage:read}", [ProjectA1]);

        foreach (var table in tables)
        {
            var column = await _fixture.ScalarAsync<string>(database, $"""
                select quote_ident(attname) from pg_catalog.pg_attribute
                 where attrelid = '{table}'::regclass and attnum > 0 and not attisdropped
                 order by attnum limit 1
                """);
            var before = await SnapshotAsync(database, table);

            // The grant is valid and reads rows here: the refusal is the privilege, not an empty result.
            await using (var control = await OperatorAsync(_fixture, database, grant, Operator))
            {
                (await control.ScalarAsync<int>($"select count(*)::int from {table}")).ShouldBeGreaterThan(0, table);
            }

            // A refused statement aborts its transaction, so each one gets its own scope.
            foreach (var sql in new[]
            {
                $"insert into {table} default values",
                $"update {table} set {column} = {column}",
                $"delete from {table}",
            })
            {
                await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
                (await scope.CaptureErrorAsync(sql)).SqlState.ShouldBe("42501", sql);
            }

            (await SnapshotAsync(database, table)).ShouldBe(before, $"{table} changed under a refused write");
        }
    }

    [Fact]
    public async Task BillingWriteGrant_OpensNoOperatorPolicyTable_AndNoReadOrWriteOfTheOrganization()
    {
        var database = await WorldAsync();
        var tables = await OperatorPolicyCatalogueAsync(database);
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{billing:write}", [ProjectA1]);

        var visible = await VisibleRowsAsync(database, tables, grant, Operator);

        // The one row is the grant itself: an operator always reads the grant it presents.
        visible.Where(pair => pair.Value != 0).Select(pair => $"{pair.Key}={pair.Value}")
            .ShouldBe(["public.support_grant=1"]);
        foreach (var action in new[] { "read", "write" })
        {
            await using var scope = await OperatorAsync(_fixture, database, grant, Operator);
            (await scope.ScalarAsync<bool>($"select evidgate.operator_grant_ok('{OrgA}', null, '{action}')"))
                .ShouldBeFalse($"a billing grant must not allow '{action}'");
        }
    }

    [Fact]
    public async Task UsageReadGrant_OpensItsOrgUsageAndNothingElse()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, "{usage:read}", []);
        var projectOnly = await GrantAsync(database, OrgA, Operator, State.Approved, CaseRead, [ProjectA1]);

        await using (var scope = await OperatorAsync(_fixture, database, grant, Operator))
        {
            // Org A only: its org-level counter, its rollup and its plan assignment; never the project counter.
            (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter")).ShouldBe(1);
            (await scope.ScalarAsync<int>(
                    "select count(*)::int from public.quota_counter where project_id is not null"))
                .ShouldBe(0, "a usage:read grant opens no project counter");
            (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup")).ShouldBe(1);
            (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment")).ShouldBe(1);
            (await scope.ScalarAsync<int>(
                    $"select count(*)::int from public.usage_plan_assignment where org_id = '{OrgB}'"))
                .ShouldBe(0, "the other organization's assignment stays hidden");
            (await scope.ScalarAsync<string>(
                    "select metric from public.quota_counter where org_id = (select evidgate.operator_grant_usage_org())"))
                .ShouldBe("results");

            // usage:read ends in ':read' and still opens neither the organization row nor any content.
            foreach (var table in new[] { "organization", "project", "test_case" })
            {
                (await scope.ScalarAsync<int>($"select count(*)::int from public.{table}"))
                    .ShouldBe(0, $"usage:read opens no {table} row");
            }
        }

        // Beside billing:write, with a project listed, it still opens no project content.
        var withProject = await GrantAsync(
            database, OrgA, Operator, State.Approved, "{billing:write,usage:read}", [ProjectA1]);
        await using (var scope = await OperatorAsync(_fixture, database, withProject, Operator))
        {
            foreach (var table in new[] { "organization", "project", "test_case" })
            {
                (await scope.ScalarAsync<int>($"select count(*)::int from public.{table}"))
                    .ShouldBe(0, $"usage:read with billing:write opens no {table} row");
            }
        }

        // Each refused column read aborts its transaction, so each one gets its own scope.
        foreach (var deniedColumn in new[]
        {
            "select ai_credit_limit_micro from public.usage_plan_assignment",
            "select request_key from public.usage_plan_assignment",
            "select warn_ratio from public.quota_counter",
        })
        {
            await using var refused = await OperatorAsync(_fixture, database, grant, Operator);
            (await refused.CaptureErrorAsync(deniedColumn)).SqlState.ShouldBe("42501", deniedColumn);
        }

        // A project:read grant, even one with the projects listed, opens none of the three usage tables.
        await using (var scope = await OperatorAsync(_fixture, database, projectOnly, Operator))
        {
            (await scope.ScalarAsync<int>("select count(*)::int from public.quota_counter")).ShouldBe(0);
            (await scope.ScalarAsync<int>("select count(*)::int from public.usage_rollup")).ShouldBe(0);
            (await scope.ScalarAsync<int>("select count(*)::int from public.usage_plan_assignment")).ShouldBe(0);
        }

        await using var probe = await OperatorAsync(_fixture, database, projectOnly, Operator);
        (await probe.ScalarAsync<string>("select coalesce(evidgate.operator_grant_usage_org()::text, '')")).ShouldBeEmpty();
    }

    private Task<string> SnapshotAsync(string database, string table) =>
        _fixture.ScalarAsync<string>(database, $"""
            select count(*)::text || ':' || coalesce(md5(string_agg(x::text, '|' order by x::text)), '')
              from {table} x
            """);
}
