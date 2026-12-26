// The base a locator repair starts from, read from approved scripts and run pins in the real database: which revision a
// run pinned for a case, its bound locators, and the test ids the same case version used before it.
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using Authoring = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests;
using Script = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.StabilityScript;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class RepairBaseReaderTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly Authoring _authoring;

    public RepairBaseReaderTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _authoring) = (fixture, new Authoring(fixture, hosts));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindAsync_PinnedRevision_ReturnsItsLocatorsAndOnlyTheEarlierTestIdsOfItsCaseVersion()
    {
        await using var world = await _authoring.StartAsync();
        var env = await _authoring.SeedStabilityEnvAsync(world);
        var otherCase = await _authoring.SeedStabilityScriptAsync(world, "other-case");
        await SetTestIdAsync(world, otherCase, 1, "other-case-button");
        var oldest = await Authoring.ApproveStabilityScriptAsync(world, env, "oldest");
        await SetTestIdAsync(world, oldest, 1, "save-button");
        var older = await Authoring.ApproveStabilityScriptAsync(world, env, "older");
        await SetTestIdAsync(world, older, 1, "save-button");
        await SetTestIdAsync(world, older, 2, "pay-button");
        var pinned = await Authoring.ApproveStabilityScriptAsync(world, env, "base");
        await SetTestIdAsync(world, pinned, 2, "base-button");
        var later = await Authoring.ApproveStabilityScriptAsync(world, env, "later");
        await SetTestIdAsync(world, later, 1, "later-button");
        var run = await PinnedRunAsync(world, pinned);

        var found = await FindAsync(world, world.Project, run, env.TestCaseId);

        var repair = found.ShouldNotBeNull();
        repair.RevisionId.ShouldBe(pinned.RevisionId);
        repair.ContentHash.ShouldBe(pinned.ContentHash);
        repair.Steps.ShouldBe(
        [
            new AuthoringStepLocator(1, "role", "button", "Save"),
            new AuthoringStepLocator(2, "testid", "base-button", null),
        ]);
        repair.EarlierTestIds.ShouldBe(
        [
            new AuthoringEarlierTestId(1, "save-button"),
            new AuthoringEarlierTestId(2, "pay-button"),
        ]);
    }

    [Fact]
    public async Task FindAsync_RunWithoutAPinOfThatCaseInThatProject_ReturnsNull()
    {
        await using var world = await _authoring.StartAsync();
        var script = await _authoring.SeedStabilityScriptAsync(world, "no-pin");
        var run = await PinnedRunAsync(world, script);

        (await FindAsync(world, world.Project, run, script.Env.TestCaseId)).ShouldNotBeNull();
        (await FindAsync(world, world.Project, Guid.CreateVersion7(), script.Env.TestCaseId)).ShouldBeNull();
        (await FindAsync(world, world.Project, run, Guid.CreateVersion7())).ShouldBeNull();
        (await FindAsync(world, Guid.CreateVersion7(), run, script.Env.TestCaseId)).ShouldBeNull();
    }

    [Fact]
    public async Task FindAsync_TwoPinnedRevisionsOfOneCase_ReturnsNull()
    {
        await using var world = await _authoring.StartAsync();
        var first = await _authoring.SeedStabilityScriptAsync(world, "first");
        var second = await Authoring.ApproveStabilityScriptAsync(world, first.Env, "second");
        var run = await PinnedRunAsync(world, first);
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.script_run_pin (org_id, project_id, run_id, script_id, content_hash)
            values ('{world.Org:D}', '{world.Project:D}', '{run:D}', '{second.ScriptId:D}', '{second.ContentHash}')
            """);

        (await FindAsync(world, world.Project, run, first.Env.TestCaseId)).ShouldBeNull();
    }

    private Task<Guid> PinnedRunAsync(World world, Script script) =>
        _authoring.QueueRunAsync(world, script, new Authoring.StabilityFactsReader());

    // Approved steps are append-only, so the seed lifts the triggers to give a stored step a test id.
    private Task SetTestIdAsync(World world, Script script, int stepNo, string testId) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"""
            set session_replication_role = replica;
            update public.generated_script_step
               set locator_strategy = 'testid', locator_value = '{testId}', locator_name = null
             where org_id = '{world.Org:D}' and script_id = '{script.ScriptId:D}' and step_no = {stepNo};
            """);

    private static async Task<AuthoringRepairBase?> FindAsync(World world, Guid projectId, Guid runId, Guid caseId)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, true, Token);
        return await provider.GetRequiredService<IAuthoringRepairBaseReader>()
            .FindAsync(projectId, runId, caseId, Token);
    }
}
