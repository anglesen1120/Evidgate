using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using Authoring = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The hourly script stability sweep over the real database: a red run it applies without any route call, the
/// system audit row, the bounded batches of the due definer and the per-script failure isolation.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ScriptStabilitySweepTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly Authoring _authoring;

    public ScriptStabilitySweepTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _authoring) = (fixture, new Authoring(fixture, hosts));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // This class runs beside the route tests, whose telemetry capture hears every span: it needs its own canaries.
    private const string Title = "TITLE-CANARY-sweep-2d81";
    private const string Step = "STEP-CANARY-sweep-6a04";
    private const string Locator = "LOCATOR-CANARY-sweep-b35e";
    private const string FileName = "FILE-CANARY-sweep-f917.spec.ts";
    private const string StepsJson =
        $$"""{"steps":[{"no":1,"action":"{{Step}}","expected":"Shown"},{"no":2,"action":"Click pay","expected":"Paid"}]}""";

    [Fact]
    public async Task ScriptStabilitySweep_SweepSetsFlaky_AppliesRedRunWritesOneSystemAuditAndStaysLeakFree()
    {
        var reader = new Authoring.StabilityFactsReader();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await _authoring.StartStabilityWorldAsync(reader, database.Name);
        var env = await _authoring.SeedStabilityEnvAsync(world, Title, StepsJson, FileName);
        var script = await Authoring.ApproveStabilityScriptAsync(world, env, "sweep", Locator);
        await _authoring.SetScriptStateAsync(world, script.ScriptId, "active");
        _ = await _authoring.QueueRunsAsync(world, script, reader, 1, green: false, startMinute: 5);
        var versionBefore = await _authoring.ScriptVersionAsync(world, script.ScriptId);

        var handler = BuildHandler(world);
        await handler.HandleAsync(new ScriptStabilitySweepPayload(), null, Token);

        (await _authoring.ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await _authoring.ScriptVersionAsync(world, script.ScriptId)).ShouldBe(versionBefore + 1);
        (await _authoring.StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await _authoring.StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await _authoring.AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(1);
        (await _authoring.AuditActorAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe("system|system");
        var audit = await _authoring.AuditRowsTextAsync(world, "authoring.script.stability");
        audit.ShouldContain("from_state");
        audit.ShouldContain("to_state");
        audit.ShouldContain("signal");
        foreach (var canary in new[]
                 {
                     Title, Step, Locator, FileName,
                 })
        {
            audit.ShouldNotContain(canary);
        }

        await handler.HandleAsync(new ScriptStabilitySweepPayload(), null, Token);

        (await _authoring.ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await _authoring.ScriptVersionAsync(world, script.ScriptId)).ShouldBe(versionBefore + 1);
        (await _authoring.StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await _authoring.AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(1);
    }

    [Fact]
    public async Task ScriptStabilitySweep_TimeBudgetSpent_StartsNoFurtherScript()
    {
        var reader = new Authoring.StabilityFactsReader();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await _authoring.StartStabilityWorldAsync(reader, database.Name);
        var env = await _authoring.SeedStabilityEnvAsync(world, Title, StepsJson, FileName);
        var first = await Authoring.ApproveStabilityScriptAsync(world, env, "budget-one", Locator);
        var second = await Authoring.ApproveStabilityScriptAsync(world, env, "budget-two", Locator);
        _ = await _authoring.QueueRunsAsync(world, first, reader, 1, green: true, startMinute: 5);
        _ = await _authoring.QueueRunsAsync(world, second, reader, 1, green: true, startMinute: 6);

        await BuildHandler(world, new BudgetSpentAfterOneScript())
            .HandleAsync(new ScriptStabilitySweepPayload(), null, Token);

        var left = await _authoring.StabilityPendingCountAsync(world, first.ScriptId)
            + await _authoring.StabilityPendingCountAsync(world, second.ScriptId);
        left.ShouldBe(1);
    }

    [Fact]
    public async Task ScriptStabilitySweep_DueRead_IsBoundedOldestFirstAndSkipsPendingAfterTheFireStart()
    {
        var reader = new Authoring.StabilityFactsReader();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await _authoring.StartStabilityWorldAsync(reader, database.Name);
        var first = await _authoring.SeedStabilityScriptAsync(world, "batch-a");
        var second = await _authoring.SeedStabilityScriptAsync(world, "batch-b");
        var later = await _authoring.SeedStabilityScriptAsync(world, "batch-c");
        var stamp = DateTimeOffset.UtcNow;
        for (var i = 0; i < 3; i++)
        {
            _ = await _authoring.QueueRunAsync(world, first, reader, checkedAt: stamp.AddMinutes(-10 + i));
        }

        for (var i = 0; i < 2; i++)
        {
            _ = await _authoring.QueueRunAsync(world, second, reader, checkedAt: stamp.AddMinutes(-3 + i));
        }

        _ = await _authoring.QueueRunAsync(world, later, reader, checkedAt: stamp.AddHours(1));
        var store = new ScriptStabilitySweepStore(new SweepRoleSource(_fixture, world.Database));
        var before = await store.ClockAsync(Token);

        var three = await store.DueAsync(before, 3, Token);
        three.Select(item => item.ScriptId).ShouldBe([first.ScriptId], "three rows of the oldest script fill the batch");
        var four = await store.DueAsync(before, 4, Token);
        four.Select(item => item.ScriptId).ShouldBe([first.ScriptId, second.ScriptId]);
        four.ShouldAllBe(item => item.OrgId == world.Org && item.ProjectId == world.Project);
        four.Any(item => item.ScriptId == later.ScriptId).ShouldBeFalse("pending after the fire start is not due");
        (await store.DueAsync(before, 1, Token)).Select(item => item.ScriptId).ShouldBe([first.ScriptId]);
        (await store.DueAsync(before, 0, Token)).Select(item => item.ScriptId).ShouldBe([first.ScriptId], "a zero limit clamps to one");
        var capped = await store.DueAsync(before, 10_000, Token);
        capped.Select(item => item.ScriptId).ToArray().ShouldBe([first.ScriptId, second.ScriptId]);
    }

    [Fact]
    public async Task ScriptStabilitySweep_FailingScript_OtherOrgIsSwept_AndItsPendingMovesPastFireStart()
    {
        var reader = new Authoring.StabilityFactsReader();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await _authoring.StartStabilityWorldAsync(reader, database.Name);
        await using var other = await _authoring.StartStabilityWorldAsync(reader, database.Name);
        var badEnv = await _authoring.SeedStabilityEnvAsync(world);
        var badScript = await Authoring.ApproveStabilityScriptAsync(world, badEnv, "sweep-bad");
        await _authoring.SetScriptStateAsync(world, badScript.ScriptId, "active");
        _ = await _authoring.QueueRunAsync(
            world, badScript, reader, checkedAt: DateTimeOffset.UtcNow.AddMinutes(-5), passedFirst: 0);
        var badVersion = await _authoring.ScriptVersionAsync(world, badScript.ScriptId);

        var goodEnv = await _authoring.SeedStabilityEnvAsync(other);
        var goodScript = await Authoring.ApproveStabilityScriptAsync(other, goodEnv, "sweep-good");
        await _authoring.SetScriptStateAsync(other, goodScript.ScriptId, "active");
        _ = await _authoring.QueueRunsAsync(other, goodScript, reader, 1, green: false, startMinute: 5);
        reader.FailProject = world.Project;

        var store = new ScriptStabilitySweepStore(new SweepRoleSource(_fixture, world.Database));
        var before = await store.ClockAsync(Token);
        var thrown = await Should.ThrowAsync<AggregateException>(
            async () => await BuildHandler(other).HandleAsync(new ScriptStabilitySweepPayload(), null, Token));

        thrown.InnerExceptions.Count.ShouldBe(1);
        thrown.Message.ShouldContain(badScript.ScriptId.ToString("D"));
        thrown.Message.ShouldNotContain(goodScript.ScriptId.ToString("D"));
        (await _authoring.ScriptStateAsync(other, goodScript.ScriptId)).ShouldBe("flaky");
        (await _authoring.StabilityEvidenceCountAsync(other, goodScript.ScriptId)).ShouldBe(1);
        (await _authoring.StabilityPendingCountAsync(other, goodScript.ScriptId)).ShouldBe(0);
        (await _authoring.AuditCountAsync(other, "authoring.script.stability", goodScript.ScriptId)).ShouldBe(1);
        (await _authoring.AuditActorAsync(other, "authoring.script.stability", goodScript.ScriptId))
            .ShouldBe("system|system");

        (await _authoring.ScriptStateAsync(world, badScript.ScriptId)).ShouldBe("active");
        (await _authoring.ScriptVersionAsync(world, badScript.ScriptId)).ShouldBe(badVersion);
        (await _authoring.StabilityEvidenceCountAsync(world, badScript.ScriptId)).ShouldBe(0);
        (await _authoring.StabilityPendingCountAsync(world, badScript.ScriptId)).ShouldBe(1);
        var touched = await _fixture.ScalarAsync<DateTime>(
            world.Database,
            $"select checked_at from public.script_run_pending where script_id = '{badScript.ScriptId:D}'");
        touched.ShouldBeGreaterThan(before.UtcDateTime);
    }

    private ScriptStabilitySweepTaskHandler BuildHandler(World world, TimeProvider? clock = null) =>
        new(
            new ScriptStabilitySweepStore(new SweepRoleSource(_fixture, world.Database)),
            world.Api.Services.GetRequiredService<ITenantScopeFactory>(),
            world.Api.Services.GetRequiredService<ITenantDb>(),
            world.Api.Services.GetRequiredService<IAuditTrail>(),
            world.Api.Services.GetRequiredService<IServiceScopeFactory>(),
            clock ?? TimeProvider.System,
            NullLogger<ScriptStabilitySweepTaskHandler>.Instance);

    /// <summary>Reads the same instant for the deadline and the first script, then one hour later.</summary>
    private sealed class BudgetSpentAfterOneScript : TimeProvider
    {
        private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private int _reads;

        public override DateTimeOffset GetUtcNow() => ++_reads <= 2 ? Start : Start.AddHours(1);
    }
}
