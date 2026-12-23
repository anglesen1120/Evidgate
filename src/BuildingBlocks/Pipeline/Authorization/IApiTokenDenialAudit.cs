namespace Evidgate.BuildingBlocks.Pipeline.Authorization;

/// <summary>
/// Records the refusal of a caller that proved an API token's secret. It commits its own unit of work, so call it
/// only where no tenant scope is open: the request's transaction rolls back on a refusal.
/// </summary>
public interface IApiTokenDenialAudit
{
    /// <summary>Appends one <c>api_token.use_denied</c> row.</summary>
    /// <param name="orgId">The token's organization.</param>
    /// <param name="projectId">The token's project.</param>
    /// <param name="tokenId">The token id, never its value or prefix.</param>
    /// <param name="reason">A closed vocabulary word such as the refusal's error code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask RecordAsync(
        Guid orgId,
        Guid projectId,
        string tokenId,
        string reason,
        CancellationToken cancellationToken);
}
