using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Contracts;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>
/// Assembles the source of a release-scoped report inside the caller's open tenant scope. The release, its stored
/// decision and what the counted runs executed come from their owning modules, one set-based read each, so the number
/// of statements does not depend on how many components or cases there are. It only reads: no decision is computed,
/// triggered or written here.
/// </summary>
/// <param name="reader">The authoring half of the source.</param>
/// <param name="releases">The release and its components.</param>
/// <param name="decisions">The release's stored decision.</param>
/// <param name="results">What the counted runs executed.</param>
/// <param name="names">The names of the executed cases.</param>
internal sealed class ReleaseReportSourceReader(
    TestReportSourceReader reader,
    IReleaseComponentSetReader releases,
    IReleaseDecisionReader decisions,
    IReleaseRunResultReader results,
    ICaseNameReader names)
{
    /// <summary>Reads the source of one release report; a source over a cap throws <see cref="ReportBuildException"/>.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the report.</param>
    /// <param name="request">The validated request, naming one release.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<ReportSource> ReadAsync(Guid orgId, Guid projectId, ReportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var releaseId = request.SelectedIds is [var only]
            ? only
            : throw new ReportBuildException(ReportBuildException.Failed, "a release report names exactly one release");
        var release = await releases.FindAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false);
        if (release is not { Active: true })
        {
            throw new ReportBuildException(ReportBuildException.Failed, "the selected release is not an active release of the project");
        }

        var decision = await decisions.FindLatestAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false);
        // Only a component the decision evaluated names both a run and the evidence revision it read.
        var counted = (decision?.Components ?? [])
            .Where(component => component is { RunId: not null, EvidenceRevision: not null })
            .Select(component => new ReleaseRunRevision(component.RunId!.Value, component.EvidenceRevision!.Value))
            .Distinct()
            .ToList();
        var executed = await ExecutionsAsync(orgId, projectId, counted, cancellationToken).ConfigureAwait(false);
        var components = Components(release, decision, executed);

        var source = await reader
            .ReadAsync(orgId, projectId, request, cancellationToken, [.. executed.Ran])
            .ConfigureAwait(false);

        return source with
        {
            ScopeTitle = release.Name,
            ReleaseDecision = decision is null
                ? null
                : new ReportReleaseDecision(
                    decision.DecisionValue ?? throw new ReportBuildException(ReportBuildException.Failed, "the stored decision has no value"),
                    decision.Reasons ?? [])
                {
                    Id = decision.Id,
                },
            Components = components,
        };
    }

    private async Task<Executed> ExecutionsAsync(
        Guid orgId,
        Guid projectId,
        List<ReleaseRunRevision> runs,
        CancellationToken cancellationToken)
    {
        var rows = await results
            .ReadAsync(projectId, runs, TestReportLimits.MaxAutomatedRows, cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count > TestReportLimits.MaxAutomatedRows)
        {
            throw TooManyRows();
        }

        var named = await names
            .ReadAsync(orgId, projectId, [.. rows.Select(row => row.CaseRevisionId).Distinct()], cancellationToken)
            .ConfigureAwait(false);
        var cases = named.ToDictionary(name => name.CaseRevisionId);
        var ran = new HashSet<Guid>();
        var byRun = new Dictionary<Guid, List<(CaseName Case, string Outcome)>>();
        foreach (var row in rows)
        {
            var name = cases.GetValueOrDefault(row.CaseRevisionId)
                ?? throw new ReportBuildException(ReportBuildException.Failed, "a counted run planned a case the project does not hold");
            if (row.Status is not null)
            {
                ran.Add(name.CaseId);
            }

            if (!byRun.TryGetValue(row.RunId, out var list))
            {
                byRun.Add(row.RunId, list = []);
            }

            list.Add((name, ReportOutcomes.Of(row.Status, row.Flaky)));
        }

        return new Executed(byRun, ran);
    }

    // One row per release component in key order. Which run counts is the stored decision's own component evaluation;
    // a component it does not evaluate holds no case, so nothing is guessed for it.
    private static List<ReportAutomatedComponent> Components(
        ReleaseComponents release,
        ReleaseDecision? decision,
        Executed executed)
    {
        var judged = (decision?.Components ?? []).ToDictionary(component => component.ComponentId, StringComparer.Ordinal);
        var rows = new List<ReportAutomatedComponent>(release.Components.Count);
        var total = 0;
        foreach (var member in release.Components)
        {
            var component = judged.GetValueOrDefault(member.ComponentKey);
            var used = component is { RunId: not null, EvidenceRevision: not null };
            var list = used ? executed.ByRun.GetValueOrDefault(component!.RunId!.Value) : null;
            total += list?.Count ?? 0;
            if (total > TestReportLimits.MaxAutomatedRows)
            {
                throw TooManyRows();
            }

            rows.Add(new ReportAutomatedComponent(
                member.ComponentKey,
                member.Label,
                member.Digest,
                used ? component!.RunId : null,
                used ? component!.EvidenceRevision : null,
                component?.DecisionValue,
                component?.Reasons ?? [],
                Cases(list)));
        }

        return rows;
    }

    private static List<ReportAutomatedCase> Cases(List<(CaseName Case, string Outcome)>? executions) =>
        executions is null
            ? []
            :
            [
                .. executions
                    .GroupBy(execution => execution.Case.CaseId)
                    .Select(group => new ReportAutomatedCase(
                        group.Key,
                        group.First().Case.Name,
                        group.Select(execution => execution.Outcome).Aggregate(ReportOutcomes.Worst)))
                    .OrderBy(testCase => testCase.Name, StringComparer.Ordinal)
                    .ThenBy(testCase => testCase.CaseId),
            ];

    private static ReportBuildException TooManyRows() =>
        new(ReportBuildException.TooLarge, "the release holds more automated results than one report may");

    private sealed record Executed(Dictionary<Guid, List<(CaseName Case, string Outcome)>> ByRun, HashSet<Guid> Ran);
}
