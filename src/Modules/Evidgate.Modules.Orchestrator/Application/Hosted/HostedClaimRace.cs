using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>Tries the candidate jobs in order until one is handed out; a lost race is never an error.</summary>
internal static class HostedClaimRace
{
    /// <summary>The unique index that lets one claim key hold one live lease.</summary>
    internal const string ClaimKeyIndex = "job_lease_hosted_claim_key";

    /// <param name="candidates">The jobs to try; a lease already held under the key comes first.</param>
    /// <param name="claim">Claims one candidate in its own tenant transaction; no job means another writer won.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    internal static async ValueTask<Result<HostedJobClaimDto>> RunAsync(
        Func<CancellationToken, ValueTask<IReadOnlyList<HostedCandidate>>> candidates,
        Func<HostedCandidate, CancellationToken, ValueTask<Result<HostedJobClaimDto>>> claim,
        CancellationToken cancellationToken)
    {
        // The second pass finds the lease that a concurrent request under the same key committed first.
        for (var pass = 0; pass < 2; pass++)
        {
            try
            {
                foreach (var candidate in await candidates(cancellationToken).ConfigureAwait(false))
                {
                    var answer = await claim(candidate, cancellationToken).ConfigureAwait(false);
                    if (!answer.IsSuccess || answer.Value.Job is not null)
                    {
                        return answer;
                    }
                }

                break;
            }
            catch (PostgresException exception) when (
                exception is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ClaimKeyIndex })
            {
                // The transaction rolled back, so this request holds nothing yet.
            }
        }

        return Result.Success(new HostedJobClaimDto(null));
    }
}
