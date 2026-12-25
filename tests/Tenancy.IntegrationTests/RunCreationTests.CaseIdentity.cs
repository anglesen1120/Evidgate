using System.Net;
using System.Text.Json;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The planned <c>execution_key</c> is computed over the case's <c>annotation_id</c>, the id in the customer's test
/// file, never over the server's <c>test_case.id</c>: a reporter only knows the former.
/// </summary>
public sealed partial class RunCreationTests
{
    /// <summary>The <c>evidgate.id</c> values <see cref="ManifestTests.SeedCasesAsync"/> writes into its files.</summary>
    private static readonly Guid[] FileIds =
    [
        Guid.Parse("018f2f0e-8a52-7c4b-9d3e-000000000000"),
        Guid.Parse("018f2f0e-8a52-7c4b-9d3e-000000000001"),
    ];

    /// <summary>One stored planned execution with both ids of its case.</summary>
    internal sealed record PlannedKey(
        string Key, string VariantHash, string TargetEnv, string ShardId, Guid CaseId, Guid AnnotationId);

    internal static async Task<List<PlannedKey>> PlannedKeysAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid runId)
    {
        var rows = await fixture.ColumnAsync<string>(
            database,
            "select pe.execution_key || '|' || pe.variant_hash || '|' || pe.target_env || '|' || pe.shard_id || '|' "
            + "|| c.id::text || '|' || c.annotation_id::text "
            + "from public.planned_execution pe "
            + "join public.test_revision r on r.org_id = pe.org_id and r.id = pe.case_revision_id "
            + "join public.test_case c on c.org_id = r.org_id and c.id = r.case_id "
            + $"where pe.org_id = '{org}' and pe.run_id = '{runId}' order by pe.execution_key");

        return
        [
            .. rows.Select(row => row.Split('|')).Select(part =>
                new PlannedKey(part[0], part[1], part[2], part[3], Guid.Parse(part[4]), Guid.Parse(part[5]))),
        ];
    }

    /// <summary>
    /// One batch per shard to <c>POST /v1/runs/{r}/events</c> as a reporter: a service principal of the run's
    /// project with <c>event:write</c>.
    /// </summary>
    internal static async Task<List<ApiAnswer>> ReportAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid project,
        Guid runId,
        IEnumerable<(string Key, string ShardId)> executions)
    {
        await using var host = TenancyApiFactory.WithPrincipal(
            fixture.AppConnectionString(database), org, project, IngestTestWorld.Writer(projectScope: project));
        using var client = host.CreateClient();
        var answers = new List<ApiAnswer>();

        foreach (var shard in executions.GroupBy(execution => execution.ShardId))
        {
            var events = shard.Select((execution, index) => (object)IngestEventBatchTests.Event(
                Guid.CreateVersion7(), execution.Key, sequence: index + 1, producerId: shard.Key)).ToArray();
            answers.Add(await client.SendRawAsync(
                HttpMethod.Post,
                $"/v1/runs/{runId:D}/events",
                _ => { },
                JsonSerializer.Serialize(IngestEventBatchTests.Batch(events))));
        }

        return answers;
    }

    [Fact]
    public async Task CreateRun_PlansTheKeyOfTheFileId_AndAcceptsAReportThatCarriesIt()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);

        var created = await CreateRunAsync(world, RunBody(world.ManifestId));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var run = created.Id("run_id");

        var planned = await PlannedKeysAsync(_fixture, world.Database, world.Org, run);
        planned.Count.ShouldBe(4);
        planned.Select(row => row.AnnotationId).Distinct().Order().ShouldBe(FileIds);
        planned.ShouldAllBe(row => row.CaseId != row.AnnotationId);
        foreach (var row in planned)
        {
            row.Key.ShouldBe(ExecutionKey.Compute(row.AnnotationId, row.VariantHash, row.TargetEnv));
            row.Key.ShouldNotBe(ExecutionKey.Compute(row.CaseId, row.VariantHash, row.TargetEnv));
        }

        // What a reporter computes from the file alone, without the server ids.
        var reported = planned
            .Select(row => (ExecutionKey.Compute(row.AnnotationId, row.VariantHash, row.TargetEnv), row.ShardId))
            .ToList();
        var answers = await ReportAsync(_fixture, world.Database, world.Org, world.Project, run, reported);

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.OK);
        answers.Sum(answer => answer.Body.GetProperty("accepted").GetInt32()).ShouldBe(4);
        (await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.event where org_id = '{world.Org}' and run_id = '{run}'"))
            .ShouldBe(4);
    }
}
