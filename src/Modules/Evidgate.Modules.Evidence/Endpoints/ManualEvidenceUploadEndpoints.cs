using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.ManualEvidence;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>
/// The manual result file routes: upload URL and complete. A signed-in member attaches a screenshot, video or
/// trace to one run case of an open manual run; the handler path is the same artifact pipeline the producer and
/// requirement-input routes use (kind policy, checksum, quarantine staging key, verification at completion). The
/// upload-url body is bounded by <see cref="UploadUrlLimits.MaxBodyBytes"/> before it is deserialised.
/// </summary>
public static class ManualEvidenceUploadEndpoints
{
    /// <summary>Maps the routes and returns the <c>/v1</c> group so the host can apply its filters.</summary>
    public static RouteGroupBuilder MapManualEvidenceUploadEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("authoring");

        group.MapPost("/manual-runs/{r:guid}/cases/{c:guid}/files/upload-url", CreateUploadUrlAsync)
            .WithBodyLimit(UploadUrlLimits.MaxBodyBytes)
            .Produces<UploadUrlResponse>(StatusCodes.Status200OK)
            .WithSummary("Request a presigned upload URL for a file that belongs to one case of an open manual run");

        group.MapPost("/manual-runs/{r:guid}/cases/{c:guid}/files/{a:guid}/complete", CompleteAsync)
            .WithoutRequestBody()
            .Produces<CompleteResponse>(StatusCodes.Status200OK)
            .WithSummary("Verify an uploaded file of a manual run case");

        return group;
    }

    /// <summary>
    /// <c>POST /v1/manual-runs/{r}/cases/{c}/files/upload-url</c>: reads the capped body and dispatches the mint.
    /// </summary>
    /// <param name="r">The manual run the path names.</param>
    /// <param name="c">The run case the path names.</param>
    /// <param name="context">The request, for the body and the <c>Idempotency-Key</c>.</param>
    /// <param name="mediator">Dispatches the mint.</param>
    /// <param name="cancellationToken">Cancels the read and the command.</param>
    private static async Task<Result<UploadUrlResponse>> CreateUploadUrlAsync(
        Guid r,
        Guid c,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        var principal = AuthoringInputEndpoints.CallerOf(context);

        var (request, error) = await CappedRequestBody
            .ReadJsonAsync<ManualEvidenceUploadRequest>(context, UploadUrlLimits.MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (error is { } invalid)
        {
            return Result.Failure<UploadUrlResponse>(invalid);
        }

        return await mediator.Send(
            new RequestManualEvidenceUploadUrl(
                r,
                c,
                request!.Kind,
                request.MediaType,
                request.Bytes,
                request.Sha256,
                request.FileName,
                principal.UserId,
                principal.CredentialId,
                EvidenceEndpoints.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /v1/manual-runs/{r}/cases/{c}/files/{a}/complete</c>: the <c>Idempotency-Key</c> shape is validated
    /// before the verifier's permission read and storage <c>HEAD</c>/copy, then the verifier derives the verdict for
    /// the member's own manual file of this run case and the writer command commits it.
    /// </summary>
    /// <param name="r">The manual run the path names.</param>
    /// <param name="c">The run case the path names.</param>
    /// <param name="a">The artifact the path names.</param>
    /// <param name="context">The request, for the <c>Idempotency-Key</c> header and the verifier.</param>
    /// <param name="mediator">Dispatches the writer command.</param>
    /// <param name="cancellationToken">Cancels the verification and the command.</param>
    private static async Task<Result<CompleteResponse>> CompleteAsync(
        Guid r,
        Guid c,
        Guid a,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        var principal = AuthoringInputEndpoints.CallerOf(context);

        if (EvidenceEndpoints.IdempotencyKeyError(context) is { } keyError)
        {
            return Result.Failure<CompleteResponse>(keyError);
        }

        var verifier = context.RequestServices.GetRequiredService<ArtifactCompletionVerifier>();
        var verdict = await verifier.VerifyManualAsync(r, c, a, principal, cancellationToken).ConfigureAwait(false);
        if (!verdict.IsSuccess)
        {
            return Result.Failure<CompleteResponse>(verdict.Error!);
        }

        return await mediator.Send(
            new CompleteManualEvidenceUpload(
                r,
                c,
                a,
                verdict.Value,
                principal.UserId,
                principal.CredentialId,
                EvidenceEndpoints.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The body of <c>POST /v1/manual-runs/{r}/cases/{c}/files/upload-url</c>.</summary>
/// <param name="Kind">A screenshot, video or trace.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="Bytes">The declared size in bytes.</param>
/// <param name="Sha256">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="FileName">The optional file name; stored as data only.</param>
public sealed record ManualEvidenceUploadRequest(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("file_name")] string? FileName = null);
