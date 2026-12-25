using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using static Evidgate.Modules.Authoring.Domain.ScriptStabilityVocabulary;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// What one stability refresh did: the state and version before and after, the signal after it, the best current
/// streak of green runs on one build, whether the script has an approved revision, its unbound step count and how
/// many evidence rows the refresh projected.
/// </summary>
internal sealed record ScriptStabilityOutcome(
    string PreviousState,
    string State,
    int PreviousVersion,
    int Version,
    string Signal,
    int Greens,
    bool Approved,
    int UnboundCount,
    int Projected);

/// <summary>
/// Evaluates script stability inside the caller's open tenant transaction: locks the script, projects its pending
/// pins into evidence, folds the counted history into the state and applies the move the guard allows. A refresh
/// with nothing new to project and no state move writes nothing.
/// </summary>
internal sealed class ScriptStabilityEvaluator(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IScriptRunFactsReader facts)
{
    /// <summary>Pending pins classified per refresh.</summary>
    internal const int PendingBatchLimit = 200;

    /// <summary>
    /// Refreshes one script of the project and returns what moved, or null when the project has no such script.
    /// </summary>
    /// <param name="projectId">The project of the script.</param>
    /// <param name="scriptId">The script to refresh.</param>
    /// <param name="cancellationToken">Cancels the reads and writes.</param>
    public async Task<ScriptStabilityOutcome?> RefreshAsync(
        Guid projectId,
        Guid scriptId,
        CancellationToken cancellationToken)
    {
        var scope = scopes.Require();
        var orgId = scope.OrgId;
        var key = new { org_id = orgId, project_id = projectId, script_id = scriptId };
        var script = await db.QuerySingleOrDefaultAsync<ScriptStabilityScriptRow>(
            ScriptStabilitySql.ScriptForNoKeyUpdate, key, cancellationToken).ConfigureAwait(false);
        if (script is null)
        {
            return null;
        }

        var revision = script.RevisionHash is { } revisionHash
            ? new ScriptRevisionFacts(revisionHash, script.TestCaseId, script.ApprovedAt!.Value)
            : null;
        var pending = await db.QueryAsync<ScriptStabilityPendingRow>(
            ScriptStabilitySql.PendingPins, key, cancellationToken).ConfigureAwait(false);
        var factsByRun = pending.Count == 0
            ? new Dictionary<Guid, ScriptRunFacts>()
            : await ReadFactsAsync(projectId, revision?.TestCaseId, pending, cancellationToken).ConfigureAwait(false);

        var projected = await ProjectPendingAsync(orgId, projectId, script, revision, pending, factsByRun, cancellationToken)
            .ConfigureAwait(false);

        var historyRows = await db.QueryAsync<ScriptStabilityHistoryRow>(
            ScriptStabilitySql.History, key, cancellationToken).ConfigureAwait(false);
        var verdict = ScriptStabilityPolicy.Evaluate(
            script.State,
            revision is not null && script.UnboundCount == 0,
            ToHistory(historyRows),
            script.ActivatedAt);
        var (state, version) = await ApplyStateAsync(
            orgId, projectId, script, verdict.State, cancellationToken).ConfigureAwait(false);

        var changed = !string.Equals(state, script.State, StringComparison.Ordinal);
        if (projected > 0 || changed)
        {
            scope.AfterCommit(() => EvidgateTelemetry.RecordScriptStability(verdict.Signal));
        }

        return new ScriptStabilityOutcome(
            script.State,
            state,
            script.Version,
            version,
            verdict.Signal,
            verdict.Greens,
            revision is not null,
            script.UnboundCount,
            projected);
    }

    /// <summary>
    /// The signal of every given script, one bounded query: an entry exists for each id, a script without counted
    /// runs answers <c>no_evidence</c> and no build.
    /// </summary>
    /// <param name="scriptIds">The scripts of the list page.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyDictionary<Guid, ScriptStabilitySummaryDto>> SummariesAsync(
        IReadOnlyList<Guid> scriptIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scriptIds);
        var scope = scopes.Require();
        var ids = scriptIds.Distinct().ToArray();
        var result = new Dictionary<Guid, ScriptStabilitySummaryDto>(ids.Length);
        foreach (var id in ids)
        {
            result[id] = new ScriptStabilitySummaryDto(Signal.NoEvidence, null);
        }

        if (ids.Length == 0)
        {
            return result;
        }

        var rows = await db.QueryAsync<ScriptStabilitySummaryRow>(
            ScriptStabilitySql.Summaries,
            new { org_id = scope.OrgId, project_id = scope.ProjectId, script_ids = ids },
            cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            result[row.ScriptId] = SummaryOf(row);
        }

        return result;
    }

    /// <summary>
    /// The signal of one script and its newest runs (at most 20, excluded ones included, each with the revision
    /// hash its run pinned).
    /// </summary>
    /// <param name="scriptId">The script of the project scope.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async Task<ScriptStabilityDto> DetailAsync(Guid scriptId, CancellationToken cancellationToken)
    {
        var scope = scopes.Require();
        var key = new { org_id = scope.OrgId, project_id = scope.ProjectId, script_id = scriptId };
        var historyRows = await db.QueryAsync<ScriptStabilityHistoryRow>(
            ScriptStabilitySql.History, key, cancellationToken).ConfigureAwait(false);
        var runs = await db.QueryAsync<ScriptStabilityRunRow>(
            ScriptStabilitySql.DetailRuns, key, cancellationToken).ConfigureAwait(false);
        var signal = ScriptStabilityPolicy.SignalOf(ToHistory(historyRows));
        var list = runs
            .Select(row => new ScriptRunEvidenceDto(
                row.RunId,
                row.Outcome,
                row.Reason,
                row.RunOrigin,
                row.ScriptRevisionHash,
                row.TestCommit,
                row.EnvironmentRevisionId,
                row.AttemptNo,
                row.FinishedAt))
            .ToList();

        return new ScriptStabilityDto(signal, list);
    }

    private async Task<Dictionary<Guid, ScriptRunFacts>> ReadFactsAsync(
        Guid projectId,
        Guid? testCaseId,
        IReadOnlyList<ScriptStabilityPendingRow> pending,
        CancellationToken cancellationToken)
    {
        var runIds = pending.Select(row => row.RunId).ToArray();
        var read = await facts.ReadAsync(projectId, testCaseId, runIds, cancellationToken).ConfigureAwait(false);
        var map = new Dictionary<Guid, ScriptRunFacts>(read.Count);
        foreach (var item in read)
        {
            map[item.RunId] = item;
        }

        return map;
    }

    private async Task<int> ProjectPendingAsync(
        Guid orgId,
        Guid projectId,
        ScriptStabilityScriptRow script,
        ScriptRevisionFacts? revision,
        IReadOnlyList<ScriptStabilityPendingRow> pending,
        Dictionary<Guid, ScriptRunFacts> factsByRun,
        CancellationToken cancellationToken)
    {
        var evidence = new List<(Guid RunId, Guid EvidenceRevisionId, int RevisionNo, ScriptStabilityEvidence Row)>();
        var removeIds = new List<Guid>();
        var keepIds = new List<Guid>();
        foreach (var pin in pending)
        {
            var decision = ScriptStabilityClassifier.Classify(
                script.State,
                pin.ContentHash,
                revision,
                factsByRun.GetValueOrDefault(pin.RunId));
            if (decision.Action == ScriptPendingAction.Keep)
            {
                keepIds.Add(pin.RunId);
                continue;
            }

            removeIds.Add(pin.RunId);
            if (decision.Action == ScriptPendingAction.Write)
            {
                var fact = factsByRun[pin.RunId];
                evidence.Add((pin.RunId, fact.RevisionId!.Value, fact.RevisionNo, decision.Evidence!));
            }
        }

        return await WriteProjectionAsync(
            orgId, projectId, script.ScriptId, evidence, removeIds, keepIds, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> WriteProjectionAsync(
        Guid orgId,
        Guid projectId,
        Guid scriptId,
        List<(Guid RunId, Guid EvidenceRevisionId, int RevisionNo, ScriptStabilityEvidence Row)> evidence,
        List<Guid> removeIds,
        List<Guid> keepIds,
        CancellationToken cancellationToken)
    {
        var projected = 0;
        if (evidence.Count > 0)
        {
            var rows = evidence.Select(item => new
            {
                run_id = item.RunId,
                evidence_revision_id = item.EvidenceRevisionId,
                revision_no = item.RevisionNo,
                outcome = item.Row.Outcome,
                reason = item.Row.Reason,
                run_origin = item.Row.RunOrigin,
                test_commit = item.Row.TestCommit,
                environment_revision_id = item.Row.EnvironmentRevisionId,
                components_hash = item.Row.ComponentsHash,
                case_revision_id = item.Row.CaseRevisionId,
                attempt_no = item.Row.AttemptNo,
                finished_at = item.Row.FinishedAt,
            }).ToList();
            projected = await db.ExecuteAsync(
                ScriptStabilitySql.InsertEvidence,
                new { org_id = orgId, project_id = projectId, script_id = scriptId, rows = JsonSerializer.Serialize(rows) },
                cancellationToken).ConfigureAwait(false);
        }

        if (removeIds.Count > 0)
        {
            await db.ExecuteAsync(
                ScriptStabilitySql.DeletePending,
                new { org_id = orgId, project_id = projectId, script_id = scriptId, run_ids = removeIds.ToArray() },
                cancellationToken).ConfigureAwait(false);
        }

        if (keepIds.Count > 0)
        {
            await db.ExecuteAsync(
                ScriptStabilitySql.TouchPending,
                new { org_id = orgId, project_id = projectId, script_id = scriptId, run_ids = keepIds.ToArray() },
                cancellationToken).ConfigureAwait(false);
        }

        return projected;
    }

    private async Task<(string State, int Version)> ApplyStateAsync(
        Guid orgId,
        Guid projectId,
        ScriptStabilityScriptRow script,
        string target,
        CancellationToken cancellationToken)
    {
        var state = script.State;
        var version = script.Version;
        if (string.Equals(state, target, StringComparison.Ordinal) || string.Equals(state, State.Retired, StringComparison.Ordinal))
        {
            return (state, version);
        }

        foreach (var next in TransitionPath(state, target))
        {
            version = await db.QuerySingleOrDefaultAsync<int>(
                ScriptStabilitySql.UpdateState,
                new { org_id = orgId, project_id = projectId, script_id = script.ScriptId, state = next },
                cancellationToken).ConfigureAwait(false);
            if (version == 0)
            {
                throw new InvalidOperationException("the locked script disappeared before its state moved");
            }

            state = next;
        }

        return (state, version);
    }

    /// <summary>
    /// The guarded edges to walk: the only two-step move is draft to flaky, which has to pass active because the
    /// guard allows no direct edge.
    /// </summary>
    private static IReadOnlyList<string> TransitionPath(string from, string to) =>
        from == State.Draft && to == State.Flaky ? [State.Active, State.Flaky] : [to];

    /// <summary>
    /// The policy's history of one script from its counted rows, newest first as read; the result is oldest first.
    /// Only the exact outcome green is green.
    /// </summary>
    internal static List<ScriptStabilityRun> ToHistory(IReadOnlyList<ScriptStabilityHistoryRow> rows)
    {
        var history = new List<ScriptStabilityRun>(rows.Count);
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var row = rows[i];
            history.Add(new ScriptStabilityRun(
                string.Equals(row.Outcome, Outcome.Green, StringComparison.Ordinal),
                new ScriptBuild(row.TestCommit!, row.EnvironmentRevisionId!.Value, row.ComponentsHash!, row.CaseRevisionId!.Value),
                row.KnownAt));
        }

        return history;
    }

    private static ScriptStabilitySummaryDto SummaryOf(ScriptStabilitySummaryRow row)
    {
        if (row.TestCommit is not { } testCommit
            || row.EnvironmentRevisionId is not { } environmentRevisionId
            || row.ComponentsHash is not { } componentsHash
            || row.CaseRevisionId is not { } caseRevisionId)
        {
            return new ScriptStabilitySummaryDto(Signal.NoEvidence, null);
        }

        var build = new ScriptBuildDto(testCommit, environmentRevisionId, componentsHash, caseRevisionId);
        return new ScriptStabilitySummaryDto(WindowSignal(row.Outcomes), build);
    }

    private static string WindowSignal(string[]? outcomes)
    {
        if (outcomes is null || outcomes.Length == 0)
        {
            return Signal.NoEvidence;
        }

        foreach (var outcome in outcomes)
        {
            if (!string.Equals(outcome, Outcome.Green, StringComparison.Ordinal))
            {
                return Signal.Unstable;
            }
        }

        return outcomes.Length >= ScriptStabilityPolicy.GreensRequired ? Signal.Stable : Signal.Insufficient;
    }
}
