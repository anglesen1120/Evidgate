using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary>The account row of the credit read, with the month's spend already resolved against its period.</summary>
internal sealed record AiCreditAccountRow(
    long BalanceMicro,
    long ReservedMicro,
    long? PeriodCapMicro,
    long PeriodSpentMicro);

/// <summary>One project's calls of the month; <see cref="CostMicro"/> is null unless every call carries a cost.</summary>
internal sealed record AiCreditUsageRow(Guid ProjectId, long Calls, long? CostMicro);

/// <summary>
/// The statements of the tenant credit read, run on the caller's open tenant transaction: RLS keeps another org's
/// rows invisible and every statement also names the org.
/// </summary>
internal static class AiCreditReadStore
{
    // An account whose period_start is before the current month has not spent in this one yet: its stored spend is
    // last month's and must not be shown as this month's. The ceiling is the stricter of the account's own cap and the
    // assigned plan's, which is what a new hold is refused by.
    private const string AccountSql = """
        select balance_micro,
               reserved_micro,
               least(period_cap_micro, (
                 select a.ai_credit_limit_micro
                   from public.usage_plan_assignment a
                  where a.org_id = @org_id::uuid
                  order by a.seq desc
                  limit 1)) as period_cap_micro,
               case when period_start >= (@month_start at time zone 'utc')::date then period_spent_micro else 0 end
                 as period_spent_micro
          from public.ai_credit_account
         where org_id = @org_id::uuid
        """;

    // A refused (blocked_*) row is not a call. The sum is shown only when every call of the group has a cost: a partial
    // sum would read as the whole spend.
    private const string UsageSql = """
        select project_id,
               count(*) as calls,
               case when count(cost_micro) = count(*) then sum(cost_micro)::bigint end as cost_micro
          from public.healing_llm_call
         where org_id = @org_id::uuid
           and created_at >= @month_start
           and created_at < @month_end
           and status not like 'blocked%'
         group by project_id
         order by project_id
        """;

    /// <summary>The org's account, or null when none was ever opened.</summary>
    internal static Task<AiCreditAccountRow?> FindAccountAsync(
        ITenantDb db,
        Guid orgId,
        DateTimeOffset monthStart,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<AiCreditAccountRow>(
            AccountSql, new { org_id = orgId, month_start = monthStart }, cancellationToken);

    /// <summary>One row per project that made a call in the half-open month, ordered by project.</summary>
    internal static Task<IReadOnlyList<AiCreditUsageRow>> MonthUsageAsync(
        ITenantDb db,
        Guid orgId,
        DateTimeOffset monthStart,
        DateTimeOffset monthEnd,
        CancellationToken cancellationToken) =>
        db.QueryAsync<AiCreditUsageRow>(
            UsageSql, new { org_id = orgId, month_start = monthStart, month_end = monthEnd }, cancellationToken);
}
