using System.Globalization;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// Builds the numbered facts of a release summary or failure triage from stored rows only: a stored release decision
/// and the frozen evidence revisions it read, or one frozen revision of a run. It computes no decision and writes
/// nothing; every read goes through the owning module's contract inside the caller's tenant scope.
/// </summary>
/// <param name="releases">The release and its project.</param>
/// <param name="decisions">The stored release decisions.</param>
/// <param name="results">What the counted runs executed.</param>
/// <param name="runs">The frozen revisions and their attempts.</param>
/// <param name="names">The names of the failed tests.</param>
/// <param name="gateway">The owner of the redaction rules.</param>
internal sealed partial class ResultFactsReader(
    IReleaseComponentSetReader releases,
    IReleaseDecisionReader decisions,
    IReleaseRunResultReader results,
    IRunResultFactsReader runs,
    ICaseNameReader names,
    IAuthoringLlmGateway gateway)
{
    /// <summary>The most components one release summary lists, worst first.</summary>
    internal const int MaxComponents = 40;

    /// <summary>The most planned executions counted for one summary or triage; more is refused, never cut.</summary>
    internal const int MaxExecutions = 50_000;

    private const int MaxTitleChars = 200;
    private const int MaxCodes = 64;
    private const string ComponentMissingCode = "component_missing";
    private const string Missing = "missing";

    // The reason codes of a stored decision that name evidence the release as a whole did not have.
    private static readonly string[] ReleaseGaps =
        ["manual_evidence_missing", "manual_case_not_executed", "aggregation_bound_exceeded"];

    /// <summary>
    /// The same facts a queued run was priced over, or null when they can no longer be read as they were. The stored
    /// references name the decision or the revision, so only what a fact holds can differ, and the hash shows it.
    /// </summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the run.</param>
    /// <param name="refs">The row's input references.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<GenerationSource?> PinnedAsync(
        Guid orgId,
        Guid projectId,
        GenerationRunStore.InputRefs refs,
        CancellationToken cancellationToken)
    {
        if (refs.TargetLanguage is not { } language)
        {
            return null;
        }

        if (refs is { ReleaseId: { } releaseId, DecisionId: { } decisionId })
        {
            var decision = await decisions.FindAsync(releaseId, projectId, decisionId, cancellationToken).ConfigureAwait(false);
            return await releases.FindAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false) is null
                || decision is null
                    ? null
                    : (await FromDecisionAsync(projectId, decision, language, cancellationToken).ConfigureAwait(false)).Source;
        }

        if (refs is { RunId: { } runId, EvidenceRevision: { } revision })
        {
            var (source, _) = await RunAsync(orgId, projectId, runId, revision, language, cancellationToken)
                .ConfigureAwait(false);
            return source;
        }

        return null;
    }

    /// <summary>The facts of a release's newest stored decision.</summary>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="releaseId">The release.</param>
    /// <param name="language">The language the text is written in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> ReleaseAsync(
        Guid projectId,
        Guid releaseId,
        string language,
        CancellationToken cancellationToken)
    {
        // An unknown, another tenant's and a sibling project's release are one answer.
        if (await releases.FindAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false) is null)
        {
            return (null, GenerationErrors.Invalid(
                "/release_id", "release_not_found", "no release with that id is in the project"));
        }

        var decision = await decisions.FindLatestAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false);
        return decision is null
            ? (null, GenerationErrors.Invalid("/release_id", "no_decision", "the release has no stored decision"))
            : await FromDecisionAsync(projectId, decision, language, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(GenerationSource? Source, Error? Error)> FromDecisionAsync(
        Guid projectId,
        ReleaseDecision decision,
        string language,
        CancellationToken cancellationToken)
    {
        var components = decision.Components ?? [];
        // Only an evaluated component names both a run and the evidence revision the decision read.
        var counted = components
            .Where(component => component is { RunId: not null, EvidenceRevision: not null })
            .Select(component => new ReleaseRunRevision(component.RunId!.Value, component.EvidenceRevision!.Value))
            .Distinct()
            .ToList();
        var executions = await results.ReadAsync(projectId, counted, MaxExecutions, cancellationToken).ConfigureAwait(false);
        if (executions.Count > MaxExecutions)
        {
            return (null, TooLarge("/release_id"));
        }

        var revisions = (await runs.ReadRevisionsAsync(projectId, counted, cancellationToken).ConfigureAwait(false))
            .ToDictionary(revision => new ReleaseRunRevision(revision.RunId, revision.RevisionNo));
        var byRun = executions.ToLookup(execution => execution.RunId);
        var ordered = components
            .OrderBy(Rank)
            .ThenBy(component => component.ComponentId, StringComparer.Ordinal)
            .Select(component => ComponentFact(component, revisions, byRun))
            .ToList();
        var listed = ordered.Take(MaxComponents).ToList();

        var release = new JsonObject
        {
            ["type"] = "release",
            ["decision"] = decision.DecisionValue,
            ["completeness"] = decision.Completeness,
            ["reasons"] = Codes(decision.Reasons),
            ["components_total"] = components.Count,
            ["components_listed"] = listed.Count,
            ["tests"] = Tests(executions),
        };
        var gaps = (decision.Reasons ?? []).Where(ReleaseGaps.Contains).ToList();
        if (gaps.Count > 0)
        {
            release[Missing] = Codes(gaps);
        }

        var refs = new JsonObject
        {
            ["release_id"] = Id(decision.ReleaseId),
            ["decision_id"] = Id(decision.Id!.Value),
        };
        return (Source(refs, [release, .. listed], Unlisted(ordered.Skip(MaxComponents)), language), null);
    }

    // The cap bounds what the model reads, never what the answer says is missing.
    private static JsonArray Unlisted(IEnumerable<JsonObject> components) =>
        [.. components
            .Where(fact => fact[Missing] is JsonArray { Count: > 0 })
            .Select(fact => (JsonNode)new JsonObject
            {
                ["component"] = fact["component"]!.DeepClone(),
                [Missing] = fact[Missing]!.DeepClone(),
            })];

    private JsonObject ComponentFact(
        ReleaseComponentDecision component,
        Dictionary<ReleaseRunRevision, RunRevisionFacts> revisions,
        ILookup<Guid, ReleaseRunExecution> executions)
    {
        var read = component is { RunId: { } runId, EvidenceRevision: { } number }
            ? revisions.GetValueOrDefault(new ReleaseRunRevision(runId, number))
            : null;
        var fact = new JsonObject
        {
            ["type"] = "component",
            ["component"] = Title(component.ComponentId),
            ["status"] = component.Status,
        };
        if (component.DecisionValue is { } value)
        {
            fact["decision"] = value;
        }

        if (read is not null)
        {
            fact["completeness"] = read.Completeness;
        }

        fact["reasons"] = Codes(component.Reasons);
        // A component the decision found no run for is itself the gap: there is no revision to name one.
        fact["missing"] = component.Status == Missing ? Codes([ComponentMissingCode]) : Codes(read?.Missing);
        if (read is not null)
        {
            fact["tests"] = Tests(executions[read.RunId]);
        }

        return fact;
    }

    // Worst first, so what a summary must not leave out survives the cap.
    private static int Rank(ReleaseComponentDecision component) => (component.Status, component.DecisionValue) switch
    {
        (Missing, _) => 0,
        (_, "FAIL") => 1,
        (_, "INCONCLUSIVE") => 2,
        _ => 3,
    };

    // A name never refuses a run: what cannot be shown says so instead.
    private string Title(string? raw) => ResultFactText.Safe(gateway, raw, MaxTitleChars) switch
    {
        null => "[withheld]",
        { Length: 0 } => "[unnamed]",
        var text => text,
    };

    private static JsonArray Codes(IReadOnlyList<string>? codes) =>
        [.. (codes ?? []).Take(MaxCodes).Select(code => (JsonNode?)code)];

    private static JsonObject Tests(IEnumerable<ReleaseRunExecution> executions)
    {
        var counts = executions.CountBy(execution => ReportOutcomes.Of(execution.Status, execution.Flaky))
            .ToDictionary(StringComparer.Ordinal);
        return new JsonObject(ReportOutcomes.Ordered.Select(
            outcome => KeyValuePair.Create(outcome, (JsonNode?)counts.GetValueOrDefault(outcome))));
    }

    private static GenerationSource Source(
        JsonObject inputRefs, List<JsonObject> facts, JsonArray? unlistedGaps, string language)
    {
        var records = facts
            .Select((fact, index) => new AuthoringLlmInput(
                string.Create(CultureInfo.InvariantCulture, $"fact:{index + 1}"),
                GenerationEnvelopeBuilder.PromptText(fact)))
            .ToList();
        var document = new JsonObject { ["records"] = new JsonArray([.. facts]) };
        if (unlistedGaps is { Count: > 0 })
        {
            document["unlisted_gaps"] = unlistedGaps;
        }

        var factsJson = document.ToJsonString();

        // The digest of the facts is a reference of the run, so the cache key and the claim both see any change.
        inputRefs["target_language"] = language;
        inputRefs["facts_hash"] = CanonicalHash.Compute(factsJson);
        var refsJson = inputRefs.ToJsonString();
        return new GenerationSource(
            [],
            refsJson,
            CanonicalHash.Compute(refsJson),
            records,
            [new AuthoringLlmInput("output_language", language)],
            records.Sum(record => GenerationEnvelopeBuilder.CountCodePoints(record.Text)),
            records.Count,
            NodeId: null,
            [])
        {
            FactsJson = factsJson,
        };
    }

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static Error TooLarge(string path) =>
        GenerationErrors.Invalid(path, "input_too_large", "the input exceeds the generation size limit");
}
