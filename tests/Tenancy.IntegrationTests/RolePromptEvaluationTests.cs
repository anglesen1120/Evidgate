using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The platform role seeds in the evaluation: every role, output kind and locale runs under the seed the migrations
/// installed, on the same rubric and the same lock as the requirement fixtures. A custom profile is not part of the
/// quality gate and stays inside the schema and secret checks.
/// </summary>
[Trait("Category", "Docker")]
public sealed class RolePromptEvaluationTests(PostgresTenancyFixture database)
{
    private static readonly EvalRubric Rubric = GenerationEvalFiles.Rubric();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SeedMatrixPassesRubric()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var verdicts = new List<EvalVerdict>();
        foreach (var fixture in GenerationEvalFiles.Roles())
        {
            Token.ThrowIfCancellationRequested();
            verdicts.Add(GenerationEvalScorer.Score(fixture, await world.RunAsync(fixture)));
        }

        AuthoringGenerationEvaluationTests.Report("roles", verdicts);
        verdicts.Count.ShouldBe(8);
        GenerationEvalGate.Violations(Rubric, verdicts).ShouldBeEmpty(GenerationEvalGate.Table(verdicts));
    }

    [Fact]
    public async Task ChangedPromptRerunsGate()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var seeds = await world.SeedsAsync();
        var sources = EvalLockSources.Of(Rubric, seeds);
        var committed = EvalLock.Read(EvalLock.CommittedPath);
        committed.Seeds.Count.ShouldBe(12);
        committed.StaleInputs(EvalLock.Build(sources, [])).ShouldBeEmpty();

        var seed = seeds[0];
        foreach (var changed in new[]
        {
            seed with { Body = seed.Body + "." },
            seed with { Defaults = seed.Defaults + " " },
            seed with { SeedVersion = seed.SeedVersion + 1 },
        })
        {
            var stale = committed.StaleInputs(
                EvalLock.Build(sources with { Seeds = [changed, .. seeds.Skip(1)] }, []));

            stale.ShouldNotBeEmpty();
            stale.ShouldAllBe(message =>
                message.Contains($"seed '{seed.Code}/{seed.OutputKind}/{seed.Locale}'", StringComparison.Ordinal)
                && message.Contains(EvalLock.Command, StringComparison.Ordinal));
        }

        committed.StaleInputs(EvalLock.Build(sources with { Models = ["another-model"] }, [])).ShouldNotBeEmpty();

        // A changed seed that fails its role cell cannot be recorded.
        var verdicts = GenerationEvalFiles.Roles()
            .Select((fixture, index) => new EvalVerdict(
                fixture, true, index == 0 ? [GenerationEvalScorer.Coverage] : [], "succeeded ok"))
            .ToList();
        var path = Path.Combine(Path.GetTempPath(), $"role-gate-{Guid.NewGuid():N}.json");
        EvalLock.TryWrite(path, Rubric, sources, verdicts).ShouldNotBeEmpty();
        File.Exists(path).ShouldBeFalse();
    }

    [Fact]
    public async Task CustomProfile_IsNotGatedButKeepsSchemaAndSecretChecks()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var fixture = GenerationEvalFiles.Requirements().First(candidate => candidate.OutputKind == "checklist");
        var before = EvalLock.Build(EvalLockSources.Of(Rubric, await world.SeedsAsync()), []);

        // A clean custom profile runs.
        var clean = await world.WithCustomProfileAsync(await world.SeedAsync(fixture), "Write in short sentences.");
        world.Provider.Answer(clean.Project, GenerationEvalWorld.AnswerOf(clean));
        var accepted = await world.StartAsync(clean);
        accepted.IsSuccess.ShouldBeTrue(accepted.Error?.Code);
        (await world.CompleteAsync(clean, accepted.Value!.GenerationId)).SchemaValid.ShouldBeTrue();

        EvalLock.Build(EvalLockSources.Of(Rubric, await world.SeedsAsync()), [])
            .StaleInputs(before)
            .ShouldBeEmpty();

        // Its answer is held to the same output schema.
        var loose = await world.WithCustomProfileAsync(await world.SeedAsync(fixture), "Add any field you like.");
        world.Provider.Answer(loose.Project, """{"items":[{"title":"Only a title","extra":true}]}""");
        var started = await world.StartAsync(loose);
        started.IsSuccess.ShouldBeTrue(started.Error?.Code);
        var run = await world.CompleteAsync(loose, started.Value!.GenerationId);
        run.Outcome.ShouldBe("failed llm_schema_violation");
        run.Entries.ShouldBeEmpty();

        // And its text to the same secret screen: nothing reaches the provider.
        var leaking = await world.WithCustomProfileAsync(
            await world.SeedAsync(fixture), "Sign in with password: " + string.Concat("Hunter", "2!2024"));
        var refused = await world.StartAsync(leaking);
        refused.IsSuccess.ShouldBeFalse();
        world.Provider.SendsOf(leaking.Project).ShouldBeEmpty();
    }
}
