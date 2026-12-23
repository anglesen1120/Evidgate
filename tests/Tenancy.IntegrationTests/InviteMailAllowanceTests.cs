using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>evidgate.invite_mail_admit</c> on separate connections: parallel requests cannot pass the address cap
/// of 3, the organization cap of 50, and rows older than 24 hours no longer count.
/// </summary>
[Trait("Category", "Docker")]
public sealed class InviteMailAllowanceTests(PostgresTenancyFixture fixture)
{
    private const string AdmitSql = "select evidgate.invite_mail_admit(@recipient)";

    [Fact]
    public async Task InviteMailAdmit_ParallelSameAddressOnSeparateConnections_AdmitsExactlyThree()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var org = await SeedOrganizationAsync(database);
        var connectionString = fixture.AppConnectionString(database);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var attempts = Enumerable.Range(0, 20).Select(async _ =>
        {
            await gate.Task.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
            await using var scope = await TenantScope.BeginAsync(connectionString, org);
            var admitted = await scope.ScalarAsync<bool>(
                AdmitSql,
                ("recipient", "same.address@example.test"));
            await scope.CommitAsync();
            return admitted;
        }).ToArray();

        gate.SetResult();
        var results = await Task.WhenAll(attempts);

        results.Count(admitted => admitted).ShouldBe(3);
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_admission where org_id = '{org:D}'"))
            .ShouldBe(3);
    }

    [Fact]
    public async Task InviteMailAdmit_PerOrganizationCap_StopsAtFifty()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var org = await SeedOrganizationAsync(database);
        var connectionString = fixture.AppConnectionString(database);
        var admitted = 0;

        await using (var scope = await TenantScope.BeginAsync(connectionString, org))
        {
            for (var index = 0; index < 51; index++)
            {
                if (await scope.ScalarAsync<bool>(AdmitSql, ("recipient", $"person-{index}@example.test")))
                {
                    admitted++;
                }
            }

            await scope.CommitAsync();
        }

        admitted.ShouldBe(50);
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_admission where org_id = '{org:D}'"))
            .ShouldBe(50);
    }

    [Fact]
    public async Task InviteMailAdmit_RowsOlderThanDay_NoLongerCount()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var org = await SeedOrganizationAsync(database);
        var connectionString = fixture.AppConnectionString(database);

        for (var index = 0; index < 3; index++)
        {
            await fixture.ExecuteAsync(
                database,
                $"""
                insert into public.invite_mail_admission (org_id, recipient_hash, created_at)
                values ('{org:D}', sha256(convert_to('old@example.test', 'UTF8')), now() - interval '25 hours')
                """);
        }

        await using var scope = await TenantScope.BeginAsync(connectionString, org);
        var admitted = await scope.ScalarAsync<bool>(AdmitSql, ("recipient", "old@example.test"));
        await scope.CommitAsync();

        admitted.ShouldBeTrue("three admissions older than 24 hours no longer count against the address cap");
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_admission where org_id = '{org:D}'"))
            .ShouldBe(1, "the expired rows were removed by this admission");
    }

    private async Task<Guid> SeedOrganizationAsync(string database)
    {
        var org = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $"insert into public.organization (id, name, slug) values ('{org:D}', 'Acme', '{Unique.Slug("allowance")}')");
        return org;
    }
}
