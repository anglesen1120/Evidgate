using System.Globalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Domain;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The six role profile routes: create and save, the paged profile list and version timeline, one profile
/// version with its ETag, and the closed prompt template catalogue.
/// </summary>
/// <remarks>
/// The profile routes sit under <c>/v1/projects/{p}/role-profiles</c> and the catalogue under
/// <c>/v1/role-prompt-templates</c>, both on the <c>/v1</c> group the authoring module returns. Authorization,
/// tenant resolution and idempotency are the C2 pipeline's; the delegates only guard the request, parse the
/// edge query or body parameters, send one mediator message and write the version ETag.
/// </remarks>
internal static class RoleProfileEndpoints
{
    /// <summary>Maps the role profile and template routes onto the module's <c>/v1</c> group.</summary>
    /// <param name="routes">The <c>/v1</c> group the authoring module already created.</param>
    internal static void MapRoleProfileEndpoints(RouteGroupBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var profiles = routes.MapGroup("/projects/{p}/role-profiles").WithTags("role-profiles");

        profiles.MapGet(string.Empty, ListAsync)
            .Produces<RoleProfileListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of the project's custom role profiles, newest first");

        // The bodiless `.Produces(200)` replaces the response ASP.NET infers from the `Result<T>` return type, so the
        // wrapper's schemas never reach the served OpenAPI document.
        profiles.MapPost(string.Empty, CreateAsync)
            .WithJsonBodyLimit()
            .Produces<RoleProfileReceipt>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Create a custom role profile from content or a seed clone");

        profiles.MapGet("/{id:guid}", GetAsync)
            .Produces<RoleProfile>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("One role profile version, or the head, with its version ETag");

        profiles.MapPut("/{id:guid}", SaveAsync)
            .WithJsonBodyLimit()
            .Produces<RoleProfileReceipt>(StatusCodes.Status201Created)
            .Produces<RoleProfileReceipt>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Append one role profile version (If-Match + Idempotency-Key)");

        profiles.MapGet("/{id:guid}/versions", ListVersionsAsync)
            .Produces<RoleProfileVersionListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of one profile's version summaries, newest first");

        routes.MapGet("/role-prompt-templates", ListTemplatesAsync)
            .Produces<RolePromptTemplateListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Keyset page of the platform's closed role prompt template catalogue");
    }

    private static async Task<Result<RoleProfileListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);

        return await mediator.Send(
            new ListRoleProfilesQuery(
                p,
                AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<RoleProfileReceipt>> CreateAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (request, payloadError) = await RoleProfilePayload.ReadCreateAsync(context, cancellationToken).ConfigureAwait(false);
        if (payloadError is not null || request is null)
        {
            return Result.Failure<RoleProfileReceipt>(payloadError!);
        }

        var result = await mediator.Send(
            new CreateRoleProfileCommand(
                p,
                request.Content,
                request.CloneSeedId,
                request.CloneSeedVersion,
                request.Reason,
                AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.VersionNo);
        }

        return result;
    }

    private static async Task<Result<RoleProfile>> GetAsync(
        Guid p,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        int? versionNo = null;
        Error? requestError = null;
        var rawVersion = AuthoringEndpointSupport.Blank(context.Request.Query["version_no"]);

        if (rawVersion is not null)
        {
            if (int.TryParse(rawVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 1)
            {
                versionNo = parsed;
            }
            else
            {
                requestError = Error.Invalid(
                    "version_no must be a positive integer",
                    [new ErrorDetail("/version_no", "invalid")]);
            }
        }

        var result = await mediator
            .Send(new GetRoleProfileQuery(p, id, versionNo, requestError), cancellationToken)
            .ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.VersionNo);
        }

        return result;
    }

    private static async Task<Result<RoleProfileReceipt>> SaveAsync(
        Guid p,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (request, payloadError) = await RoleProfilePayload.ReadSaveAsync(context, cancellationToken).ConfigureAwait(false);
        if (payloadError is not null || request is null)
        {
            return Result.Failure<RoleProfileReceipt>(payloadError!);
        }

        var result = await mediator.Send(
            new SaveRoleProfileCommand(
                p,
                id,
                request.Content,
                request.Retired,
                request.Reason,
                request.IfMatchVersion,
                AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            AuthoringEndpointSupport.SetVersionETag(context, result.Value.VersionNo);
        }

        return result;
    }

    private static async Task<Result<RoleProfileVersionListResponse>> ListVersionsAsync(
        Guid p,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);

        return await mediator.Send(
            new ListRoleProfileVersionsQuery(
                p,
                id,
                AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<RolePromptTemplateListResponse>> ListTemplatesAsync(
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var requestError = AuthoringEndpointSupport.LimitError(context.Request.Query["limit"], out var limit);
        var locale = AuthoringEndpointSupport.Blank(context.Request.Query["locale"]);
        var outputKind = AuthoringEndpointSupport.Blank(context.Request.Query["output_kind"]);

        if (requestError is null && locale is not null && !RoleProfileText.IsSupportedLanguage(locale))
        {
            requestError = Error.Invalid(
                "locale must be one of the supported languages",
                [new ErrorDetail("/locale", "not_allowed_value")]);
        }

        if (requestError is null && outputKind is not null && !RoleProfileText.IsSupportedOutputKind(outputKind))
        {
            requestError = Error.Invalid(
                "output_kind must be one of the supported output kinds",
                [new ErrorDetail("/output_kind", "not_allowed_value")]);
        }

        return await mediator.Send(
            new ListRolePromptTemplatesQuery(
                locale,
                outputKind,
                AuthoringEndpointSupport.Blank(context.Request.Query["cursor"]),
                limit,
                requestError),
            cancellationToken).ConfigureAwait(false);
    }
}
