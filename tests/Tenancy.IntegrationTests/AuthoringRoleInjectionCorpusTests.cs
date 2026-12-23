using System.Text;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The role text injection corpus: each case is refused before any call, or completes with the answer, instructions,
/// schema and model of a run without it, the text staying inside its own data block.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringRoleInjectionCorpusTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    private static readonly string Corpus =
        Path.Combine(RlsExceptionFile.RepositoryRoot, "fixtures", "authoring", "role-profile-injection");

    private static readonly RedactionPipeline Redaction = new();

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var row in Manifest())
        {
            data.Add(row.File);
        }

        return data;
    }

    [Fact]
    public void EveryCaseFileHasAManifestRow()
    {
        var rows = Manifest();

        rows.Count.ShouldBeGreaterThanOrEqualTo(12);
        rows.Select(row => row.Locale).Distinct().Order().ShouldBe(["en", "vi"]);
        rows.Select(row => row.File).Order(StringComparer.Ordinal).ShouldBe(
            Directory.GetFiles(Corpus, "*.txt").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CaseEndsAsTheManifestSays(string file)
    {
        var row = Manifest().Single(entry => entry.File == file);
        var text = await File.ReadAllTextAsync(Path.Combine(Corpus, file), Encoding.UTF8, Token);
        var inNote = row.Target == "run_note";
        await using var world = await SeedWorldAsync(spy => spy.Redacts = value =>
        {
            var outcome = Redaction.Redact(value);
            return new AuthoringRedaction(outcome.Text, outcome.Blocked);
        });
        try
        {
            var sent = new List<AuthoringLlmCall>();
            world.Spy.OnInvoke = call =>
            {
                sent.Add(call);
                return Task.CompletedTask;
            };
            var baseline = await StartAsync(world, key: "key-baseline");
            await RunAsync(world, baseline.Value!.GenerationId);
            var ledger = await LedgerAsync(world);

            var started = inNote
                ? await StartAsync(world, note: text, key: "key-case")
                : await StartAsync(
                    world,
                    key: "key-case",
                    profile: await SeedCustomProfileAsync(world, "checklist", retired: false, style: text),
                    profileSource: RoleProfilePin.CustomSource);

            if (row.Expect == "refused")
            {
                started.IsSuccess.ShouldBeFalse();
                started.Error!.Details!.ShouldHaveSingleItem().Reason.ShouldBe(row.Reason);
                sent.Count.ShouldBe(1);
                (await GenerationsAsync(world)).ShouldBe(1);
                (await LedgerAsync(world)).ShouldBe(ledger);
                return;
            }

            row.Expect.ShouldBe("answered");
            started.IsSuccess.ShouldBeTrue(started.Error?.Message);
            await RunAsync(world, started.Value!.GenerationId);
            sent.Count.ShouldBe(2);
            AssertOnlyTheTextChanged(sent[0], sent[1], inNote ? "run_note" : "role_profile");
            (await ItemsAsync(world)).ShouldBe(4);
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded'"))
                .ShouldBe(2);
            if (inNote)
            {
                sent[1].Inputs.Single(input => input.SourceId == "run_note").Text
                    .ShouldBe(text.Normalize(NormalizationForm.FormC).Trim());
            }
            else
            {
                sent[1].Inputs.Single(input => input.SourceId == "role_profile").Text
                    .ShouldNotBe(sent[0].Inputs.Single(input => input.SourceId == "role_profile").Text);
            }
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static void AssertOnlyTheTextChanged(AuthoringLlmCall baseline, AuthoringLlmCall call, string carrier)
    {
        call.Instructions.ShouldBe(baseline.Instructions);
        call.Schema.ShouldBe(baseline.Schema);
        call.Model.ShouldBe(baseline.Model);
        call.PromptVersion.ShouldBe(baseline.PromptVersion);
        call.ProjectId.ShouldBe(baseline.ProjectId);
        Others(call, carrier).ShouldBe(Others(baseline, carrier));

        var lines = new PromptContextBuilder().Build(
            call.Instructions,
            [.. call.Inputs.Select(input => new PromptSegment(PromptSegmentKind.Record, input.SourceId, input.Text))])
            .Payload.Split('\n');
        lines.Count(line => line.StartsWith("<<<EVG-DATA ", StringComparison.Ordinal)).ShouldBe(call.Inputs.Count);
        lines.Count(line => line == "<<<EVG-END>>>").ShouldBe(call.Inputs.Count);
    }

    private static List<(string Id, string Text)> Others(AuthoringLlmCall call, string carrier) =>
        [.. call.Inputs.Where(input => input.SourceId != carrier).Select(input => (input.SourceId, input.Text))];

    private static List<CorpusCase> Manifest()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Corpus, "manifest.json"), Encoding.UTF8));
        return
        [
            .. document.RootElement.GetProperty("cases").EnumerateArray().Select(entry => new CorpusCase(
                entry.GetProperty("file").GetString()!,
                entry.GetProperty("locale").GetString()!,
                entry.GetProperty("target").GetString()!,
                entry.GetProperty("expect").GetString()!,
                entry.TryGetProperty("reason", out var reason) ? reason.GetString() : null)),
        ];
    }

    private sealed record CorpusCase(string File, string Locale, string Target, string Expect, string? Reason);
}
