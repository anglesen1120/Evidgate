using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 5's cancel half: a queued hosted run can be canceled, which cancels its job too, and a short
/// configured queue timeout reaches the job document.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunQueueTimeoutTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task CancelQueuedHostedRun_Is202_CancelsRunAndJob()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        var canceled = await CancelRunTestData.CancelAsync(hosted.World, runId, reason: null);

        canceled.Status.ShouldBe(HttpStatusCode.Accepted, canceled.ErrorMessage);
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.run where id = '{runId:D}'")).ShouldBe("canceled");
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select state from public.job where org_id = '{hosted.Org:D}' and run_id = '{runId:D}'"))
            .ShouldBe("canceled");
        var detail = await HostedRunWorld.GetRunAsync(hosted, runId);
        detail.TryGetProperty("hosted_request", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task HostedRun_WithShortQueueTimeout_QueuesJobWhoseTimeoutIsTheConfiguredOne()
    {
        await using var hosted = await HostedRunWorld.StartAsync(
            fixture, hosts, configuration: HostedRunWorld.Admitted(queueTimeoutSeconds: 1));

        var created = await hosted.CreateAsync();

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var spec = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select spec::text from public.job_spec where org_id = '{hosted.Org:D}'");
        System.Text.Json.JsonDocument.Parse(spec).RootElement.GetProperty("queue_timeout_s").GetInt32().ShouldBe(1);
    }
}
