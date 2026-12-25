using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using static Evidgate.Modules.Authoring.Domain.ScriptStabilityVocabulary;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Counts one organization's approved script lineages and the stable ones by replaying the stored run evidence
/// through <see cref="ScriptStabilityPolicy"/>. The script's stored state is not read: it moves on later runs.
/// </summary>
/// <param name="db">The open tenant scope's data access.</param>
internal sealed class AuthoringScriptStabilityReader(ITenantDb db) : IAuthoringScriptStabilityReader
{
    /// <summary>
    /// Scripts whose evidence one query reads. Kept small because the rows are every counted run of their builds,
    /// not a fixed window.
    /// </summary>
    internal const int ScriptBatch = 20;

    /// <inheritdoc />
    public async ValueTask<AuthoringScriptStabilityFacts> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken)
    {
        var scriptIds = await db.QueryAsync<Guid>(
            ScriptStabilitySql.FirstApprovedScripts,
            new { org_id = orgId, from = windowStart, to = windowEnd },
            cancellationToken).ConfigureAwait(false);

        long stable = 0;
        foreach (var batch in scriptIds.Chunk(ScriptBatch))
        {
            var rows = await db.QueryAsync<ScriptStabilityHistoryRow>(
                ScriptStabilitySql.ActivatingRuns,
                new { org_id = orgId, script_ids = batch, greens = ScriptStabilityPolicy.GreensRequired },
                cancellationToken).ConfigureAwait(false);
            stable += rows
                .GroupBy(row => row.ScriptId)
                .LongCount(script => ReachedActivation(ScriptStabilityEvaluator.ToHistory([.. script])));
        }

        return new AuthoringScriptStabilityFacts(scriptIds.Count, stable);
    }

    private static bool ReachedActivation(IReadOnlyList<ScriptStabilityRun> history) =>
        ScriptStabilityPolicy.Evaluate(State.Draft, activatable: true, history).State != State.Draft;
}
