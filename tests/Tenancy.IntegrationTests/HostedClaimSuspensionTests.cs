using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An organization that is not active gets no hosted work: every job token of it is refused, so a job handed out
/// there could only run unheard until its lease ended.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedClaimSuspensionTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task Claim_AJobOfASuspendedOrganization_IsNotHandedOut_AndStaysQueued()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        await SetStatusAsync(hosted, "suspended");

        // Gone before the lookup's limit, so such jobs cannot crowd out another organization's.
        (await OfferedAsync(hosted, worker)).ShouldBe(0L);
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker)).ShouldBeNull();

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldContain("jobs=queued/0");

        // Positive control: the same job is handed out once the organization is active again.
        await SetStatusAsync(hosted, "active");
        (await OfferedAsync(hosted, worker)).ShouldBe(1L);
        (await HostedChain.ClaimJobAsync(hosted.Client, worker)).JobId.ShouldBe(queued.JobId);
    }

    private static Task<long> OfferedAsync(HostedRunWorld hosted, HostedWorkerCredential worker) =>
        hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from evidgate_resolve.next_hosted_jobs('{worker.Id:D}', 'suspension-probe', 2)");

    private static Task SetStatusAsync(HostedRunWorld hosted, string status) =>
        hosted.Fixture.ExecuteAsync(
            hosted.Database, $"update public.organization set status = '{status}' where id = '{hosted.Org:D}'");
}
