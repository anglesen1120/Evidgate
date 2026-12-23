using System.Net;
using Shouldly;
using Xunit;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>A rerun's statement count does not grow with the parent's planned executions, in either scope.</summary>
public sealed partial class RerunRunTests
{
    [Theory]
    [InlineData("full")]
    [InlineData("failed_subset")]
    public async Task StatementCount_IsIndependentOfPlannedExecutionCount(string scope)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, cases: 50, hosts: _hosts);
        var small = await CreateStatementParentAsync(world, world.Cases[..5], variants: 2);
        var large = await CreateStatementParentAsync(world, world.Cases, variants: 20);

        var smallCount = await CountRerunStatementsAsync(world, small, scope);
        var largeCount = await CountRerunStatementsAsync(world, large, scope);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{scope} rerun: 10 planned rows = {smallCount} statements, 1000 planned rows = {largeCount} statements");
        smallCount.ShouldBeGreaterThan(0);
        largeCount.ShouldBe(smallCount, $"{scope}: 10 planned rows = {smallCount}, 1000 planned rows = {largeCount}");
    }

    /// <summary>A parent with <c>cases x variants</c> planned executions, one of them failed in its current revision.</summary>
    private async Task<(Guid RunId, long Planned)> CreateStatementParentAsync(World world, Guid[] cases, int variants)
    {
        var manifest = RunCreationTests.Manifest(world.SuiteRevision, cases, variants, shards: 2);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        var manifestId = await RunCreationTests.UploadAsync(world.Client, world.Admin, world.Project, manifest);
        var parent = await CreateParentAsync(world, manifestId);
        await InsertPassedAttemptsAsync(world, parent, firstFailed: true);
        await PointAtRevisionAsync(world, parent, await AddRevisionAsync(world, parent));
        return (parent, (long)cases.Length * variants);
    }

    private async Task<int> CountRerunStatementsAsync(World world, (Guid RunId, long Planned) parent, string scope)
    {
        const string PlannedCount = "select count(*) from public.planned_execution where org_id = @org and run_id = @run";
        (await ScalarAsync<long>(world, PlannedCount, ("org", world.Org), ("run", parent.RunId))).ShouldBe(parent.Planned);

        world.Api.Statements.Clear();
        var rerun = await RerunAsync(world, parent.RunId, $$"""{"rerun_scope":"{{scope}}"}""");
        rerun.Status.ShouldBe(HttpStatusCode.Created, rerun.ErrorMessage);
        var count = world.Api.Statements.Snapshot().Count(statement => statement.Contains("public.", StringComparison.Ordinal));

        var written = await ScalarAsync<long>(world, PlannedCount, ("org", world.Org), ("run", rerun.Id("run_id")));
        written.ShouldBe(scope == "full" ? parent.Planned : 1);
        return count;
    }
}
