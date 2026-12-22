using Npgsql;
using Shouldly;
using Xunit;
using NpgsqlTenantScopeFactory = Evidgate.BuildingBlocks.Persistence.Tenancy.NpgsqlTenantScopeFactory;
using SupportReadAccessor = Evidgate.BuildingBlocks.Persistence.Tenancy.SupportReadAccessor;
using SupportReadGrant = Evidgate.BuildingBlocks.Persistence.Tenancy.SupportReadGrant;

namespace Isolation.Tests;

public sealed partial class SupportGrantOperatorRlsTests
{
    private static readonly string[] ScopeSettings =
    [
        "evidgate.org_id",
        "evidgate.project_id",
        "evidgate.support_grant_id",
        "evidgate.operator_user_id",
    ];

    private static async Task<T> ProbeAsync<T>(NpgsqlConnection connection, string sql, NpgsqlTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>
    /// A pool of one on the operator role, so the scope that ends and the connection probed afterwards are the same
    /// backend. The tenant scope is opened by the production factory under a published grant, as the operator route
    /// does; the grant settings are transaction-local, so neither commit nor rollback may leave one behind — also
    /// when the pool does not reset the session, which is the case this fact exists for.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task SupportScope_HandsTheConnectionBackWithNoTenantOrGrantSetting(bool commit, bool noResetOnClose)
    {
        var token = TestContext.Current.CancellationToken;
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, projects: [ProjectA1]);
        var builder = new NpgsqlConnectionStringBuilder(_fixture.OperatorConnectionString(database))
        {
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = 1,
            NoResetOnClose = noResetOnClose,
            Timeout = 10,
        };
        await using var dataSource = NpgsqlDataSource.Create(builder.ConnectionString);

        int pid;
        string baselineTimeout;
        await using (var probe = await dataSource.OpenConnectionAsync(token))
        {
            pid = await ProbeAsync<int>(probe, "select pg_backend_pid()");
            baselineTimeout = await ProbeAsync<string>(probe, "select current_setting('statement_timeout')");
        }

        var accessor = new SupportReadAccessor();
        var factory = new NpgsqlTenantScopeFactory(dataSource, accessor);
        accessor.Publish(new SupportReadGrant(Operator, grant, OrgA, "project:read", "organization", null, dataSource));
        await using (var scope = await factory.BeginAsync(OrgA, ProjectA1, false, token))
        {
            (await ProbeAsync<int>(scope.Connection, "select pg_backend_pid()", scope.Transaction)).ShouldBe(pid);
            (await ProbeAsync<string>(scope.Connection, "select current_setting('evidgate.support_grant_id', true)", scope.Transaction))
                .ShouldBe(grant.ToString("D"), "the scope under a grant carries its settings");
            (await ProbeAsync<string>(scope.Connection, "select current_setting('evidgate.org_id', true)", scope.Transaction))
                .ShouldBe(OrgA.ToString("D"));
            (await ProbeAsync<string>(scope.Connection, "select current_setting('evidgate.project_id', true)", scope.Transaction))
                .ShouldBe(ProjectA1.ToString("D"));
            (await ProbeAsync<long>(scope.Connection, "select count(*) from public.project", scope.Transaction)).ShouldBe(1L);
            if (commit) await scope.CommitAsync(token);
        }

        // The pool holds one connection: this open waits for the scope's own backend or times out.
        await using var after = await dataSource.OpenConnectionAsync(token);
        (await ProbeAsync<int>(after, "select pg_backend_pid()")).ShouldBe(pid, "the probe must run on the scope's backend");
        foreach (var setting in ScopeSettings)
        {
            (await ProbeAsync<string>(after, $"select coalesce(current_setting('{setting}', true), '')"))
                .ShouldBeEmpty($"{setting} leaked to the next user of the pooled connection");
        }

        (await ProbeAsync<string>(after, "select current_setting('statement_timeout')")).ShouldBe(baselineTimeout);
        (await ProbeAsync<string>(after, "select coalesce(evidgate.operator_grant_id()::text, '')")).ShouldBeEmpty();
        (await ProbeAsync<long>(after, "select count(*) from public.project")).ShouldBe(0L, "the next user holds no grant");

        (await _fixture.ScalarAsync<int>(database, $"""
            select count(*)::int from public.audit_log
             where org_id = '{OrgA}' and action = 'support.read' and metadata->>'support_grant_id' = '{grant}'
            """)).ShouldBe(commit ? 1 : 0, commit ? "the commit records the read" : "a rolled-back read records nothing");
    }
}
