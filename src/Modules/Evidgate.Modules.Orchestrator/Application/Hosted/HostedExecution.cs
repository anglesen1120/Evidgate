using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>The platform's stop switch for everything hosted, as a tenant transaction reads it.</summary>
internal static class HostedExecution
{
    /// <summary>The closed reason a running hosted job is told when the platform stops.</summary>
    internal const string StoppedReason = "hosted_stopped";

    /// <summary>
    /// Whether hosted execution is open. A switch nobody has set is closed. The read holds a shared lock to the end
    /// of the transaction, so a stop committed meanwhile waits for it; call it before taking any row lock, or a
    /// waiting stop can close a deadlock cycle.
    /// </summary>
    internal static async ValueTask<bool> IsOpenAsync(ITenantDb db, CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<bool>(HostedJobSql.ExecutionOpen, null, cancellationToken)
            .ConfigureAwait(false);
}
