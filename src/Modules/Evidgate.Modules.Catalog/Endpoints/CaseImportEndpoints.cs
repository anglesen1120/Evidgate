using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Application.Commands;
using Evidgate.Modules.Catalog.Application.Queries;
using Evidgate.Modules.Catalog.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Evidgate.Modules.Catalog.Endpoints.CatalogRequestRules;

namespace Evidgate.Modules.Catalog.Endpoints;

/// <summary>The imported identity routes, mapped into the catalog group.</summary>
internal static class CaseImportEndpoints
{
    /// <summary>A 512-character suite and name with every character escaped still fit.</summary>
    private const int MaxCreateBodyBytes = 16 * 1024;

    private const int MaxResolveBodyBytes = 4 * 1024;

    private static readonly string[] CreateMembers = ["producer_id", "suite_key", "name", "case_id"];

    private static readonly string[] ResolveMembers = ["case_id", "action"];

    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Maps the imported identity routes into the given <c>/v1</c> group and returns it.</summary>
    /// <param name="group">The catalog group.</param>
    public static RouteGroupBuilder MapCaseImportEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/projects/{p}/case-import-mappings", ListAsync)
            .Produces<CaseImportMappingListResponse>(StatusCodes.Status200OK)
            .WithSummary("Cursor page of imported test identities by state (03)");

        group.MapPost("/projects/{p}/case-import-mappings", CreateAsync)
            .WithJsonBodyLimit()
            .Accepts<CreateCaseImportMappingRequest>("application/json")
            .Produces<CaseImportMappingDto>(StatusCodes.Status201Created)
            .Produces<CaseImportMappingDto>(StatusCodes.Status200OK)
            .WithSummary("Register an imported identity and bind it to a case (03)");

        group.MapPost("/case-import-mappings/{m}/resolve", ResolveAsync)
            .WithJsonBodyLimit()
            .Accepts<ResolveCaseImportMappingRequest>("application/json")
            .Produces<CaseImportMappingDto>(StatusCodes.Status200OK)
            .WithSummary("Bind a pending identity to a case, or dismiss it (03)");

        return group;
    }

    private static async Task<Result<CaseImportMappingListResponse>> ListAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (CatalogRequestRules.Limit(context.Request.Query["limit"], CatalogEndpoints.DefaultLimit, CatalogEndpoints.MaxLimit, out var limit) is { } error)
        {
            return Result.Failure<CaseImportMappingListResponse>(error);
        }

        var state = context.Request.Query["state"].ToString();
        var cursor = context.Request.Query["cursor"].ToString();

        return await mediator.Send(
            new ListCaseImportMappingsQuery(p, string.IsNullOrEmpty(state) ? null : state, string.IsNullOrEmpty(cursor) ? null : cursor, limit),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<CaseImportMappingDto>> CreateAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var (body, readError) = await CatalogRequestRules.ReadAuthenticatedJsonAsync(context, principals, MaxCreateBodyBytes, cancellationToken).ConfigureAwait(false);
        var (request, error) = Shape<CreateCaseImportMappingRequest>(body, readError, CreateMembers);
        if (error is not null)
        {
            return Result.Failure<CaseImportMappingDto>(error);
        }

        var mapping = new CreateCaseImportMappingRequest(
            request!.ProducerId ?? string.Empty,
            request.SuiteKey ?? string.Empty,
            request.Name ?? string.Empty,
            request.CaseId);
        return await mediator.Send(new CreateCaseImportMappingCommand(p, mapping, IdempotencyKey(context)), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<CaseImportMappingDto>> ResolveAsync(
        Guid m,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var (body, readError) = await CatalogRequestRules.ReadAuthenticatedJsonAsync(context, principals, MaxResolveBodyBytes, cancellationToken).ConfigureAwait(false);
        var (request, error) = Shape<ResolveCaseImportMappingRequest>(body, readError, ResolveMembers);
        if (error is not null)
        {
            return Result.Failure<CaseImportMappingDto>(error);
        }

        return await mediator.Send(new ResolveCaseImportMappingCommand(m, request!, IdempotencyKey(context)), cancellationToken).ConfigureAwait(false);
    }

    private static (T? Request, Error? Error) Shape<T>(JsonElement body, Error? readError, string[] members)
        where T : class
    {
        if ((readError ?? CatalogRequestRules.UnknownMember(body, members, "a case import mapping")) is { } error)
        {
            return (null, error);
        }

        try
        {
            return (body.Deserialize<T>(RequestJson), null);
        }
        catch (JsonException)
        {
            return (null, Error.Invalid("the body does not match the mapping shape"));
        }
    }
}
