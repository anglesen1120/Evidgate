using Evidgate.Modules.Orchestrator.Application.Hosted;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>A hosted job a claim may try, and the organization it has to be tried in.</summary>
internal sealed record HostedCandidate(Guid OrgId, Guid JobId);

/// <summary>
/// The one read of a hosted claim that has no tenant: the definer function answers ids only, and everything about a
/// job is read again inside its organization's transaction.
/// </summary>
internal sealed class HostedClaimCandidates(NpgsqlDataSource dataSource, IOptions<HostedRunOptions> options)
{
    public async ValueTask<IReadOnlyList<HostedCandidate>> ReadAsync(
        Guid workerId,
        string claimKey,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select org_id, job_id from evidgate_resolve.next_hosted_jobs(@worker, @claim_key, @cap)");
        command.Parameters.AddWithValue("worker", workerId);
        command.Parameters.AddWithValue("claim_key", claimKey);
        command.Parameters.AddWithValue("cap", options.Value.ConcurrentJobsPerOrganization);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var candidates = new List<HostedCandidate>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            candidates.Add(new HostedCandidate(reader.GetGuid(0), reader.GetGuid(1)));
        }

        return candidates;
    }
}
