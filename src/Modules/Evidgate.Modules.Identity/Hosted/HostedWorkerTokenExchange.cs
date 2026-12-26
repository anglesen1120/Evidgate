using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Contracts;

namespace Evidgate.Modules.Identity.Hosted;

/// <summary>
/// The second half of <c>POST /v1/hosted-workers/token</c>: verify the assertion with the stored key, then the
/// worker's status, then spend the assertion id and mint. No tenant exists, so this is no tenant command.
/// </summary>
internal sealed class HostedWorkerTokenExchange(HostedWorkerStore store, HostedTokens tokens, TimeProvider clock)
{
    internal const string Audience = "urn:evidgate:hosted-workers:token";

    public async ValueTask<Result<HostedWorkerTokenResponse>> ExchangeAsync(
        Guid workerId, string assertion, CancellationToken cancellationToken)
    {
        var worker = await store.ResolveAsync(workerId, cancellationToken).ConfigureAwait(false);
        var verified = worker is null
            ? null
            : await AgentAssertion.VerifyAsync(assertion, workerId, worker.PublicKey, clock.GetUtcNow(), Audience)
                .ConfigureAwait(false);
        if (worker is not { Usable: true } || verified is null)
        {
            return Result.Failure<HostedWorkerTokenResponse>(HostedWorkerErrors.Refused);
        }

        // The insert is the one-use proof: only the caller that wrote the assertion id gets a token.
        if (!await store.SpendAssertionAsync(workerId, verified.Id, verified.ExpiresAt, cancellationToken)
            .ConfigureAwait(false))
        {
            return Result.Failure<HostedWorkerTokenResponse>(HostedWorkerErrors.Refused);
        }

        var minted = tokens.MintWorker(workerId);

        return Result.Success(new HostedWorkerTokenResponse(minted.Token, minted.ExpiresAt));
    }
}
