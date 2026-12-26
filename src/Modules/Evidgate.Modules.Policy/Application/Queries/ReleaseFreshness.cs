using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Contracts;
using Evidgate.Modules.Policy.Infrastructure.Persistence;

namespace Evidgate.Modules.Policy.Application.Queries;

/// <summary>
/// Adds to a stored release decision what is true about each component's evidence now. The stored row is not changed and
/// no verdict is computed: every added member is read from a stored row, in two statements whatever the component count.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the org predicate comes from.</param>
/// <param name="evidence">The run side of the facts.</param>
internal sealed class ReleaseFreshness(ITenantDb db, ITenantScopeAccessor scopes, IEvidenceFreshnessReader evidence)
{
    private static readonly JsonSerializerOptions Rows = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>The same decision with every component's evidence facts filled in.</summary>
    /// <param name="stored">The decision as the row holds it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<ReleaseDecision> DescribeAsync(ReleaseDecision stored, CancellationToken cancellationToken)
    {
        if (stored.Components is not { Count: > 0 } components)
        {
            return stored;
        }

        var uses = components
            .Where(c => c.RunId is not null)
            .Select(c => new EvidenceUse(c.RunId!.Value, c.ComponentId, c.EvidenceRevision))
            .ToList();
        var facts = (await evidence.ReadAsync(stored.ReleaseId, uses, cancellationToken).ConfigureAwait(false))
            .ToDictionary(f => f.ComponentKey!, StringComparer.Ordinal);
        var evaluations = await EvaluationsAsync(uses, facts, cancellationToken).ConfigureAwait(false);

        return stored with { Components = [.. components.Select(c => Describe(c, facts, evaluations))] };
    }

    // The evaluation the decision used and the one, if any, of the run's newest revision.
    private async ValueTask<Dictionary<(Guid, int), EvaluationRow>> EvaluationsAsync(
        List<EvidenceUse> uses,
        Dictionary<string, EvidenceFacts> facts,
        CancellationToken cancellationToken)
    {
        var keys = new HashSet<RevisionKey>();
        foreach (var use in uses)
        {
            if (use.EvidenceRevision is { } used)
            {
                keys.Add(new RevisionKey(use.RunId, used));
            }

            if (facts.GetValueOrDefault(use.ComponentKey!)?.NewestRevision is { } newest)
            {
                keys.Add(new RevisionKey(use.RunId, newest));
            }
        }

        if (keys.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<EvaluationRow>(
            ReleaseDecisionSql.EvaluationsOfRevisions,
            new { org_id = scopes.Require().OrgId, keys = JsonSerializer.Serialize(keys, Rows) },
            cancellationToken).ConfigureAwait(false);

        return rows.ToDictionary(row => (row.RunId, row.EvidenceRevision));
    }

    private static ReleaseComponentDecision Describe(
        ReleaseComponentDecision component,
        Dictionary<string, EvidenceFacts> facts,
        Dictionary<(Guid, int), EvaluationRow> evaluations)
    {
        if (component.RunId is not { } run || !facts.TryGetValue(component.ComponentId, out var fact))
        {
            return component with { EvidenceState = ReleaseEvidenceState.NoRun };
        }

        var used = component.EvidenceRevision is { } revision ? evaluations.GetValueOrDefault((run, revision)) : null;
        var newestEvaluated = fact.NewestRevision is { } newest && evaluations.ContainsKey((run, newest));

        return component with
        {
            Completeness = used?.Completeness,
            Outcome = used?.Outcome,
            PolicyHash = used?.PolicyHash,
            EvidenceState = StateOf(fact, component.EvidenceRevision, newestEvaluated),
            EvidenceAt = fact.EvidenceAt,
            LateUntil = fact.LateUntil,
        };
    }

    // The order of the branches is the precedence the contract states.
    private static string StateOf(EvidenceFacts fact, int? usedRevision, bool newestEvaluated)
    {
        if (fact.RunCanceled)
        {
            return ReleaseEvidenceState.RunCanceled;
        }

        if (!newestEvaluated)
        {
            return ReleaseEvidenceState.NotEvaluated;
        }

        if (usedRevision is null || fact.NewestRevision > usedRevision)
        {
            return ReleaseEvidenceState.NewerEvidence;
        }

        return fact.RunEndedAt < fact.DigestRecordedAt
            ? ReleaseEvidenceState.PredatesBuild
            : ReleaseEvidenceState.Current;
    }

    private sealed record RevisionKey(Guid RunId, int EvidenceRevision);

    private sealed class EvaluationRow
    {
        public Guid RunId { get; set; }

        public int EvidenceRevision { get; set; }

        public string Completeness { get; set; } = string.Empty;

        public string Outcome { get; set; } = string.Empty;

        public string PolicyHash { get; set; } = string.Empty;
    }
}
