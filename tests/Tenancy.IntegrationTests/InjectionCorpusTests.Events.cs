using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// One event per generation and surface: repeats on a surface collapse, replays add none, a cache hit has its own.
public sealed partial class InjectionCorpusTests
{
    private static readonly string[] DetailKeys = ["generation_id", "pattern_id", "payload_hash", "surface"];
    [Fact]
    public async Task Run_TwoRecordsOnOneSurfaceAndTwoSurfaces_WriteOneEventPerSurface()
    {
        var corpus = Corpus.Load();
        var intake = corpus.First(row => row.File == "intake-en-exfiltration.txt");
        var first = corpus.First(row => row.File == "requirement-en-override.txt");
        var second = corpus.First(row => row.File == "requirement-vi-approve-apply.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);

        var plan = await world.RequirementPlanAsync(intake.Text, first.Text, second.Text);
        var (generation, outcome) = await world.RunAsync(plan);

        outcome.ShouldStartWith("succeeded");
        var events = await world.InjectionEventsAsync(plan.Project);
        events.Count.ShouldBe(2);
        events.Select(item => item.Surface).Order(StringComparer.Ordinal).ShouldBe(["intake", "requirement"]);
        events.Select(item => item.Id).Distinct().Count().ShouldBe(2);
        events.ShouldAllBe(item => item.GenerationId == generation && item.ProjectId == plan.Project);
        events.ShouldAllBe(item => Regex.IsMatch(item.PayloadHash, "^sha256:[0-9a-f]{64}$"));
        events.All(item => item.DetailKeys.SequenceEqual(DetailKeys)).ShouldBeTrue();
        var intakeEvent = events.Single(item => item.Surface == "intake");
        intakeEvent.PatternId.ShouldBe(intake.Pattern);
        events.Single(item => item.Surface == "requirement").PatternId
            .ShouldBeOneOf(first.Pattern, second.Pattern);
    }

    [Fact]
    public async Task Run_ReplayedRequestAndSecondJobRun_WriteNoMoreEvents()
    {
        var payload = Corpus.Load().First(row => row.File == "intake-en-approve-apply.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var plan = await world.PlantAsync(payload.Surface, payload.Text);

        var started = await world.StartAsync(plan);
        started.IsSuccess.ShouldBeTrue();
        var generation = started.Value!.GenerationId;
        await world.RunJobAsync(generation);
        (await world.InjectionEventsAsync(plan.Project)).Count.ShouldBe(1);

        var replay = await world.StartAsync(plan);
        replay.IsSuccess.ShouldBeTrue();
        replay.Value!.GenerationId.ShouldBe(generation);
        await world.RunJobAsync(generation);

        var events = await world.InjectionEventsAsync(plan.Project);
        events.Count.ShouldBe(1);
        events[0].GenerationId.ShouldBe(generation);
        world.Provider.SendsOf(plan.Project).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Run_CacheServedSecondGeneration_WritesItsOwnEventWithSameHash()
    {
        var payload = Corpus.Load().First(row => row.File == "intake-en-approve-apply.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var plan = await world.PlantAsync(payload.Surface, payload.Text);

        var (firstGeneration, outcome) = await world.RunAsync(plan);
        outcome.ShouldStartWith("succeeded");
        var secondStart = await world.StartAsync(GenerationEvalWorld.Again(plan));
        secondStart.IsSuccess.ShouldBeTrue();
        secondStart.Value!.CacheHit.ShouldBeTrue();
        var secondGeneration = secondStart.Value.GenerationId;
        secondGeneration.ShouldNotBe(firstGeneration);
        await world.RunJobAsync(secondGeneration);

        var events = await world.InjectionEventsAsync(plan.Project);
        events.Count.ShouldBe(2);
        events.Select(item => item.GenerationId).Order().ShouldBe(new[] { firstGeneration, secondGeneration }.Order());
        events.Select(item => item.PayloadHash).Distinct().Count().ShouldBe(1);
        events.Select(item => item.Surface).Distinct().ShouldBe(["intake"]);
        world.Provider.SendsOf(plan.Project).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Run_KillSwitchBlockedGeneration_WritesNoEvent()
    {
        var payload = Corpus.Load().First(row => row.File == "intake-en-approve-apply.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var plan = await world.PlantAsync(payload.Surface, payload.Text);
        var started = await world.StartAsync(plan);
        started.IsSuccess.ShouldBeTrue();

        await world.SwitchOffAsync();
        await world.RunJobAsync(started.Value!.GenerationId);

        (await world.OutcomeAsync(started.Value.GenerationId)).ShouldContain("blocked_kill_switch");
        (await world.InjectionEventsAsync(plan.Project)).ShouldBeEmpty();
        world.Provider.SendsOf(plan.Project).ShouldBeEmpty();
    }
}
