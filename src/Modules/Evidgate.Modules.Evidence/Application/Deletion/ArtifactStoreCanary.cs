using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>
/// Asks the object store whether it may be believed for one tenant, before a job changes anything on its word. Both
/// jobs use it: the sweeper before it rejects rows or deletes orphans, retention before it marks rows due.
/// </summary>
internal sealed partial class ArtifactStoreCanary(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IObjectStorage storage,
    ILogger<ArtifactStoreCanary> logger)
{
    /// <summary>
    /// Whether the store holds one of the tenant's newest ready objects and one of its oldest, or the tenant has none.
    /// A wrong, emptied or half-copied bucket looks exactly like lost evidence, and a failed call is not an answer, so
    /// all say no.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<bool> PassesAsync(Guid orgId, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> newest;
        IReadOnlyList<string> oldest;
        await using (await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false))
        {
            var parameters = new { org_id = orgId, limit = ArtifactSweeps.CanaryRows };
            newest = await db.QueryAsync<string>(ArtifactSweepSql.ReadNewestKeys, parameters, cancellationToken)
                .ConfigureAwait(false);
            oldest = await db.QueryAsync<string>(ArtifactSweepSql.ReadOldestKeys, parameters, cancellationToken)
                .ConfigureAwait(false);
        }

        return await HoldsOneOfAsync(newest, cancellationToken).ConfigureAwait(false)
            && await HoldsOneOfAsync(oldest, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the store holds the object: true or false when it answers, null when the call failed, which is never
    /// read as absence.
    /// </summary>
    /// <param name="objectKey">The key to ask for.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<bool?> ProbeAsync(string objectKey, CancellationToken cancellationToken)
    {
        try
        {
            return await storage.HeadAsync(objectKey, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (ObjectStorageException exception)
        {
            LogProbeFailed(exception.Message);
            return null;
        }
    }

    private async Task<bool> HoldsOneOfAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            var present = await ProbeAsync(key, cancellationToken).ConfigureAwait(false);
            if (present != false)
            {
                return present == true;
            }
        }

        return keys.Count == 0;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check an object in the store: {Failure}")]
    private partial void LogProbeFailed(string failure);
}
