using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class ResultFactsReader
{
    /// <summary>The most failed tests one triage lists, in execution key order.</summary>
    internal const int MaxFailedCases = 20;

    private const int MaxErrorChars = 1000;

    /// <summary>The facts of one frozen evidence revision of a run: its gaps, its counts and its failed tests.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="runId">The run.</param>
    /// <param name="revisionNo">The frozen revision, or null for the newest.</param>
    /// <param name="language">The language the text is written in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(GenerationSource? Source, Error? Error)> RunAsync(
        Guid orgId,
        Guid projectId,
        Guid runId,
        int? revisionNo,
        string language,
        CancellationToken cancellationToken)
    {
        var (revision, refusal) = await RevisionAsync(projectId, runId, revisionNo, cancellationToken).ConfigureAwait(false);
        if (revision is null)
        {
            return (null, refusal);
        }

        var executions = await results
            .ReadAsync(projectId, [new ReleaseRunRevision(runId, revision.RevisionNo)], MaxExecutions, cancellationToken)
            .ConfigureAwait(false);
        if (executions.Count > MaxExecutions)
        {
            return (null, TooLarge("/run_id"));
        }

        var failed = executions
            .Where(execution => execution.Status is ReportOutcomes.Failed or ReportOutcomes.TimedOut or ReportOutcomes.Error)
            .OrderBy(execution => execution.ExecutionKey, StringComparer.Ordinal)
            .ToList();
        if (failed.Count == 0)
        {
            return (null, GenerationErrors.Invalid(
                "/run_id", "nothing_to_triage", "the evidence revision holds no failed test"));
        }

        var listed = failed.Take(MaxFailedCases).ToList();
        List<JsonObject> facts =
        [
            new JsonObject
            {
                ["type"] = "run",
                ["evidence_revision"] = revision.RevisionNo,
                ["completeness"] = revision.Completeness,
                ["missing"] = Codes(revision.Missing),
                ["tests"] = Tests(executions),
                ["failed_total"] = failed.Count,
                ["failed_listed"] = listed.Count,
            },
            .. await CaseFactsAsync(orgId, projectId, revision, listed, cancellationToken).ConfigureAwait(false),
        ];
        var refs = new JsonObject { ["run_id"] = Id(runId), ["evidence_revision"] = revision.RevisionNo };
        return (Source(refs, facts, unlistedGaps: null, language), null);
    }

    private async Task<(RunRevisionFacts? Revision, Error? Refusal)> RevisionAsync(
        Guid projectId,
        Guid runId,
        int? revisionNo,
        CancellationToken cancellationToken)
    {
        var found = await runs.FindRevisionAsync(projectId, runId, revisionNo, cancellationToken).ConfigureAwait(false);
        if (!found.RunFound)
        {
            return (null, GenerationErrors.Invalid("/run_id", "run_not_found", "no run with that id is in the project"));
        }

        if (found.Revision is not null)
        {
            return (found.Revision, null);
        }

        // A missing number is told apart from a run that has frozen nothing yet.
        var newest = revisionNo is null
            ? null
            : (await runs.FindRevisionAsync(projectId, runId, null, cancellationToken).ConfigureAwait(false)).Revision;
        return (null, newest is null
            ? GenerationErrors.Invalid("/run_id", "no_evidence_revision", "the run has no frozen evidence yet")
            : GenerationErrors.Invalid("/evidence_revision", "revision_not_found", "the run has no such evidence revision"));
    }

    private async Task<IReadOnlyList<JsonObject>> CaseFactsAsync(
        Guid orgId,
        Guid projectId,
        RunRevisionFacts revision,
        List<ReleaseRunExecution> listed,
        CancellationToken cancellationToken)
    {
        var titles = (await names
                .ReadAsync(orgId, projectId, [.. listed.Select(row => row.CaseRevisionId).Distinct()], cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(name => name.CaseRevisionId, name => name.Name);
        var attempts = (await runs
                .ReadAttemptFactsAsync(
                    projectId,
                    revision.RunId,
                    revision.RevisionNo,
                    [.. listed.Select(row => row.ExecutionKey)],
                    cancellationToken)
                .ConfigureAwait(false))
            .ToDictionary(row => row.ExecutionKey, StringComparer.Ordinal);

        return [.. listed.Select(row => CaseFact(
            row, titles.GetValueOrDefault(row.CaseRevisionId), attempts[row.ExecutionKey]))];
    }

    private JsonObject CaseFact(ReleaseRunExecution execution, string? name, ExecutionAttemptFacts attempts)
    {
        var fact = new JsonObject
        {
            ["type"] = "failed_case",
            ["title"] = Title(name),
            ["status"] = execution.Status,
            ["attempts"] = attempts.Attempts,
        };
        switch (ResultFactText.Safe(gateway, attempts.ErrorSummary, MaxErrorChars))
        {
            case null:
                fact["error_text_withheld"] = true;
                break;
            case { Length: > 0 } text:
                fact["error_text"] = text;
                break;
        }

        return fact;
    }
}
