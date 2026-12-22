using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Infrastructure;

/// <summary>The provider-measured cost of one org's authoring calls of a window, from the call log and the credit ledger.</summary>
/// <param name="db">The open tenant scope's data access.</param>
internal sealed class AuthoringCallCostReader(ITenantDb db) : IAuthoringCallCostReader
{
    /// <inheritdoc />
    public async ValueTask<AuthoringCallCost> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        IReadOnlyList<Guid> runCallIds,
        CancellationToken cancellationToken)
    {
        var window = await db.QuerySingleOrDefaultAsync<CallWindowRow>(
            AuthoringCallCostSql.Window,
            new { org_id = orgId, from = windowStart, to = windowEnd },
            cancellationToken).ConfigureAwait(false) ?? new CallWindowRow();

        var ids = runCallIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new AuthoringCallCost(
                window.CostMicro, window.Calls, window.UnmeteredCalls, window.BlockedCalls, 0, 0, 0);
        }

        var runs = await db.QuerySingleOrDefaultAsync<RunCallRow>(
            AuthoringCallCostSql.Runs,
            new
            {
                org_id = orgId,
                from = windowStart,
                to = windowEnd,
                run_call_ids = new TextArrayParameter([.. ids.Select(id => id.ToString("D"))]),
            },
            cancellationToken).ConfigureAwait(false) ?? new RunCallRow();

        return new AuthoringCallCost(
            window.CostMicro,
            window.Calls,
            window.UnmeteredCalls,
            window.BlockedCalls,
            runs.CountedRuns,
            runs.BlockedRuns,
            runs.UnreconciledRuns);
    }
}

/// <summary>The window's sent and refused authoring call counts.</summary>
internal sealed class CallWindowRow
{
    /// <summary>Sum of the metered costs of the sent calls.</summary>
    public long CostMicro { get; set; }

    /// <summary>Sent calls, every attempt included.</summary>
    public long Calls { get; set; }

    /// <summary>Sent calls with no metered cost.</summary>
    public long UnmeteredCalls { get; set; }

    /// <summary>Refused (<c>blocked%</c>) calls.</summary>
    public long BlockedCalls { get; set; }
}

/// <summary>The counted runs of the given call ids.</summary>
internal sealed class RunCallRow
{
    /// <summary>Given call ids whose sent call lies in the window.</summary>
    public long CountedRuns { get; set; }

    /// <summary>Given call ids whose call was refused.</summary>
    public long BlockedRuns { get; set; }

    /// <summary>Counted runs with no consume or refund settlement.</summary>
    public long UnreconciledRuns { get; set; }
}

/// <summary>The statements of <see cref="AuthoringCallCostReader"/>; each names the org beside row security.</summary>
internal static class AuthoringCallCostSql
{
    // Sent means not refused: a blocked_* row never called the provider and carries no cost.
    internal const string Window = """
        select count(*) filter (where status not like 'blocked%')::bigint as calls,
               coalesce(sum(cost_micro) filter (where status not like 'blocked%'), 0)::bigint as cost_micro,
               count(*) filter (where status not like 'blocked%' and cost_micro is null)::bigint as unmetered_calls,
               count(*) filter (where status like 'blocked%')::bigint as blocked_calls
          from public.healing_llm_call
         where org_id = @org_id
           and purpose = 'authoring_generation'
           and created_at >= @from
           and created_at < @to
        """;

    // The call's timestamp places a run in the window, as it does the cost: a run queued before midnight and sent
    // after it counts on the same side as its money. A missing row has no timestamp, so it counts and is unreconciled.
    internal const string Runs = """
        with run_ids as (
            select distinct unnest(@run_call_ids::text[]::uuid[]) as call_id
        ),
        runs as (
            select r.call_id,
                   c.status,
                   exists (
                       select 1
                         from public.ai_credit_entry e
                        where e.org_id = @org_id
                          and e.call_id = r.call_id
                          and e.kind in ('consume', 'refund')
                   ) as settled
              from run_ids r
              left join public.healing_llm_call c
                on c.org_id = @org_id
               and c.id = r.call_id
             where c.id is null
                or (c.created_at >= @from and c.created_at < @to)
        )
        select count(*) filter (where runs.status is null or runs.status not like 'blocked%')::bigint as counted_runs,
               count(*) filter (where runs.status like 'blocked%')::bigint as blocked_runs,
               count(*) filter (where (runs.status is null or runs.status not like 'blocked%') and not runs.settled)::bigint
                   as unreconciled_runs
          from runs
        """;
}
