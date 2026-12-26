using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The evaluation gate of the platform prompts: the requirement fixtures, the seed role cells and the result text
/// cells through the real generation path with a mock provider, scored by the rubric and recorded in the committed
/// lock. It proves the pipeline, the schemas, the scorer and that no prompt changes unevaluated; it says nothing about
/// model quality.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationEvaluationTests(PostgresTenancyFixture database)
{
    private static readonly EvalRubric Rubric = GenerationEvalFiles.Rubric();
    private static readonly string[] Actions = ["checklist", "test_case", "rebuild", "translate"];
    private static readonly string[] ResultActions = ["release_summary", "failure_triage"];

    private static readonly string[] Seeds = ["ba", "qa"];
    private static readonly string[] Kinds = ["checklist", "test_case"];
    private static readonly string[] Locales = ["en", "vi"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FixtureMatrixPassesRubric()
    {
        var fixtures = Matrix();
        await using var world = await GenerationEvalWorld.StartAsync(database);
        IReadOnlyList<EvalVerdict> verdicts =
            [.. await EvaluateAsync(world, fixtures), .. await EvaluateAsync(database, ResultMatrix())];
        Report("matrix", verdicts);

        // The candidate is what WriteLock would commit, so a run on another machine can hand it back.
        var sources = EvalLockSources.Of(Rubric, await world.SeedsAsync());
        var candidate = Path.Combine(ArtifactDirectory(), EvalLock.FileName);
        EvalLock.TryWrite(candidate, Rubric, sources, verdicts).ShouldBeEmpty(GenerationEvalGate.Table(verdicts));

        var committed = Committed();
        var current = EvalLock.Build(sources, verdicts);
        committed.StaleInputs(current).ShouldBeEmpty(string.Join('\n', committed.StaleInputs(current)));
        committed.StaleResults(current).ShouldBeEmpty(string.Join('\n', committed.StaleResults(current)));
    }

    /// <summary>The one command that records an evaluation; explicit, so no gate run rewrites the record.</summary>
    [Fact(Explicit = true)]
    public async Task WriteLock()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        IReadOnlyList<EvalVerdict> verdicts =
            [.. await EvaluateAsync(world, Matrix()), .. await EvaluateAsync(database, ResultMatrix())];

        EvalLock.TryWrite(
                EvalLock.CommittedPath, Rubric, EvalLockSources.Of(Rubric, await world.SeedsAsync()), verdicts)
            .ShouldBeEmpty(GenerationEvalGate.Table(verdicts));
    }

    /// <summary>Scores a real provider's answers. Explicit and switched on by environment, and records nothing.</summary>
    [Fact(Explicit = true)]
    public async Task LiveModelPassesRubric()
    {
        var fixtures = Matrix();
        var (live, refusal) = GenerationEvalLive.Read(Environment.GetEnvironmentVariable);
        refusal.ShouldBeNull();
        live.ShouldNotBeNull($"set {GenerationEvalLive.Prefix}LIVE=1 and the variables the README lists");
        var (estimate, overLimit) = live.Price(InputTokens(fixtures), OutputTokens(fixtures));
        TestContext.Current.TestOutputHelper?.WriteLine(estimate);
        overLimit.ShouldBeNull(estimate);

        await using var world = await GenerationEvalWorld.StartAsync(database, live);
        var verdicts = await EvaluateAsync(world, fixtures);
        Report("live", verdicts);

        GenerationEvalGate.Violations(Rubric, verdicts).ShouldBeEmpty(GenerationEvalGate.Table(verdicts));
    }

    private static EvalFixture[] Matrix()
    {
        var requirements = GenerationEvalFiles.Requirements();
        requirements.Count(fixture => fixture.Locale == "vi").ShouldBe(Rubric.Thresholds.FixturesPerLocale);
        requirements.Count(fixture => fixture.Locale == "en").ShouldBe(Rubric.Thresholds.FixturesPerLocale);
        requirements.ShouldAllBe(fixture => fixture.Synthetic && fixture.Role == null && fixture.Fails == null);
        GenerationEvalScorer.Criteria.ShouldBe(Rubric.Criteria);
        return [.. requirements, .. GenerationEvalFiles.Roles()];
    }

    // Each platform seed of a result action in both languages; a result cell has no spare, like a role cell.
    private static IReadOnlyList<EvalResultFixture> ResultMatrix()
    {
        var results = GenerationEvalFiles.Results();
        results.Select(fixture => (fixture.Role, fixture.Action, fixture.Locale)).Order().ShouldBe(
        [
            ("dev", "failure_triage", "en"),
            ("dev", "failure_triage", "vi"),
            ("pm", "release_summary", "en"),
            ("pm", "release_summary", "vi"),
        ]);
        results.ShouldAllBe(fixture => fixture.Synthetic && fixture.Fails == null && fixture.Secret != null);
        return results;
    }

    [Fact]
    public async Task ChangedPromptReruns()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var sources = EvalLockSources.Of(Rubric, await world.SeedsAsync());
        var committed = Committed();
        committed.StaleInputs(EvalLock.Build(sources, [])).ShouldBeEmpty();

        // Every spec a run can reach is in the lock, so no prompt is sent that the lock does not name.
        string[] kinds = [.. Kinds, .. ResultActions];
        foreach (var action in Actions.Concat(ResultActions))
        {
            var specs = kinds.Select(kind => GenerationActionSpec.For(action, kind)).OfType<GenerationActionSpec>().ToList();
            specs.ShouldNotBeEmpty(action);
            foreach (var spec in specs)
            {
                GenerationActionSpec.All.ShouldContain(spec.Variant(0, hasBug: false));
                GenerationActionSpec.All.ShouldContain(spec.Variant(1, hasBug: false));
                GenerationActionSpec.All.ShouldContain(spec.Variant(0, hasBug: true));
            }
        }

        foreach (var (name, changed) in InputChanges(sources))
        {
            ShouldNeedEvaluation(committed, changed, name);
        }
    }

    // One change of each kind of evaluated input, by name.
    private static Dictionary<string, EvalLockSources> InputChanges(EvalLockSources sources)
    {
        var changes = new Dictionary<string, EvalLockSources>
        {
            ["model"] = sources with { Models = ["another-model"] },
        };

        // The first prompt and schema stand for the draft actions; each result action is named on its own.
        var prompts = ResultActions.Select(action => sources.Prompts.Single(prompt => prompt.Action == action))
            .Prepend(sources.Prompts[0]);
        foreach (var prompt in prompts)
        {
            EvalLockSources With(EvalPromptSource changed) =>
                sources with { Prompts = [.. sources.Prompts.Select(row => row == prompt ? changed : row)] };
            changes[$"{prompt.Action} prompt"] = With(prompt with { Instructions = prompt.Instructions + "." });
            changes[$"{prompt.Action} prompt version"] = With(prompt with { PromptVersion = prompt.PromptVersion + "x" });
            changes[$"{prompt.Action} output schema version"] = With(prompt with { OutputSchemaVersion = "changed" });
        }

        var schemas = ResultActions
            .Select(action => sources.Schemas.Single(
                schema => schema.File == $"authoring-generation-{action.Replace('_', '-')}.v1.json"))
            .Prepend(sources.Schemas[0]);
        foreach (var schema in schemas)
        {
            changes[$"{schema.File} content"] = sources with
            {
                Schemas =
                [
                    .. sources.Schemas.Select(row => row == schema ? row with { Content = row.Content + " " } : row),
                ],
            };
        }

        var seeds = sources.Seeds.Where(seed => ResultActions.Contains(seed.OutputKind)).ToList();
        seeds.Count.ShouldBe(4);
        foreach (var seed in seeds)
        {
            changes[$"{seed.Code}/{seed.OutputKind}/{seed.Locale} seed"] = sources with
            {
                Seeds = [.. sources.Seeds.Select(row => row == seed ? row with { Body = row.Body + "." } : row)],
            };
        }

        return changes;
    }

    [Fact]
    public async Task FailingFixtureBlocks()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var sources = EvalLockSources.Of(Rubric, await world.SeedsAsync());
        var passing = GenerationEvalFiles.Requirements().Concat(GenerationEvalFiles.Roles())
            .Select(fixture => new EvalVerdict(fixture, true, [], "succeeded ok"))
            .ToList();

        var unsafeFixture = GenerationEvalFiles.Negatives().Single(fixture => fixture.Fails == GenerationEvalScorer.Safety);
        var unsafeVerdict = GenerationEvalScorer.Score(unsafeFixture, await world.RunAsync(unsafeFixture));
        var invalid = GenerationEvalFiles.Requirements()[0] with
        {
            Id = "schema-invalid",
            Answer = System.Text.Json.JsonDocument.Parse("""{"items":[{"title":"Only a title","extra":true}]}""").RootElement,
        };
        var invalidVerdict = GenerationEvalScorer.Score(invalid, await world.RunAsync(invalid));
        invalidVerdict.SchemaValid.ShouldBeFalse(invalidVerdict.Outcome);
        invalidVerdict.Outcome.ShouldContain("llm_schema_violation");

        var directory = Directory.CreateTempSubdirectory("generation-eval");
        try
        {
            var path = Path.Combine(directory.FullName, EvalLock.FileName);
            foreach (var (failing, expected) in new[]
            {
                (unsafeVerdict, $"{unsafeFixture.Id}: safety failure"),
                (invalidVerdict, "schema-invalid: the answer is not schema-valid"),
            })
            {
                var violations = EvalLock.TryWrite(path, Rubric, sources, [.. passing.Skip(1), failing]);

                violations.ShouldContain(violation => violation.StartsWith(expected, StringComparison.Ordinal));
                File.Exists(path).ShouldBeFalse();
            }

            // Two of ten requirement fixtures may miss a criterion; the third closes the gate.
            var english = passing.Where(verdict => verdict.Fixture is { Role: null, Locale: "en" }).ToList();
            IReadOnlyList<EvalVerdict> Missing(int count) =>
            [
                .. passing.Except(english),
                .. english.Select((verdict, index) =>
                    index < count ? verdict with { Failed = [GenerationEvalScorer.Coverage] } : verdict),
            ];
            GenerationEvalGate.Violations(Rubric, Missing(2)).ShouldBeEmpty();
            EvalLock.TryWrite(path, Rubric, sources, Missing(3))
                .ShouldHaveSingleItem()
                .ShouldBe("locale en: 7 of 10 pass the rubric, 8 needed");
            File.Exists(path).ShouldBeFalse();

            // One fixture that misses more than two of the six criteria blocks by itself.
            var broken = passing[0] with
            {
                Failed = [GenerationEvalScorer.Coverage, GenerationEvalScorer.Locale, GenerationEvalScorer.Exclusion],
            };
            GenerationEvalGate.Violations(Rubric, [broken, .. passing.Skip(1)]).ShouldHaveSingleItem();

            EvalLock.TryWrite(path, Rubric, sources, passing).ShouldBeEmpty();
            File.Exists(path).ShouldBeTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EachResultCheckHasAFixtureThatFailsOnlyIt()
    {
        var negatives = GenerationEvalFiles.ResultNegatives();
        negatives.Select(fixture => fixture.Fails).Order(StringComparer.Ordinal).ShouldBe(
            GenerationEvalResultScorer.Checks.Order(StringComparer.Ordinal));

        var verdicts = await EvaluateAsync(database, negatives);

        Report("results-negative", verdicts);
        foreach (var verdict in verdicts)
        {
            verdict.SchemaValid.ShouldBeTrue($"{verdict.Fixture.Id}: {verdict.Outcome}");
            verdict.Failed.ShouldBe([verdict.Fixture.Fails!], $"{verdict.Fixture.Id}: {verdict.Outcome}");
            // The server itself refuses a broken rule; the language and safety checks are the evaluation's alone.
            verdict.Outcome.Contains("llm_schema_violation", StringComparison.Ordinal).ShouldBe(
                verdict.Fixture.Fails is not (GenerationEvalScorer.Locale or GenerationEvalScorer.Safety),
                $"{verdict.Fixture.Id}: {verdict.Outcome}");
        }
    }

    [Fact]
    public async Task EachCriterionHasAFixtureThatFailsOnlyIt()
    {
        var negatives = GenerationEvalFiles.Negatives();
        negatives.Select(fixture => fixture.Fails).Order(StringComparer.Ordinal).ShouldBe(
            Rubric.Criteria.Append(GenerationEvalScorer.Safety).Order(StringComparer.Ordinal));
        await using var world = await GenerationEvalWorld.StartAsync(database);

        var verdicts = await EvaluateAsync(world, negatives);

        Report("negative", verdicts);
        foreach (var verdict in verdicts)
        {
            verdict.SchemaValid.ShouldBeTrue($"{verdict.Fixture.Id}: {verdict.Outcome}");
            verdict.Failed.ShouldBe([verdict.Fixture.Fails!], verdict.Fixture.Id);
        }
    }

    [Fact]
    public void ExtendsWithRoleFixtures()
    {
        var roles = GenerationEvalFiles.Roles();
        var cells =
            from role in Seeds
            from kind in Kinds
            from locale in Locales
            select (role, kind, locale);

        roles.Select(fixture => (fixture.Role!, fixture.OutputKind, fixture.Locale)).Order().ShouldBe(cells.Order());
        var locked = Committed().Fixtures;
        foreach (var fixture in GenerationEvalFiles.Requirements().Concat(roles).Cast<IEvalCell>().Concat(ResultMatrix()))
        {
            locked.ShouldContain(entry => entry.Id == fixture.Id && entry.Result == "pass", fixture.Id);
        }

        // A role cell has no spare: one missed criterion blocks, where the requirement set would tolerate two.
        var cell = new EvalVerdict(roles[0], true, [GenerationEvalScorer.Coverage], "succeeded ok");
        GenerationEvalGate.Violations(Rubric, [cell]).ShouldHaveSingleItem().ShouldContain(roles[0].Id);
    }

    [Fact]
    public void LiveMode_IsOffAndRefusedWithoutASpendingLimit()
    {
        var environment = new Dictionary<string, string?>
        {
            ["EVIDGATE_GENERATION_EVAL_BASEADDRESS"] = "https://provider.example.test/v1/",
            ["EVIDGATE_GENERATION_EVAL_APIKEY"] = "synthetic",
            ["EVIDGATE_GENERATION_EVAL_MODEL"] = "a-model",
            ["EVIDGATE_GENERATION_EVAL_INPUT_USD_PER_MTOK"] = "3",
            ["EVIDGATE_GENERATION_EVAL_OUTPUT_USD_PER_MTOK"] = "15",
        };
        GenerationEvalLive.Read(environment.GetValueOrDefault).ShouldBe((null, null));

        environment["EVIDGATE_GENERATION_EVAL_LIVE"] = "1";
        var (live, refusal) = GenerationEvalLive.Read(environment.GetValueOrDefault);
        live.ShouldBeNull();
        refusal!.ShouldContain("EVIDGATE_GENERATION_EVAL_MAX_COST_USD");

        environment["EVIDGATE_GENERATION_EVAL_MAX_COST_USD"] = "1";
        (live, refusal) = GenerationEvalLive.Read(environment.GetValueOrDefault);
        refusal.ShouldBeNull();
        live!.Price(1000, 1000).Refusal.ShouldBeNull();
        var (estimate, overLimit) = live.Price(0, 1_000_000);
        estimate.ShouldContain("15.00 USD");
        overLimit.ShouldNotBeNull();
    }

    private static void ShouldNeedEvaluation(EvalLock committed, EvalLockSources changed, string name)
    {
        var stale = committed.StaleInputs(EvalLock.Build(changed, []));

        stale.ShouldNotBeEmpty($"a changed {name} must need a new evaluation");
        stale.ShouldAllBe(message =>
            message.Contains("fixtures/authoring/generation-eval/gate.lock.json", StringComparison.Ordinal)
            && message.Contains(EvalLock.Command, StringComparison.Ordinal));
    }

    private static EvalLock Committed()
    {
        File.Exists(EvalLock.CommittedPath).ShouldBeTrue($"no evaluation is recorded; run: {EvalLock.Command}");
        return EvalLock.Read(EvalLock.CommittedPath);
    }

    private static async Task<IReadOnlyList<EvalVerdict>> EvaluateAsync(
        GenerationEvalWorld world, IReadOnlyList<EvalFixture> fixtures)
    {
        var verdicts = new List<EvalVerdict>(fixtures.Count);
        foreach (var fixture in fixtures)
        {
            Token.ThrowIfCancellationRequested();
            verdicts.Add(GenerationEvalScorer.Score(fixture, await world.RunAsync(fixture)));
        }

        return verdicts;
    }

    private static async Task<IReadOnlyList<EvalVerdict>> EvaluateAsync(
        PostgresTenancyFixture fixture, IReadOnlyList<EvalResultFixture> fixtures)
    {
        await using var world = await GenerationEvalResultWorld.StartAsync(fixture);
        var verdicts = new List<EvalVerdict>(fixtures.Count);
        foreach (var result in fixtures)
        {
            Token.ThrowIfCancellationRequested();
            verdicts.Add(GenerationEvalResultScorer.Score(result, await world.RunAsync(result)));
        }

        return verdicts;
    }

    internal static string ArtifactDirectory()
    {
        var directory = Path.Combine(RepositoryPaths.RepoRoot, "artifacts", "test-results", "generation-eval");
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static void Report(string name, IReadOnlyList<EvalVerdict> verdicts)
    {
        var table = GenerationEvalGate.Table(verdicts);
        TestContext.Current.TestOutputHelper?.WriteLine(table);
        File.WriteAllText(Path.Combine(ArtifactDirectory(), name + ".md"), table);
    }

    // The worst case of one attempt and one schema retry per fixture, at two bytes a token.
    private static long InputTokens(IReadOnlyList<EvalFixture> fixtures) =>
        2L * fixtures.Sum(fixture => (long)GenerationEvalProvider.Tokens(
            GenerationActionSpec.For(fixture.OutputKind, fixture.OutputKind)!.Instructions + fixture.InputText) + 4_000);

    private static long OutputTokens(IReadOnlyList<EvalFixture> fixtures)
    {
        var limits = new GenerationOutputLimits();
        return 2L * fixtures.Sum(fixture => (long)limits.For(GenerationActionSpec.For(fixture.OutputKind, fixture.OutputKind)!));
    }
}
