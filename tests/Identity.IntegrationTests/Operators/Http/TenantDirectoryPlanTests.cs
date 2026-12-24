using System.Text;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The directory's continuation page reads the key range through the primary key: the plan of the statement
/// the definer really runs is captured with auto_explain on a superuser connection over an analyzed table.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryPlanTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Directory_ContinuationPage_PlanUsesOrganizationPkey()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.organization (id, name, slug)
            select ('00000000-0000-7000-8000-' || lpad(to_hex(g), 12, '0'))::uuid,
                   'org-' || g, 'org-' || g
              from generate_series(1, 3000) g;
            analyze public.organization;
            """);

        var subject = "op-dir-plan-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);
        var secrets = host.Services.GetRequiredService<SessionSecrets>();
        var hashes = secrets.Candidates(Encoding.ASCII.GetBytes("operator-session:" + signed.SessionCookie))
            .Select(candidate => candidate.Hash)
            .ToArray();
        hashes.ShouldNotBeEmpty("the host must hash the signed operator session");

        var notices = await ContinuationNoticesAsync(dedicated, hashes, AfterId(1500));

        var organizationPlans = notices
            .Where(text => text.Contains("organization_pkey", StringComparison.Ordinal))
            .ToArray();
        organizationPlans.ShouldNotBeEmpty(
            "auto_explain must log the continuation statement's plan: " + string.Join(" || ", notices));
        organizationPlans.Any(text => text.Contains("Seq Scan on organization", StringComparison.Ordinal))
            .ShouldBeFalse();
        organizationPlans.ShouldContain(text => text.Contains("Index Cond", StringComparison.Ordinal));
    }

    private static Guid AfterId(int number) =>
        Guid.Parse("00000000-0000-7000-8000-" + number.ToString("x12", System.Globalization.CultureInfo.InvariantCulture));

    private static async Task<string[]> ContinuationNoticesAsync(DatabaseFixture database, byte[][] hashes, Guid after)
    {
        var name = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Database!;
        await using var connection = await database.OpenSuperuserAsync(name, Token);
        var notices = new List<string>();
        connection.Notice += (_, args) =>
        {
            lock (notices)
            {
                notices.Add(args.Notice.MessageText);
            }
        };

        foreach (var sql in new[]
        {
            "load 'auto_explain'",
            "set auto_explain.log_min_duration = 0",
            "set auto_explain.log_analyze = on",
            "set auto_explain.log_nested_statements = on",
            "set auto_explain.log_level = 'notice'",
        })
        {
            await using var setup = connection.CreateCommand();
            setup.CommandText = sql;
            await setup.ExecuteNonQueryAsync(Token);
        }

        await using var call = connection.CreateCommand();
        call.CommandText =
            "select outcome, organization_id from evidgate.operator_organization_directory(@hashes, @after, 200, 'dir-plan')";
        call.Parameters.Add(
            new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        call.Parameters.AddWithValue("after", after);
        var ids = new List<Guid>();
        await using (var reader = await call.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                reader.GetString(0).ShouldBe("listed");
                ids.Add(reader.GetGuid(1));
            }
        }

        // The definer hands out one row past the page when a further page exists.
        ids.Count.ShouldBe(201);
        ids[0].ShouldBeGreaterThan(after);
        lock (notices)
        {
            return [.. notices];
        }
    }
}
