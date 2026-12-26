using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>Credit use by generation action, read from the authoring generation rows of the window.</summary>
/// <param name="db">The open tenant scope's data access.</param>
internal sealed class AiActionUsageReader(ITenantDb db) : IAiActionUsageReader
{
    /// <summary>Every generation action, in the answer's fixed order.</summary>
    private static readonly string[] Actions =
        ["checklist", "test_case", "rebuild", "translate", "release_summary", "failure_triage"];

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AiActionUsage>> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<ActionUsageRow>(
                AiActionUsageSql.WindowActions,
                new { org_id = orgId, from = windowStart, to = windowEnd },
                cancellationToken)
            .ConfigureAwait(false);

        var byAction = rows.ToDictionary(row => row.Action, StringComparer.Ordinal);
        var answer = new List<AiActionUsage>(Actions.Length);
        foreach (var action in Actions)
        {
            // An action with no runs of the window answers 0 calls and 0 credits, not "unknown".
            answer.Add(byAction.TryGetValue(action, out var row)
                ? new AiActionUsage(action, row.Calls, row.CreditsMicro)
                : new AiActionUsage(action, 0, 0));
        }

        return answer;
    }
}

/// <summary>One action's counted runs and settled credit in the window.</summary>
internal sealed class ActionUsageRow
{
    /// <summary>The generation action.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Runs of the window that placed a provider call.</summary>
    public long Calls { get; set; }

    /// <summary>Sum of <c>cost_micro</c>, or null when any counted run has none.</summary>
    public long? CreditsMicro { get; set; }
}

/// <summary>The statement of <see cref="AiActionUsageReader"/>; the org is named beside row security.</summary>
internal static class AiActionUsageSql
{
    // A run refused before the provider still names a call row; it cost nothing. A refusal after the call did cost.
    /// <summary>Grouped by action over the window's non-cache-hit runs that reached the provider.</summary>
    internal const string WindowActions = """
        select g.action,
               count(*)::bigint as calls,
               case when count(g.cost_micro) = count(*) then sum(g.cost_micro)::bigint end as credits_micro
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.created_at >= @from
           and g.created_at < @to
           and g.ai_run_id is not null
           and not g.cache_hit
           and g.outcome_code is distinct from 'cache_hit'
           and not (coalesce(g.outcome_code, '') in ('blocked_leak', 'blocked_no_optin')
                    and g.cost_micro is not distinct from 0)
         group by g.action
        """;
}
