using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Evidgate.Modules.Identity.Hosted;

/// <summary>What a valid job token names.</summary>
internal sealed record HostedJobClaims(Guid OrgId, Guid WorkerId, HostedJobBinding Binding);

/// <summary>
/// The hosted worker's two tokens, each under its own derived key and use: the worker token that only asks for a job,
/// and the job token bound to the one job the worker claimed.
/// </summary>
internal sealed class HostedTokens(IOptions<CiAuthOptions> options, CiSecrets secrets, TimeProvider clock)
    : IHostedJobTokenIssuer
{
    internal const string WorkerTokenUse = "hosted_worker";

    internal const string JobTokenUse = "hosted_job";

    private static readonly TimeSpan WorkerLifetime = TimeSpan.FromMinutes(15);

    private readonly DerivedTokenSigner _worker =
        new(options, secrets, clock, "evidgate:hosted-worker-token:v1", WorkerTokenUse);

    private readonly DerivedTokenSigner _job =
        new(options, secrets, clock, "evidgate:hosted-job-token:v1", JobTokenUse);

    /// <summary>Whether a signing key is configured (otherwise the exchange is off).</summary>
    public bool Enabled => _worker.Enabled;

    public MintedAgentToken MintWorker(Guid workerId)
    {
        var now = clock.GetUtcNow();
        var expires = now + WorkerLifetime;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal) { ["sub"] = workerId.ToString("D") };

        return new MintedAgentToken(_worker.Mint(claims, now, expires), expires);
    }

    /// <inheritdoc />
    public string Issue(Guid orgId, Guid workerId, HostedJobBinding binding, DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(binding);

        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["sub"] = workerId.ToString("D"),
            ["org_id"] = orgId.ToString("D"),
            ["project_id"] = binding.ProjectId.ToString("D"),
            ["run_id"] = binding.RunId.ToString("D"),
            ["job_id"] = binding.JobId.ToString("D"),
            ["epoch"] = binding.Epoch,
            ["script_id"] = binding.ScriptId.ToString("D"),
            ["content_hash"] = binding.ContentHash,
        };

        return _job.Mint(claims, clock.GetUtcNow(), expiresAt);
    }

    /// <summary>The worker a presented worker token names, or null. The worker's status is not read here.</summary>
    public async ValueTask<Guid?> ReadWorkerAsync(string token) =>
        await _worker.ReadValidAsync(token).ConfigureAwait(false) is { } jwt
        && DerivedTokenSigner.TryGetGuid(jwt, "sub", out var worker)
            ? worker
            : null;

    /// <summary>The claims of a presented job token, or null. Neither the worker nor the lease is read here.</summary>
    public async ValueTask<HostedJobClaims?> ReadJobAsync(string token) =>
        await _job.ReadValidAsync(token).ConfigureAwait(false) is { } jwt ? Claims(jwt) : null;

    private static HostedJobClaims? Claims(JsonWebToken jwt) =>
        DerivedTokenSigner.TryGetGuid(jwt, "sub", out var worker)
        && DerivedTokenSigner.TryGetGuid(jwt, "org_id", out var org)
        && DerivedTokenSigner.TryGetGuid(jwt, "project_id", out var project)
        && DerivedTokenSigner.TryGetGuid(jwt, "run_id", out var run)
        && DerivedTokenSigner.TryGetGuid(jwt, "job_id", out var job)
        && DerivedTokenSigner.TryGetGuid(jwt, "script_id", out var script)
        && jwt.TryGetPayloadValue<int>("epoch", out var epoch)
        && epoch > 0
        && jwt.TryGetPayloadValue<string>("content_hash", out var hash)
        && !string.IsNullOrEmpty(hash)
            ? new HostedJobClaims(org, worker, new HostedJobBinding(project, run, job, epoch, script, hash))
            : null;
}
