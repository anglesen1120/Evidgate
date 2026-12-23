using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.Inputs;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>
/// The authoring requirement-attachment routes: upload policy, upload URL, complete and read. A signed-in
/// member uploads a requirement document or image to a project with no run; the handler path is the same artifact
/// pipeline the producer route uses (kind policy, checksum, quarantine staging key, verification at completion), so
/// a requirement input is evidence of the project and never of a run. The upload-url body is bounded by
/// <see cref="UploadUrlLimits.MaxBodyBytes"/> before it is deserialised, like the producer upload-url route.
/// </summary>
public static class AuthoringInputEndpoints
{
    /// <summary>Maps the routes and returns the <c>/v1</c> group so the host can apply its filters.</summary>
    public static RouteGroupBuilder MapAuthoringInputEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("authoring");

        group.MapGet("/projects/{p:guid}/authoring/inputs/upload-policy", GetUploadPolicyAsync)
            .Produces<AuthoringInputUploadPolicy>(StatusCodes.Status200OK)
            .WithSummary("Read the size and type limits of a project's requirement attachments");

        group.MapPost("/projects/{p:guid}/authoring/inputs/upload-url", RequestUploadUrlAsync)
            .WithBodyLimit(UploadUrlLimits.MaxBodyBytes)
            .Produces<UploadUrlResponse>(StatusCodes.Status200OK)
            .WithSummary("Request a presigned upload URL for a requirement document or image");

        group.MapPost("/projects/{p:guid}/authoring/inputs/{a:guid}/complete", CompleteInputAsync)
            .WithoutRequestBody()
            .Produces<CompleteResponse>(StatusCodes.Status200OK)
            .WithSummary("Verify one uploaded requirement attachment and complete its upload");

        group.MapGet("/projects/{p:guid}/authoring/inputs/{a:guid}", GetInputAsync)
            .Produces<AuthoringInputView>(StatusCodes.Status200OK)
            .WithSummary("Read the upload and scan state of one requirement attachment");

        return group;
    }

    /// <summary>
    /// <c>GET /v1/projects/{p}/authoring/inputs/upload-policy</c>: the effective limits of the two requirement kinds.
    /// </summary>
    /// <param name="p">The project the path names.</param>
    /// <param name="context">The request, for the tenant guard.</param>
    /// <param name="mediator">Dispatches the read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    private static ValueTask<Result<AuthoringInputUploadPolicy>> GetUploadPolicyAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return mediator.Send(new GetAuthoringInputUploadPolicy(p), cancellationToken);
    }

    /// <summary>
    /// <c>POST /v1/projects/{p}/authoring/inputs/upload-url</c>: reads the capped body and dispatches the mint.
    /// </summary>
    /// <param name="p">The project the path names.</param>
    /// <param name="context">The request, for the body and the <c>Idempotency-Key</c>.</param>
    /// <param name="mediator">Dispatches the mint.</param>
    /// <param name="cancellationToken">Cancels the read and the command.</param>
    private static async Task<Result<UploadUrlResponse>> RequestUploadUrlAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        var principal = CallerOf(context);

        if (context.Request.ContentLength is { } declared && declared > UploadUrlLimits.MaxBodyBytes)
        {
            return Result.Failure<UploadUrlResponse>(CappedRequestBody.TooLarge);
        }

        AuthoringInputUploadRequest? request;
        var body = context.Request.Body;
        try
        {
            context.Request.Body = new CappedBodyStream(body, UploadUrlLimits.MaxBodyBytes);
            request = await context.Request.ReadFromJsonAsync<AuthoringInputUploadRequest>(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BadHttpRequestException exception)
        {
            return Result.Failure<UploadUrlResponse>(CappedRequestBody.Unreadable(exception));
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Result.Failure<UploadUrlResponse>(Error.BadRequest("the request body is not valid JSON"));
        }
        finally
        {
            context.Request.Body = body;
        }

        if (request is null)
        {
            return Result.Failure<UploadUrlResponse>(Error.BadRequest("the request body is required"));
        }

        return await mediator.Send(
            new RequestAuthoringInputUploadUrl(
                p,
                request.Kind,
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
    /// <c>POST /v1/projects/{p}/authoring/inputs/{a}/complete</c>: the <c>Idempotency-Key</c> shape is validated
    /// before the verifier's permission read and storage <c>HEAD</c>/copy, then the verifier derives the verdict for
    /// the member's own run-less row of this project and the writer command commits it.
    /// </summary>
    /// <param name="p">The project the path names.</param>
    /// <param name="a">The artifact the path names.</param>
    /// <param name="context">The request, for the <c>Idempotency-Key</c> header and the verifier.</param>
    /// <param name="mediator">Dispatches the writer command.</param>
    /// <param name="cancellationToken">Cancels the verification and the command.</param>
    private static async Task<Result<CompleteResponse>> CompleteInputAsync(
        Guid p,
        Guid a,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        var principal = CallerOf(context);

        if (EvidenceEndpoints.IdempotencyKeyError(context) is { } keyError)
        {
            return Result.Failure<CompleteResponse>(keyError);
        }

        var verifier = context.RequestServices.GetRequiredService<ArtifactCompletionVerifier>();
        var verdict = await verifier.VerifyInputAsync(p, a, principal, cancellationToken).ConfigureAwait(false);
        if (!verdict.IsSuccess)
        {
            return Result.Failure<CompleteResponse>(verdict.Error!);
        }

        return await mediator.Send(
            new CompleteAuthoringInput(
                p,
                a,
                verdict.Value,
                principal.UserId,
                principal.CredentialId,
                EvidenceEndpoints.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /v1/projects/{p}/authoring/inputs/{a}</c>: the upload and scan state of one requirement attachment.
    /// </summary>
    /// <param name="p">The project the path names.</param>
    /// <param name="a">The artifact the path names.</param>
    /// <param name="context">The request, for the <c>Cache-Control</c> header.</param>
    /// <param name="mediator">Dispatches the read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    private static ValueTask<Result<AuthoringInputView>> GetInputAsync(
        Guid p,
        Guid a,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        context.Response.Headers.CacheControl = "no-store";
        return mediator.Send(new GetAuthoringInput(p, a), cancellationToken);
    }

    // The guard has proven a principal, so the lookup only narrows the type.
    private static IRequestPrincipal CallerOf(HttpContext context) =>
        context.RequestServices.GetRequiredService<IRequestPrincipalAccessor>().Current
        ?? throw new TenantContextMissingException();
}

/// <summary>200 body of <c>GET /v1/projects/{p}/authoring/inputs/upload-policy</c>: the effective limits per kind.</summary>
/// <param name="Kinds">One entry per requirement kind, in contract order.</param>
public sealed record AuthoringInputUploadPolicy(
    [property: JsonPropertyName("kinds")] IReadOnlyList<AuthoringInputUploadPolicyKind> Kinds);

/// <summary>One requirement kind's effective upload limits.</summary>
/// <param name="Kind"><c>requirement_document</c> or <c>requirement_image</c>.</param>
/// <param name="Enabled">True when the project captures the kind.</param>
/// <param name="MaxBytes">The largest accepted declared size.</param>
/// <param name="MediaTypes">The accepted media types.</param>
public sealed record AuthoringInputUploadPolicyKind(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("max_bytes")] long MaxBytes,
    [property: JsonPropertyName("media_types")] IReadOnlyList<string> MediaTypes);

/// <summary>The body of <c>POST /v1/projects/{p}/authoring/inputs/upload-url</c>.</summary>
/// <param name="Kind"><c>requirement_document</c> or <c>requirement_image</c>.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="Bytes">The declared size in bytes.</param>
/// <param name="Sha256">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="FileName">The optional file name; stored as data only.</param>
public sealed record AuthoringInputUploadRequest(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("file_name")] string? FileName = null);

/// <summary>200 body of <c>GET /v1/projects/{p}/authoring/inputs/{a}</c>: the attachment state without its content.</summary>
/// <param name="ArtifactId">The artifact id.</param>
/// <param name="Kind">The requirement kind.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="FileName">The cleaned file name, or null.</param>
/// <param name="Bytes">The declared or verified size, or null.</param>
/// <param name="State">The lifecycle state.</param>
/// <param name="ScanState">The masking-scan state, or null.</param>
/// <param name="FailureCode">A rejection reason, or null.</param>
/// <param name="CreatedAt">When the row was created.</param>
public sealed record AuthoringInputView(
    [property: JsonPropertyName("artifact_id")] Guid ArtifactId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("file_name")] string? FileName,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("scan_state")] string? ScanState,
    [property: JsonPropertyName("failure_code")] string? FailureCode,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt);
