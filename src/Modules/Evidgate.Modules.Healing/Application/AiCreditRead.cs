using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Healing.Application;

/// <summary><c>GET /v1/orgs/{o}/ai-credit</c>: the tenant's AI credit position and this month's per-project use.</summary>
/// <param name="OrgId">The org from the route.</param>
internal sealed record GetAiCreditQuery(Guid OrgId) : IQuery<Result<AiCreditView>>;

/// <summary>The reason every figure is null when the organization holds no credit account.</summary>
internal static class AiCreditReasons
{
    /// <summary>No <c>ai_credit_account</c> row: nothing was granted, so nothing is measured (never 0).</summary>
    internal const string NoAccount = "no_ai_credit_account";

    /// <summary>A project's month holds a call that has no metered cost, so its sum would understate the spend.</summary>
    internal const string UnmeteredCalls = "unmetered_calls";
}

/// <summary>One project's AI calls of the current UTC month.</summary>
/// <param name="ProjectId">The project.</param>
/// <param name="Calls">How many calls the project made this month.</param>
/// <param name="CostMicro">The metered cost, or null when any call of the group has none.</param>
/// <param name="UnavailableReason"><c>unmetered_calls</c> when <paramref name="CostMicro"/> is null, else null.</param>
internal sealed record AiCreditProjectUsageView(Guid ProjectId, long Calls, long? CostMicro, string? UnavailableReason);

/// <summary>One generation action's provider-calling runs in the current UTC month and the credit they settled.</summary>
/// <param name="Action">The generation action.</param>
/// <param name="Calls">Runs of the month that placed a provider call.</param>
/// <param name="CreditsMicro">Settled credit, or null when any counted run has none.</param>
/// <param name="UnavailableReason"><c>unmetered_calls</c> when <paramref name="CreditsMicro"/> is null, else null.</param>
internal sealed record AiCreditActionUsageView(string Action, long Calls, long? CreditsMicro, string? UnavailableReason);

/// <summary>The wire shape of the credit read; every number is micro-credits.</summary>
/// <param name="BalanceMicro">Available balance, or null without an account.</param>
/// <param name="ReservedMicro">Held by calls in flight, or null without an account.</param>
/// <param name="PeriodCapMicro">The tenant's monthly ceiling; null with an account means none is set.</param>
/// <param name="PeriodSpentMicro">Held or spent this UTC month (0 when the account's month is older), or null.</param>
/// <param name="PeriodStart">First day of the current UTC month, or null without an account.</param>
/// <param name="UnavailableReason"><c>no_ai_credit_account</c> without an account, else null.</param>
/// <param name="Usage">This month's usage per project, or null without an account.</param>
/// <param name="UsageByAction">This month's credit use per generation action, or null without an account.</param>
internal sealed record AiCreditView(
    long? BalanceMicro,
    long? ReservedMicro,
    long? PeriodCapMicro,
    long? PeriodSpentMicro,
    DateOnly? PeriodStart,
    string? UnavailableReason,
    IReadOnlyList<AiCreditProjectUsageView>? Usage,
    IReadOnlyList<AiCreditActionUsageView>? UsageByAction);

/// <summary>
/// Handler of <see cref="GetAiCreditQuery"/>: <c>usage:read</c> reads the account and the month's call groups in the
/// caller's tenant transaction. RLS leaves another tenant's rows invisible, and an org mismatch is 404.
/// </summary>
[Permission(Permissions.Usage.Read)]
internal sealed class GetAiCreditQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    TimeProvider clock,
    IAiActionUsageReader actionUsage)
    : IQueryHandler<GetAiCreditQuery, Result<AiCreditView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AiCreditView>> Handle(GetAiCreditQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, nameof(GetAiCreditQuery));

        if (HealingOptInGuard.OrgMismatch(query.OrgId, scopes) is { } mismatch)
        {
            return Result.Failure<AiCreditView>(mismatch);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);

        var account = await AiCreditReadStore.FindAccountAsync(db, query.OrgId, monthStart, cancellationToken)
            .ConfigureAwait(false);
        if (account is null)
        {
            return Result.Success(new AiCreditView(null, null, null, null, null, AiCreditReasons.NoAccount, null, null));
        }

        var monthEnd = monthStart.AddMonths(1);
        var groups = await AiCreditReadStore
            .MonthUsageAsync(db, query.OrgId, monthStart, monthEnd, cancellationToken)
            .ConfigureAwait(false);
        var actions = await actionUsage
            .ReadAsync(query.OrgId, monthStart, monthEnd, cancellationToken)
            .ConfigureAwait(false);

        return Result.Success(new AiCreditView(
            account.BalanceMicro,
            account.ReservedMicro,
            account.PeriodCapMicro,
            account.PeriodSpentMicro,
            DateOnly.FromDateTime(monthStart.UtcDateTime),
            null,
            [.. groups.Select(group => new AiCreditProjectUsageView(
                group.ProjectId,
                group.Calls,
                group.CostMicro,
                group.CostMicro is null ? AiCreditReasons.UnmeteredCalls : null))],
            [.. actions.Select(action => new AiCreditActionUsageView(
                action.Action,
                action.Calls,
                action.CreditsMicro,
                action.CreditsMicro is null ? AiCreditReasons.UnmeteredCalls : null))]));
    }
}
