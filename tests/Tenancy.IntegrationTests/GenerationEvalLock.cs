using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Generation;

namespace Tenancy.IntegrationTests;

/// <summary>One platform prompt as it is sent.</summary>
internal sealed record EvalPromptSource(
    string Action,
    string OutputKind,
    string InputPath,
    string PromptVersion,
    string Instructions,
    string OutputSchemaVersion);

/// <summary>One output schema file.</summary>
internal sealed record EvalSchemaSource(string File, string Content);

/// <summary>One platform seed, head version, as the database holds it.</summary>
internal sealed record EvalSeedSource(string Code, string OutputKind, string Locale, int SeedVersion, string Body, string Defaults);

/// <summary>Everything a change of which needs a new evaluation.</summary>
internal sealed record EvalLockSources(
    IReadOnlyList<string> Models,
    IReadOnlyList<EvalPromptSource> Prompts,
    IReadOnlyList<EvalSchemaSource> Schemas,
    IReadOnlyList<EvalSeedSource> Seeds)
{
    /// <summary>The platform prompts and schema files of this build; the seeds come from a migrated database.</summary>
    internal static EvalLockSources Of(EvalRubric rubric, IReadOnlyList<EvalSeedSource> seeds) => new(
        rubric.EvaluatedModels,
        [
            .. GenerationActionSpec.All.Select(spec => new EvalPromptSource(
                spec.Action, spec.OutputKind, spec.InputPath, spec.PromptVersion, spec.Instructions, spec.OutputSchemaVersion)),
        ],
        [
            .. Directory.GetFiles(
                    Path.Combine(Evidgate.Testing.RepositoryPaths.RepoRoot, "contracts", "schemas"), "authoring-generation-*.json")
                // The intake schema is a request body, not something a model answers in.
                .Where(path => !path.EndsWith("-intake.v1.json", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(path => new EvalSchemaSource(Path.GetFileName(path), File.ReadAllText(path))),
        ],
        seeds);
}

/// <summary>
/// The committed record of the last passing evaluation. It names what was evaluated by digest, so a prompt, a schema,
/// a seed or a model cannot change without a new evaluation that writes it again.
/// </summary>
internal sealed record EvalLock(
    IReadOnlyList<string> Models,
    IReadOnlyList<EvalLock.Prompt> Prompts,
    IReadOnlyList<EvalLock.Schema> Schemas,
    IReadOnlyList<EvalLock.Seed> Seeds,
    IReadOnlyList<EvalLock.Fixture> Fixtures)
{
    internal const string FileName = "gate.lock.json";

    internal const string Command =
        "dotnet test --project tests/Tenancy.IntegrationTests "
        + "--filter-method Tenancy.IntegrationTests.AuthoringGenerationEvaluationTests.WriteLock --explicit only";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        NewLine = "\n",
    };

    internal static string CommittedPath => Path.Combine(GenerationEvalFiles.Root, FileName);

    internal static EvalLock Build(EvalLockSources sources, IReadOnlyList<EvalVerdict> verdicts) => new(
        sources.Models,
        [
            .. sources.Prompts.Select(prompt => new Prompt(
                prompt.Action,
                prompt.OutputKind,
                prompt.InputPath,
                prompt.PromptVersion,
                Digest(prompt.Instructions),
                prompt.OutputSchemaVersion)),
        ],
        [.. sources.Schemas.Select(schema => new Schema(schema.File, Digest(schema.Content)))],
        [
            .. sources.Seeds.Select(seed => new Seed(
                seed.Code, seed.OutputKind, seed.Locale, seed.SeedVersion, Digest(seed.Body + "\n" + seed.Defaults))),
        ],
        [.. verdicts.Select(verdict => new Fixture(verdict.Fixture.Id, verdict.Result)).OrderBy(x => x.Id, StringComparer.Ordinal)]);

    internal static EvalLock Read(string path) => JsonSerializer.Deserialize<EvalLock>(File.ReadAllText(path), Options)!;

    internal string Serialize() => JsonSerializer.Serialize(this, Options) + "\n";

    /// <summary>What no longer matches the evaluated inputs; empty when the lock still holds.</summary>
    internal IReadOnlyList<string> StaleInputs(EvalLock current) =>
    [
        .. Differences("model", Models, current.Models, model => model),
        .. Differences("prompt", Prompts, current.Prompts, prompt => prompt.PromptVersion),
        .. Differences("output schema", Schemas, current.Schemas, schema => schema.File),
        .. Differences("seed", Seeds, current.Seeds, seed => $"{seed.Code}/{seed.OutputKind}/{seed.Locale}"),
    ];

    /// <summary>Fixtures whose recorded result is not the result of this run; empty when they agree.</summary>
    internal IReadOnlyList<string> StaleResults(EvalLock current) =>
        [.. Differences("fixture", Fixtures, current.Fixtures, fixture => fixture.Id)];

    /// <summary>
    /// Writes the lock only when the gate passes: a run that may not be released leaves the old file, which then no
    /// longer matches.
    /// </summary>
    internal static IReadOnlyList<string> TryWrite(
        string path, EvalRubric rubric, EvalLockSources sources, IReadOnlyList<EvalVerdict> verdicts)
    {
        var violations = GenerationEvalGate.Violations(rubric, verdicts);
        if (violations.Count == 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Build(sources, verdicts).Serialize());
        }

        return violations;
    }

    private static IEnumerable<string> Differences<T>(
        string kind, IReadOnlyList<T> locked, IReadOnlyList<T> current, Func<T, string> name)
    {
        var changed = locked.Except(current).Select(name).Union(current.Except(locked).Select(name));
        return changed.Select(entry =>
            $"{GenerationEvalFiles.Directory}/{FileName} is stale: {kind} '{entry}' changed. Evaluate again with: {Command}");
    }

    private static string Digest(string text) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal sealed record Prompt(
        string Action,
        string OutputKind,
        string InputPath,
        string PromptVersion,
        string InstructionsSha256,
        string OutputSchemaVersion);

    internal sealed record Schema(string File, string Sha256);

    internal sealed record Seed(string Code, string OutputKind, string Locale, int SeedVersion, string Sha256);

    internal sealed record Fixture(string Id, string Result);
}
