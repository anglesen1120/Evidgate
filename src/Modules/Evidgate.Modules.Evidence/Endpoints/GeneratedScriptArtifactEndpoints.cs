using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.ScriptArtifacts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>
/// The page file routes of a generated script: upload URL, complete and list. The uploads are open to a signed-in
/// member and a project API token, and follow the same artifact pipeline as the other member uploads (kind policy,
/// checksum, quarantine staging key, verification at completion). The upload-url body is bounded by
/// <see cref="UploadUrlLimits.MaxBodyBytes"/> before it is deserialised.
/// </summary>
public static class GeneratedScriptArtifactEndpoints
{
    private const string Route = "/projects/{p:guid}/generated-scripts/{s:guid}/artifacts";

    /// <summary>Maps the routes and returns the <c>/v1</c> group so the host can apply its filters.</summary>
    public static RouteGroupBuilder MapGeneratedScriptArtifactEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("authoring");

        group.MapPost(Route + "/upload-url", CreateUploadUrlAsync)
            .WithBodyLimit(UploadUrlLimits.MaxBodyBytes)
            .AllowApiTokenWrite()
            .Produces<UploadUrlResponse>(StatusCodes.Status200OK)
            .WithSummary("Request a presigned upload URL for a page file of a generated script");

        group.MapPost(Route + "/{a:guid}/complete", CompleteAsync)
            .WithoutRequestBody()
            .AllowApiTokenWrite()
            .Produces<CompleteResponse>(StatusCodes.Status200OK)
            .WithSummary("Verify an uploaded page file of a generated script");

        group.MapGet(Route, ListAsync)
            .Produces<GeneratedScriptArtifactList>(StatusCodes.Status200OK)
            .WithSummary("The stored page files of a generated script");

        return group;
    }

    private static async Task<Result<UploadUrlResponse>> CreateUploadUrlAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        var principal = AuthoringInputEndpoints.CallerOf(context);

        var (request, error) = await CappedRequestBody
            .ReadJsonAsync<GeneratedScriptArtifactUploadRequest>(context, UploadUrlLimits.MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (error is { } invalid)
        {
            return Result.Failure<UploadUrlResponse>(invalid);
        }

        return await mediator.Send(
            new RequestGeneratedScriptArtifactUploadUrl(
                p,
                s,
                request!.Kind,
                request.MediaType,
                request.Bytes,
                request.Sha256,
                request.StepNos,
                principal.UserId,
                principal.CredentialId,
                EvidenceEndpoints.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<CompleteResponse>> CompleteAsync(
        Guid p,
        Guid s,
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
        var verdict = await verifier.VerifyGeneratedScriptAsync(p, s, a, principal, cancellationToken).ConfigureAwait(false);
        if (!verdict.IsSuccess)
        {
            return Result.Failure<CompleteResponse>(verdict.Error!);
        }

        return await mediator.Send(
            new CompleteGeneratedScriptArtifact(
                p,
                s,
                a,
                verdict.Value,
                principal.UserId,
                principal.CredentialId,
                EvidenceEndpoints.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static ValueTask<Result<GeneratedScriptArtifactList>> ListAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return mediator.Send(new ListGeneratedScriptArtifacts(p, s), cancellationToken);
    }
}

/// <summary>The body of <c>POST /v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url</c>.</summary>
/// <param name="Kind">A page outline (<c>a11y_snapshot</c>) or a <c>screenshot</c>.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="Bytes">The declared size in bytes.</param>
/// <param name="Sha256">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="StepNos">The numbers of the script's steps bound on the page.</param>
public sealed record GeneratedScriptArtifactUploadRequest(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("step_nos")] int[] StepNos);

/// <summary>The page files of a generated script, ordered by first step number, kind and id.</summary>
/// <param name="Items">The files.</param>
public sealed record GeneratedScriptArtifactList(
    [property: JsonPropertyName("items")] GeneratedScriptArtifact[] Items);

/// <summary>One page file of a generated script, without anything that locates its bytes.</summary>
/// <param name="ArtifactId">The id the metadata and download routes take.</param>
/// <param name="Kind">The artifact kind.</param>
/// <param name="MediaType">The stored media type.</param>
/// <param name="Bytes">The stored length, or null when the content is gated.</param>
/// <param name="StepNos">The steps bound on the page.</param>
/// <param name="CreatedAt">When the row was created.</param>
/// <param name="State">The lifecycle state.</param>
/// <param name="ScanState">The secret-scan state.</param>
/// <param name="ContentGated">True when the caller may not open the file.</param>
/// <param name="UnavailableReason">Why the file offers no action, or null when it does.</param>
public sealed record GeneratedScriptArtifact(
    [property: JsonPropertyName("artifact_id")] Guid ArtifactId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("step_nos")] short[] StepNos,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("scan_state")] string? ScanState,
    [property: JsonPropertyName("content_gated")] bool ContentGated,
    [property: JsonPropertyName("unavailable_reason")] string? UnavailableReason);
