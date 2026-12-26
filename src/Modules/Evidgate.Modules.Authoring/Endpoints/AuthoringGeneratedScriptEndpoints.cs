using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The generated script routes under <c>/v1/projects/{p}/generated-scripts</c>: the generation context, register, the
/// keyset list and the detail. The project in the path is the addressed project; the C2 pipeline decides permission,
/// tenant and idempotency before a handler runs, and the host filter renders the 00 §9.2 envelope.
/// </summary>
internal static class AuthoringGeneratedScriptEndpoints
{
    /// <summary>The register body cap: the schema's <c>x-max-bytes</c>.</summary>
    internal const int RegisterBodyCap = 1024 * 1024;

    /// <summary>The approve body cap: one hash, so a few KiB is already generous.</summary>
    internal const int ApproveBodyCap = 4 * 1024;

    /// <summary>The list default of the generated script page.</summary>
    internal const int DefaultListLimit = 20;

    /// <summary>The list bound of the generated script page.</summary>
    internal const int MaxListLimit = 100;

    internal static void MapAuthoringGeneratedScriptEndpoints(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapPost("/projects/{p}/generated-scripts/context", ContextAsync)
            .WithJsonBodyLimit()
            .AllowApiTokenWrite()
            .Accepts<ScriptGenerationContextRequest>("application/json")
            .Produces<ScriptGenerationContextResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Resolve the approved case, the approved environment and the exploration caps for a generation session");

        group.MapPost("/projects/{p}/generated-scripts", RegisterAsync)
            .WithJsonBodyLimit()
            .AllowApiTokenWrite()
            .Accepts<RegisterGeneratedScriptRequest>("application/json")
            .Produces<RegisterGeneratedScriptResponse>(StatusCodes.Status201Created)
            .Produces<RegisterGeneratedScriptResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Register one generated script with its step bindings as a draft");

        group.MapGet("/projects/{p}/generated-scripts", ListAsync)
            .Produces<GeneratedScriptListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of the project's generated scripts, newest first");

        group.MapGet("/projects/{p}/generated-scripts/{s}", DetailAsync)
            .Produces<GeneratedScriptDetailDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("One generated script with its step bindings and an ETag");

        group.MapGet("/projects/{p}/generated-scripts/{s}/content", ContentAsync)
            .DenyApiToken()
            .Produces<GeneratedScriptContentDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("The stored text of one generated script, never cached, with an ETag");

        group.MapGet("/projects/{p}/generated-scripts/{s}/revision", RevisionAsync)
            .AllowHostedJob()
            .Produces(StatusCodes.Status409Conflict)
            .Produces<ApprovedScriptRevisionDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("The approved revision of one generated script, never cached");

        group.MapPost("/projects/{p}/generated-scripts/{s}/approve", ApproveAsync)
            .WithBodyLimit(ApproveBodyCap, handlerRefusesFirst: true)
            .Accepts<ApproveGeneratedScriptRequest>("application/json")
            .Produces<ApproveGeneratedScriptResponse>(StatusCodes.Status201Created)
            .Produces<ApproveGeneratedScriptResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Approve the stored script as an immutable revision a run can pin");

        group.MapPost("/projects/{p}/generated-scripts/{s}/stability-check", StabilityCheckAsync)
            .WithBodyLimit(ApproveBodyCap, handlerRefusesFirst: true)
            .Accepts<object>("application/json")
            .Produces<ScriptStabilityCheckResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Recompute one script's stability from its finished runs");

        group.MapPost("/projects/{p}/generated-scripts/{s}/activate", ActivateAsync)
            .WithBodyLimit(ApproveBodyCap, handlerRefusesFirst: true)
            .Accepts<object>("application/json")
            .Produces<ScriptStateResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Make an approved script active on its green runs");

        group.MapPost("/projects/{p}/generated-scripts/{s}/retire", RetireAsync)
            .WithBodyLimit(ApproveBodyCap, handlerRefusesFirst: true)
            .Accepts<RetireGeneratedScriptRequest>("application/json")
            .Produces<ScriptStateResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Retire a flaky script for good");
    }

    private static async Task<Result<ScriptGenerationContextResponse>> ContextAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport.ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<ScriptGenerationContextResponse>(readError);
        }

        var result = await mediator.Send(new ResolveScriptGenerationContextCommand(p, body), cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            // The body carries step text, so no intermediary may cache it.
            context.Response.Headers.CacheControl = "no-store";
        }

        return result;
    }

    private static async Task<Result<RegisterGeneratedScriptResponse>> RegisterAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, RegisterBodyCap, cancellationToken)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<RegisterGeneratedScriptResponse>(readError);
        }

        return await mediator.Send(
            new RegisterGeneratedScriptCommand(p, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<GeneratedScriptListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        Guid? caseId = null;
        var requestError = AuthoringEndpointSupport.LimitError(
            context.Request.Query["limit"],
            out var limit,
            DefaultListLimit,
            MaxListLimit);
        var rawCase = AuthoringEndpointSupport.Blank(context.Request.Query["case"]);
        if (requestError is null && rawCase is not null)
        {
            if (AuthoringEndpointSupport.TryParseGuid(rawCase, out var parsedCase))
            {
                caseId = parsedCase;
            }
            else
            {
                requestError = Error.Invalid("case must be a uuid", [new ErrorDetail("/case", "value_invalid")]);
            }
        }

        return await mediator.Send(
            new ListGeneratedScriptsQuery(
                p,
                AuthoringEndpointSupport.Blank(context.Request.Query["state"]),
                caseId,
                AuthoringEndpointSupport.Blank(context.Request.Query["revision_state"]),
                AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<GeneratedScriptDetailDto>> DetailAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var result = await mediator.Send(new GetGeneratedScriptQuery(p, s), cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.Version);
        }

        return result;
    }

    private static async Task<Result<GeneratedScriptContentDto>> ContentAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var result = await mediator.Send(new GetGeneratedScriptContentQuery(p, s), cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            // The body is script text, so no intermediary may cache it.
            context.Response.Headers.CacheControl = "no-store";
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.Version);
        }

        return result;
    }

    private static async Task<Result<ApprovedScriptRevisionDto>> RevisionAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var result = await mediator.Send(new GetApprovedScriptRevisionQuery(p, s), cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            // The body is script text, so no intermediary may cache it.
            context.Response.Headers.CacheControl = "no-store";
        }

        return result;
    }

    private static async Task<Result<ApproveGeneratedScriptResponse>> ApproveAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport.ReadBodyAsync(context, ApproveBodyCap, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(readError);
        }

        return await mediator.Send(
            new ApproveGeneratedScriptCommand(
                p,
                s,
                context.Request.Headers.IfMatch.ToString(),
                body,
                AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ScriptStabilityCheckResponse>> StabilityCheckAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport.ReadBodyAsync(context, ApproveBodyCap, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<ScriptStabilityCheckResponse>(readError);
        }

        return await mediator.Send(
            new CheckScriptStabilityCommand(p, s, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ScriptStateResponse>> ActivateAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport.ReadBodyAsync(context, ApproveBodyCap, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<ScriptStateResponse>(readError);
        }

        return await mediator.Send(
            new ActivateGeneratedScriptCommand(
                p,
                s,
                context.Request.Headers.IfMatch.ToString(),
                body,
                AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<ScriptStateResponse>> RetireAsync(
        Guid p,
        Guid s,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, readError) = await AuthoringEndpointSupport.ReadBodyAsync(context, ApproveBodyCap, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Result.Failure<ScriptStateResponse>(readError);
        }

        return await mediator.Send(
            new RetireGeneratedScriptCommand(p, s, body, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }
}
