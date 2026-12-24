using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The database side of the staff directory and usage reads: the operator role reads no organization without a
/// grant, never bypasses row security, and only the operator role executes the two new definers.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryRoleTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string DirectoryCall =
        "select * from evidgate.operator_organization_directory(array[]::bytea[], null, 10, 'role-test')";

    [Fact]
    public async Task OperatorRole_ReadsNoOrganizationWithoutAGrant_AndHoldsNoBypass()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var orgId = Guid.Parse("44444444-4444-7444-8444-4444444444a1");
        await dedicated.SeedAsync(
            "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            [("id", (object)orgId), ("name", "role test org"), ("slug", "role-test-org")],
            Token);

        await using var operatorConnection = new NpgsqlConnection(dedicated.OperatorConnectionString);
        await operatorConnection.OpenAsync(Token);

        (await ScalarAsync<long>(operatorConnection, "select count(*) from public.organization"))
            .ShouldBe(0L, "without a grant setting the operator reads no organization");

        await ExecuteAsync(
            operatorConnection,
            "set evidgate.support_grant_id = '55555555-5555-7555-8555-5555555555a1'; "
            + "set evidgate.operator_user_id = '33333333-3333-7333-8333-333333333301'");
        (await ScalarAsync<long>(operatorConnection, "select count(*) from public.organization"))
            .ShouldBe(0L, "an unknown grant opens no organization");

        var bypass = await ScalarAsync<bool>(
            operatorConnection,
            "select rolbypassrls from pg_catalog.pg_roles where rolname = 'evidgate_operator'");
        bypass.ShouldBeFalse("evidgate_operator must never hold BYPASSRLS");

        // Positive control: the row exists, so the operator's zero rows come from the policy and not an empty table.
        await using var ownerConnection = new NpgsqlConnection(dedicated.OwnerConnectionString);
        await ownerConnection.OpenAsync(Token);
        (await ScalarAsync<long>(ownerConnection, "select count(*) from public.organization where id = @id", ("id", orgId)))
            .ShouldBe(1L);
    }

    [Fact]
    public async Task DirectoryAndUsageFunctions_AreExecutableByTheOperatorRoleAndRefusedToTheAppRole()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var operatorId = Guid.Parse("33333333-3333-7333-8333-333333333301");
        var orgId = Guid.Parse("44444444-4444-7444-8444-4444444444a2");
        await dedicated.SeedAsync(
            """
            insert into public.organization (id, name, slug) values (@org, 'role test org', 'role-test-org-2');
            insert into public.platform_operator (id, issuer, subject)
              values (@operator, 'https://accounts.google.com', 'op-role-test');
            """,
            [("org", (object)orgId), ("operator", (object)operatorId)],
            Token);

        await using (var operatorConnection = new NpgsqlConnection(dedicated.OperatorConnectionString))
        {
            await operatorConnection.OpenAsync(Token);
            (await ScalarAsync<string>(operatorConnection, "select outcome from evidgate.operator_organization_directory(array[]::bytea[], null, 10, 'role-test')"))
                .ShouldBe("unauthenticated", "the operator role reaches the definer and gets the unauthenticated outcome");
            (await ScalarAsync<string>(
                    operatorConnection,
                    "select outcome from evidgate.operator_organization_directory(array[decode(repeat('00', 32), 'hex')], null, 10, 'role-test')"))
                .ShouldBe("unauthenticated");
            (await ScalarAsync<string>(operatorConnection, "select coalesce(evidgate.operator_grant_usage_org()::text, '')"))
                .ShouldBeEmpty("no grant means no usage organization");
        }

        await using (var appConnection = new NpgsqlConnection(dedicated.AppConnectionString))
        {
            await appConnection.OpenAsync(Token);
            foreach (var sql in new[]
            {
                DirectoryCall,
                "select evidgate.operator_grant_usage_org()",
            })
            {
                var error = await Should.ThrowAsync<PostgresException>(
                    () => ExecuteAsync(appConnection, sql), sql);
                error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, sql);
            }
        }

        await using var ownerConnection = new NpgsqlConnection(dedicated.OwnerConnectionString);
        await ownerConnection.OpenAsync(Token);
        (await ScalarAsync<long>(
            ownerConnection,
            "select count(*) from public.platform_operator_audit where action = 'organization_directory.read'"))
            .ShouldBe(0L, "an unauthenticated directory call writes no audit row");
    }

    [Fact]
    public async Task UsageTables_GrantOnlyTheStatedColumnsAndNoWrite()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        await using var connection = new NpgsqlConnection(dedicated.OwnerConnectionString);
        await connection.OpenAsync(Token);

        var facts = await ColumnAsync(connection, """
            select has_column_privilege('evidgate_operator', 'public.quota_counter', 'org_id', 'select'),
                   has_column_privilege('evidgate_operator', 'public.quota_counter', 'project_id', 'select'),
                   has_column_privilege('evidgate_operator', 'public.quota_counter', 'quota_limit', 'select'),
                   has_column_privilege('evidgate_operator', 'public.quota_counter', 'warn_ratio', 'select'),
                   has_column_privilege('evidgate_operator', 'public.usage_plan_assignment', 'results_limit', 'select'),
                   has_column_privilege('evidgate_operator', 'public.usage_plan_assignment', 'ai_credit_limit_micro', 'select'),
                   has_table_privilege('evidgate_operator', 'public.quota_counter', 'insert'),
                   has_table_privilege('evidgate_operator', 'public.usage_plan_assignment', 'update'),
                   has_table_privilege('evidgate_operator', 'public.usage_rollup', 'delete'),
                   has_function_privilege('evidgate_operator', 'evidgate.operator_organization_directory(bytea[], uuid, integer, text)', 'execute'),
                   has_function_privilege('evidgate_operator', 'evidgate.operator_grant_usage_org()', 'execute')
            """);

        facts.ShouldBe([true, true, true, false, true, false, false, false, false, true, true]);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private static Task<bool[]> ColumnAsync(NpgsqlConnection connection, string sql) =>
        ColumnAsync(connection, sql, 11);

    private static async Task<bool[]> ColumnAsync(NpgsqlConnection connection, string sql, int count)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue();
        var values = new bool[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = reader.GetBoolean(index);
        }

        return values;
    }
}
