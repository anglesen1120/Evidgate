using System.Diagnostics;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Behaviours;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Endpoints;

/// <summary>The hosted worker's claim. The worker belongs to no organization, so the route is tenantless.</summary>
internal static partial class HostedClaimEndpoints
{
    internal static void Map(RouteGroupBuilder group) =>
        group.MapPost("/hosted-workers/jobs/claim", ClaimAsync)
            .AllowHostedWorker()
            .WithMetadata(TenantlessEndpointMetadata.Instance)
            .WithoutRequestBody()
            .WithTags("jobs")
            .Produces<HostedJobClaimDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .WithSummary("Lease the oldest queued hosted job to Evidgate's hosted worker");

    internal static async Task<Result<HostedJobClaimDto>> ClaimAsync(
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IOptions<HostedRunOptions> options,
        HostedClaimDispatcher dispatcher,
        ILoggerFactory loggers,
        CancellationToken cancellationToken)
    {
        // Checked before the tenantless read: no other caller gets as far as learning that a job waits.
        if (principals.Current is not { Kind: PrincipalKind.HostedWorker, CredentialId: { } credential }
            || !Guid.TryParse(credential, out var workerId))
        {
            return Result.Failure<HostedJobClaimDto>(
                principals.Current is null ? OrchestratorEndpoints.Unauthenticated : JobRules.NotAHostedWorker);
        }

        var key = OrchestratorEndpoints.IdempotencyKey(context);
        if (IdempotencyKeyRules.Refusal(key) is { } refusal)
        {
            return Result.Failure<HostedJobClaimDto>(refusal);
        }

        context.Response.Headers.CacheControl = "no-store";
        var started = Stopwatch.GetTimestamp();
        Result<HostedJobClaimDto> answer;
        if (options.Value.AdmissionEnabled)
        {
            answer = await dispatcher.ClaimAsync(workerId, key!, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var logger = loggers.CreateLogger(typeof(HostedClaimEndpoints).FullName!);
            LogAdmissionOff(logger, workerId);
            answer = Result.Success(new HostedJobClaimDto(null));
        }

        if (answer.IsSuccess)
        {
            EvidgateTelemetry.RecordJobClaim(answer.Value.Job is not null, Stopwatch.GetElapsedTime(started));
        }

        return answer;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Hosted worker {Worker} asked for a job while EVIDGATE:Hosted admission is off; none is handed out")]
    private static partial void LogAdmissionOff(ILogger logger, Guid worker);
}
