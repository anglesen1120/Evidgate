using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Orchestrator.Contracts;
using static Evidgate.Modules.Authoring.Domain.ScriptStabilityVocabulary;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>What the approved revision of the script says when one pinned run is judged against it.</summary>
/// <param name="ContentHash">The approved revision's content hash.</param>
/// <param name="TestCaseId">The catalogue case the revision is linked to, or null.</param>
/// <param name="ApprovedAt">When the revision was approved.</param>
internal sealed record ScriptRevisionFacts(string ContentHash, Guid? TestCaseId, DateTimeOffset ApprovedAt);

/// <summary>What happens to one pending pin after classification.</summary>
internal enum ScriptPendingAction
{
    /// <summary>The run is not finished: keep the pin pending and touch its <c>checked_at</c>.</summary>
    Keep,

    /// <summary>The run was canceled: remove the pending row and write no evidence.</summary>
    Delete,

    /// <summary>The run is final: write one evidence row and remove the pending row.</summary>
    Write,
}

/// <summary>One evidence row a classified run projects.</summary>
/// <param name="Outcome">One of the closed outcomes.</param>
/// <param name="Reason">The closed reason of an excluded run, or null.</param>
/// <param name="RunOrigin">The origin the run declared.</param>
/// <param name="TestCommit">The commit the run declared, or null.</param>
/// <param name="EnvironmentRevisionId">The environment revision of the build, or null.</param>
/// <param name="ComponentsHash">The canonical hash of the component map, or null when absent.</param>
/// <param name="CaseRevisionId">The planned case revision, or null.</param>
/// <param name="AttemptNo">The highest attempt number, or null.</param>
/// <param name="FinishedAt">When the run finished or last changed.</param>
internal sealed record ScriptStabilityEvidence(
    string Outcome,
    string? Reason,
    string RunOrigin,
    string? TestCommit,
    Guid? EnvironmentRevisionId,
    string? ComponentsHash,
    Guid? CaseRevisionId,
    int? AttemptNo,
    DateTimeOffset FinishedAt);

/// <summary>What one refresh does with one pending pin.</summary>
/// <param name="Action">Keep, delete or write.</param>
/// <param name="Evidence">The evidence row to write, or null for a kept or deleted pin.</param>
internal sealed record ScriptStabilityDecision(ScriptPendingAction Action, ScriptStabilityEvidence? Evidence);

/// <summary>
/// Classifies one pinned run against its approved revision. The first matching rule wins, so a run that is both
/// local and too early is excluded as a local run only.
/// </summary>
internal static class ScriptStabilityClassifier
{
    /// <summary>Classifies one pending pin.</summary>
    /// <param name="scriptState">The script's current state; a retired script excludes its finished pins.</param>
    /// <param name="pinHash">The content hash the run pinned.</param>
    /// <param name="revision">The approved revision, or null when the script has none.</param>
    /// <param name="facts">The run's facts, or null when the reader found no run.</param>
    internal static ScriptStabilityDecision Classify(
        string scriptState,
        string pinHash,
        ScriptRevisionFacts? revision,
        ScriptRunFacts? facts)
    {
        if (facts is null)
        {
            return new ScriptStabilityDecision(ScriptPendingAction.Keep, null);
        }

        if (facts.Canceled)
        {
            return new ScriptStabilityDecision(ScriptPendingAction.Delete, null);
        }

        if (facts.FinishedAt is not { } finishedAt || facts.RevisionId is null || revision is null)
        {
            return new ScriptStabilityDecision(ScriptPendingAction.Keep, null);
        }

        var componentsHash = ComponentsHashOf(facts.ComponentsJson);
        var reason = ExcludedReason(scriptState, pinHash, revision, facts, componentsHash, finishedAt);
        if (reason is not null)
        {
            return new ScriptStabilityDecision(
                ScriptPendingAction.Write,
                new ScriptStabilityEvidence(
                    Outcome.Excluded,
                    reason,
                    facts.Origin,
                    facts.TestCommit,
                    facts.EnvironmentRevisionId,
                    componentsHash,
                    facts.CaseRevisionId,
                    facts.AttemptNo,
                    finishedAt));
        }

        return new ScriptStabilityDecision(
            ScriptPendingAction.Write,
            new ScriptStabilityEvidence(
                Verdict(facts),
                null,
                facts.Origin,
                facts.TestCommit,
                facts.EnvironmentRevisionId,
                componentsHash,
                facts.CaseRevisionId,
                facts.AttemptNo,
                finishedAt));
    }

    /// <summary>
    /// The <c>sha256:</c> digest of the RFC 8785 canonical form of the stored component map; null when the map is
    /// missing, empty (<c>{}</c>) or has no canonical form (a number past double range), which leaves the build
    /// incomplete instead of failing every later refresh of the script.
    /// </summary>
    /// <param name="componentsJson">The run's component map as stored.</param>
    internal static string? ComponentsHashOf(string? componentsJson)
    {
        if (string.IsNullOrWhiteSpace(componentsJson))
        {
            return null;
        }

        using var document = JsonDocument.Parse(componentsJson);
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && !document.RootElement.EnumerateObject().Any())
        {
            return null;
        }

        try
        {
            return CanonicalHash.Compute(document.RootElement);
        }
        catch (JsonCanonicalizationException)
        {
            return null;
        }
    }

    private static string? ExcludedReason(
        string scriptState,
        string pinHash,
        ScriptRevisionFacts revision,
        ScriptRunFacts facts,
        string? componentsHash,
        DateTimeOffset finishedAt)
    {
        if (string.Equals(scriptState, State.Retired, StringComparison.Ordinal))
        {
            return Reason.ScriptRetired;
        }

        if (!string.Equals(facts.Origin, OriginCi, StringComparison.Ordinal))
        {
            return Reason.OriginNotCi;
        }

        // A fork run is advisory only: its author controls what ran, so it proves nothing about the script.
        if (facts.IsFork)
        {
            return Reason.ForkRun;
        }

        if (!string.Equals(pinHash, revision.ContentHash, StringComparison.Ordinal))
        {
            return Reason.HashMismatch;
        }

        if (revision.TestCaseId is null)
        {
            return Reason.NoLinkedCase;
        }

        if (facts.Required == 0)
        {
            return Reason.CaseNotRun;
        }

        if (string.IsNullOrEmpty(facts.TestCommit)
            || facts.EnvironmentRevisionId is null
            || componentsHash is null
            || facts.CaseRevisionId is null
            || facts.CaseRevisions > 1)
        {
            return Reason.BuildIncomplete;
        }

        return finishedAt <= revision.ApprovedAt ? Reason.BeforeApproval : null;
    }

    private static string Verdict(ScriptRunFacts facts)
    {
        // A rerun of the failed executions is itself a retry: passing there is never a first-attempt pass.
        if (facts.PassedFirst == facts.Required && !facts.PartialRerun)
        {
            return Outcome.Green;
        }

        return facts.PassedFirst + facts.PassedLater == facts.Required ? Outcome.RetryGreen : Outcome.Red;
    }
}
