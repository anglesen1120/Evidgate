using System.Text.Json;
using Evidgate.Api.OperatorIngress;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Tenancy.Application.Queries;
using Evidgate.Modules.Tenancy.Contracts;
using Mediator;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// Support access on the operator origin: file a request, read your own, and the reads a tenant-approved grant
/// opens. Like every operator route they are excluded from the served OpenAPI document.
/// </summary>
internal static class SupportOperatorEndpoints
{
    /// <summary>Maps the support routes on the operator ingress.</summary>
    internal static void MapSupportOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var requests = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();

        requests.MapPost("/support-grants", FileAsync)
            .WithMetadata(new RequestBodyLimitMetadata(16 * 1024, SchemaKey: null, HandlerOwned: false));
        requests.MapGet("/support-grants/mine", ListMineAsync);
        requests.MapPost("/support-grants/{id:guid}/relinquish", RelinquishAsync).WithoutRequestBody();

        var tenant = app.MapGroup($"/internal/operator/orgs/{{{SupportOperatorRoutes.OrgParameter}:guid}}")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.TenantScoped)
            .AddEndpointFilter<ResultEndpointFilter>()
            .AddEndpointFilter<OperatorGrantFilter>();

        tenant.MapGet("/projects", ListProjectsAsync)
            .RequireOperatorGrant(Permissions.Project.Read, "organization");
    }

    private static async Task<Result<SupportGrantFiled>> FileAsync(HttpContext context, SupportGrantRequests requests)
    {
        // Read here rather than bound, so nothing of an unauthenticated caller's body is ever parsed.
        SupportGrantRequestBody? body = null;
        if (context.Request.HasJsonContentType())
        {
            try
            {
                body = await context.Request.ReadFromJsonAsync<SupportGrantRequestBody>(context.RequestAborted)
                    .ConfigureAwait(false);
            }
            catch (JsonException)
            {
                body = null;
            }
        }

        return body is null
            ? Result.Failure<SupportGrantFiled>(Error.BadRequest(
                "the request body must be a JSON object", [new ErrorDetail("body", "invalid_json")]))
            : await requests
                .FileAsync(context, body, EdgeInputs.IdempotencyKey(context), context.RequestAborted)
                .ConfigureAwait(false);
    }

    private static async Task<Result<SupportGrantRelinquished>> RelinquishAsync(
        Guid id, HttpContext context, SupportGrantRelinquish relinquish, CancellationToken cancellationToken) =>
        await relinquish.RelinquishAsync(context, id, cancellationToken).ConfigureAwait(false);

    private static async Task<Result<SupportGrantList>> ListMineAsync(HttpContext context, SupportGrantRequests requests) =>
        EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error
            ? Result.Failure<SupportGrantList>(error)
            : await requests
                .ListMineAsync(context, EdgeInputs.Cursor(context), limit, context.RequestAborted)
                .ConfigureAwait(false);

    private static async Task<Result<ProjectListResponse>> ListProjectsAsync(
        Guid o, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error
            ? Result.Failure<ProjectListResponse>(error)
            : await mediator
                .Send(new ListProjectsQuery(o, EdgeInputs.Cursor(context), limit), cancellationToken)
                .ConfigureAwait(false);
}
