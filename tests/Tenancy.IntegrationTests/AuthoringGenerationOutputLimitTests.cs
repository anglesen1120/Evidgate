using System.Globalization;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Generation;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The output limit of each action against the largest answer it is meant to carry: ten Vietnamese items at the sizes
/// generation writes, their cases, and both rewritten and translated. The answer fits, one token less refuses it
/// whole, and the token hold of the call is computed from the same limit.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationOutputLimitTests(PostgresTenancyFixture database)
{
    private const int Targets = 10;
    private const int CasesPerItem = 2;
    private const int Steps = 8;

    private const string Vietnamese = "Kiểm tra hệ thống hiển thị đúng kết quả đã được lưu cho người dùng. ";
    private const string English = "The system shows the stored result to the signed in person as expected. ";

    private static readonly EvalSettings Settings = new(
        "Cover the main path.",
        new Dictionary<string, string>
        {
            ["critical"] = "payment",
            ["high"] = "account",
            ["medium"] = "screen",
            ["low"] = "colour",
        },
        "",
        "Each step names one action.");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record StoredStep(
        [property: System.Text.Json.Serialization.JsonPropertyName("no")] int No,
        [property: System.Text.Json.Serialization.JsonPropertyName("action")] string Action,
        [property: System.Text.Json.Serialization.JsonPropertyName("expected")] string Expected);

    private enum Shape
    {
        Checklist,
        TestCase,
        RebuildChecklist,
        RebuildTestCase,
        TranslateChecklist,
        TranslateTestCase,
    }

    [Fact]
    public async Task LargestAnswerFits_AndTheHoldUsesTheSameLimit()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var defaults = new GenerationOutputLimits();
        foreach (var shape in Enum.GetValues<Shape>())
        {
            var limit = LimitOf(defaults, shape);
            var tokens = GenerationEvalProvider.Tokens(Answer(shape, Guid.Empty));
            var held = new List<(long Held, long Expected)>();
            var scenario = await world.SeedAsync(Fixture(shape));
            await world.SeedTokenBudgetAsync(scenario.Project);
            world.Provider.OnSend = async (request, _) => held.Add((
                await world.HeldTokensAsync(scenario.Project),
                (((request.SystemPrompt?.Length ?? 0) + request.Payload.Length + (request.ResponseSchema?.Length ?? 0)) / 4) + 1 + limit));

            var run = await RunAsync(world, scenario, shape);

            TestContext.Current.TestOutputHelper?.WriteLine($"{shape}: {tokens} estimated tokens, limit {limit}");
            tokens.ShouldBeLessThanOrEqualTo(limit, shape.ToString());
            run.SchemaValid.ShouldBeTrue($"{shape}: {run.Outcome}");
            world.Provider.SendsOf(scenario.Project).ShouldHaveSingleItem().MaxOutputTokens.ShouldBe(limit, shape.ToString());
            var hold = held.ShouldHaveSingleItem();
            hold.Held.ShouldBe(hold.Expected, shape.ToString());
        }
    }

    [Fact]
    public async Task OneTokenOverTheLimit_IsARefusedAnswer()
    {
        await using var world = await GenerationEvalWorld.StartAsync(database, limits: limits =>
        {
            limits.Checklist = OneLess(Shape.Checklist);
            limits.TestCase = OneLess(Shape.TestCase);
            limits.RebuildChecklist = OneLess(Shape.RebuildChecklist);
            limits.RebuildTestCase = OneLess(Shape.RebuildTestCase);
            limits.TranslateChecklist = OneLess(Shape.TranslateChecklist);
            limits.TranslateTestCase = OneLess(Shape.TranslateTestCase);
        });
        foreach (var shape in Enum.GetValues<Shape>())
        {
            var scenario = await world.SeedAsync(Fixture(shape));

            var run = await RunAsync(world, scenario, shape);

            run.Outcome.ShouldBe("failed llm_schema_violation", shape.ToString());
        }
    }

    private static int OneLess(Shape shape) => GenerationEvalProvider.Tokens(Answer(shape, Guid.Empty)) - 1;

    private static int LimitOf(GenerationOutputLimits limits, Shape shape) => shape switch
    {
        Shape.Checklist => limits.Checklist,
        Shape.TestCase => limits.TestCase,
        Shape.RebuildChecklist => limits.RebuildChecklist,
        Shape.RebuildTestCase => limits.RebuildTestCase,
        Shape.TranslateChecklist => limits.TranslateChecklist,
        _ => limits.TranslateTestCase,
    };

    private static bool OfCases(Shape shape) => shape is Shape.TestCase or Shape.RebuildTestCase or Shape.TranslateTestCase;

    private static string Text(string sentence, int letter, int length) =>
        ((char)('A' + letter) + ". " + string.Concat(Enumerable.Repeat(sentence, (length / sentence.Length) + 1)))[..length]
        .TrimEnd();

    private static EvalFixture Fixture(Shape shape)
    {
        var generated = shape is Shape.Checklist;
        return new EvalFixture(
            "largest-" + shape,
            Synthetic: true,
            "vi",
            OfCases(shape) ? "test_case" : "checklist",
            Settings,
            new EvalExpect([], [], []),
            JsonSerializer.SerializeToElement(new { }),
            Requirement: generated ? "Người dùng xem lại đơn hàng." : null,
            Items: generated
                ? null
                : [.. Enumerable.Range(0, Targets).Select(index => new EvalItem(Text(Vietnamese, index, 200), Text(Vietnamese, index, 1800)))]);
    }

    private static StoredStep[] StepList(string sentence) =>
    [
        .. Enumerable.Range(1, Steps).Select(no => new StoredStep(no, Text(sentence, no, 100), Text(sentence, no, 100))),
    ];

    // The answer of each shape; the ids are all of one length, so the size does not depend on which they are.
    private static string Answer(Shape shape, Guid id, IReadOnlyList<Guid>? items = null)
    {
        string ItemId(int index) => (items?[index] ?? id).ToString("D", CultureInfo.InvariantCulture);
        var language = shape is Shape.TranslateChecklist or Shape.TranslateTestCase ? English : Vietnamese;
        if (!OfCases(shape))
        {
            return JsonSerializer.Serialize(
                new
                {
                    items = Enumerable.Range(0, Targets).Select(index => new
                    {
                        title = Text(language, index, 200),
                        description = Text(language, index, 1800),
                        requirement_refs = Array.Empty<string>(),
                    }),
                },
                Unescaped);
        }

        var perItem = shape is Shape.TestCase ? CasesPerItem : 1;
        return JsonSerializer.Serialize(
            new
            {
                cases = Enumerable.Range(0, Targets * perItem).Select(index => new
                {
                    checklist_item_id = ItemId(index / perItem),
                    title = Text(language, index % Targets, 100) + " " + (char)('a' + index),
                    steps = StepList(language),
                }),
            },
            Unescaped);
    }

    private static async Task<EvalRun> RunAsync(GenerationEvalWorld world, EvalScenario scenario, Shape shape)
    {
        world.Provider.Answer(scenario.Project, Answer(shape, Guid.Empty, scenario.Items.Count > 0 ? scenario.Items : null));
        var started = shape switch
        {
            Shape.Checklist or Shape.TestCase => await world.StartAsync(scenario),
            Shape.RebuildChecklist => await world.StartTargetedAsync(scenario, "rebuild", cases: null),
            Shape.TranslateChecklist => await world.StartTargetedAsync(scenario, "translate", cases: null),
            _ => await world.StartTargetedAsync(
                scenario,
                shape is Shape.RebuildTestCase ? "rebuild" : "translate",
                await world.SeedCasesAsync(scenario, SourceCases())),
        };
        started.IsSuccess.ShouldBeTrue($"{shape}: {started.Error?.Code}");
        Token.ThrowIfCancellationRequested();
        return await world.CompleteAsync(scenario, started.Value!.GenerationId);
    }

    private static List<(string Title, string Steps)> SourceCases() =>
    [
        .. Enumerable.Range(0, Targets).Select(index => (
            Text(Vietnamese, index, 100),
            JsonSerializer.Serialize(new { steps = StepList(Vietnamese) }, Unescaped))),
    ];

    // A model writes Vietnamese as letters, not as \u escapes.
    private static readonly JsonSerializerOptions Unescaped = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
