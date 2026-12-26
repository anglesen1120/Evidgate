using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using System.Security.Claims;
using Evidgate.Api.OperatorIngress;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// The operator-ingress endpoints: dead-letter
/// listing and replay live under <c>/internal/operator/*</c>, guarded by
/// <see cref="IOperatorGate"/> and excluded from the served OpenAPI document
/// — the same posture <c>/internal/health/*</c> and
/// <c>/internal/health</c> already take. No <c>/v1</c> mount exists: the operator
/// surface is not a tenant contract.
/// </summary>
/// <remarks>
/// The handlers call the queue services directly rather than going through the
/// Mediator C2 pipeline, because that pipeline's tenant stage is entered by a tenant
/// principal and this surface is admitted by the operator gate. Each route names its org
/// as a required <c>org_id</c> parameter, and the queue service opens that org's tenant
/// transaction around the owner <c>SECURITY DEFINER</c> function, which reads the org from
/// <c>evidgate.current_org_id()</c> rather than from a caller-supplied filter. Replay is
/// naturally idempotent through the row's <c>state = 'dead_letter'</c> guard, so neither
/// route needs an <c>Idempotency-Key</c>.
/// </remarks>
public static class OperatorEndpoints
{
    /// <summary>Maps the operator endpoints on the operator ingress, excluded from the OpenAPI document.</summary>
    public static void MapOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Group-level: the ingress middleware admits the caller, then ResultEndpointFilter
        // renders the outcome. ExcludeFromDescription on the group (mirroring the
        // InternalEndpoints posture) keeps every route off the served document.
        var group = app.MapGroup("/internal/operator/tasks")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.TenantScoped)
            .AddEndpointFilter<ResultEndpointFilter>();

        group.MapGetRuntimeBound("/dead-letter", ListDeadLetterAsync);
        group.MapPostRuntimeBound("/dead-letter/{id:guid}/replay", ReplayDeadLetterAsync)
            .WithoutRequestBody();

        // The AI settings view, its daily ceiling and the platform-wide healing switch.
        app.MapAiSettingsOperatorEndpoints();

        // The billing operator's audited reads (the invoice statement and its reconciliation). Same gate and
        // envelope, same exclusion from the served document; the routes own the org segment because an operator read
        // is not scoped to one tenant by the request pipeline.
        app.MapUsageOperatorEndpoints();
        app.MapGateMetricOperatorEndpoints();

        // The dead-letter replay of outbound webhook deliveries, same gate and envelope.
        app.MapWebhookOperatorEndpoints();

        app.MapOperatorSessionEndpoints();
        app.MapOperatorConsoleEndpoints();

        // Live platform settings: reads for any signed-in operator, publish for registered groups only.
        app.MapPlatformSettingsOperatorEndpoints();

        // The operator's mail test: ask for one send under the mail settings revision and read its outcome.
        app.MapMailDiagnosticOperatorEndpoints();
        // The plan catalogue, and an organization's plan assignment under a billing grant.
        app.MapPlanOperatorEndpoints();

        // Cutting off every agent identity of one organization.
        app.MapServiceIdentityOperatorEndpoints();

        // Asking for a new evaluation of one run's frozen evidence.
        app.MapReevaluationOperatorEndpoints();
        // Evidgate's own hosted workers: create, list, revoke.
        app.MapHostedWorkerOperatorEndpoints();
        app.MapHostedExecutionOperatorEndpoints();
        // Opening and shutting self sign-up, with its two ceilings.
        app.MapSignUpOperatorEndpoints();

        // Grant requests, and the tenant reads a tenant-approved grant opens.
        app.MapSupportOperatorEndpoints();

        // The organization directory, and one organization's usage totals under a grant.
        app.MapTenantDirectoryOperatorEndpoints();
    }

    /// <summary>
    /// Registers the operator surface: the two task services plus the
    /// real staff-session <see cref="IOperatorGate"/>; tests substitute a
    /// permitting double through the same seam.
    /// </summary>
    public static IServiceCollection AddOperatorEndpoints(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IOperatorGate, StaffSessionOperatorGate>();
        services.AddSingleton<ListDeadLetterTasksQuery>();
        services.AddSingleton<ReplayDeadLetterTask>();

        return services;
    }

    /// <summary>
    /// <c>GET /internal/operator/tasks/dead-letter?org_id=&amp;queue=&amp;cursor=&amp;limit=</c>
    /// → the keyset page of one org's dead-lettered rows (ordering
    /// <c>(created_at, id)</c>, response <c>{ items, next_cursor }</c>).
    /// </summary>
    private static async Task<Result<DeadLetterTaskPage>> ListDeadLetterAsync(
        Guid? org_id,
        string? queue,
        string? cursor,
        string? limit,
        ListDeadLetterTasksQuery query,
        HttpContext context)
    {
        if (org_id is not { } orgId)
        {
            return Result.Failure<DeadLetterTaskPage>(Error.BadRequest(
                "org_id is required: an operator read of the dead-letter queue is scoped to one organization",
                [new ErrorDetail("org_id", "required")]));
        }

        var pageSize = ListDeadLetterTasksQuery.DefaultLimit;
        if (!string.IsNullOrEmpty(limit))
        {
            if (!int.TryParse(limit, out var parsed))
            {
                return Result.Failure<DeadLetterTaskPage>(Error.BadRequest(
                    "limit must be an integer",
                    [new ErrorDetail("limit", "integer")]));
            }

            pageSize = parsed;
        }

        DeadLetterTaskPage page;
        try
        {
            // An empty queue parameter means "no filter", not "match a queue
            // named ''" — a client rendering an unset filter must not see an
            // empty page while rows exist (QA-H defect H-3).
            page = await query.ExecuteAsync(
                orgId,
                string.IsNullOrEmpty(queue) ? null : queue,
                cursor,
                pageSize,
                context.RequestAborted);
        }
        catch (FormatException)
        {
            return Result.Failure<DeadLetterTaskPage>(Error.BadRequest(
                "the cursor is not a dead-letter continuation this endpoint produced",
                [new ErrorDetail("cursor", "invalid")]));
        }

        return Result.Success(page);
    }

    /// <summary>
    /// <c>POST /internal/operator/tasks/dead-letter/{id}/replay?org_id={o}</c> →
    /// <c>ReplayDeadLetterTask</c>: the guarded <c>state = 'dead_letter'</c>
    /// transition, mapped to 200 with the row's new state / 404
    /// <c>task_not_found</c> / 409 <c>task_not_dead_letter</c>. The acting
    /// operator is the audit row's actor, so a principal nobody can be held to is refused.
    /// </summary>
    private static async Task<Result<ReplayDeadLetterTaskResponse>> ReplayDeadLetterAsync(
        Guid id,
        Guid? org_id,
        ReplayDeadLetterTask replay,
        HttpContext context)
    {
        if (org_id is not { } orgId)
        {
            return Result.Failure<ReplayDeadLetterTaskResponse>(Error.BadRequest(
                "org_id is required: a replay is scoped to the organization that owns the task",
                [new ErrorDetail("org_id", "required")]));
        }

        if (context.User?.Identity?.IsAuthenticated != true)
        {
            return Result.Failure<ReplayDeadLetterTaskResponse>(new Error(
                ApiErrorCode.Unauthenticated,
                "the operator principal is not authenticated",
                StatusCodes.Status401Unauthorized));
        }

        var subject = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.User.FindFirstValue("sub");
        if (!Guid.TryParse(subject, out var actor))
        {
            return Result.Failure<ReplayDeadLetterTaskResponse>(Error.Forbidden(
                "the operator principal carries no user id, so the replay cannot be attributed"));
        }

        var outcome = await replay.ExecuteAsync(orgId, id, actor, context.RequestAborted);

        return outcome.Outcome switch
        {
            ReplayDeadLetterOutcome.Replayed => Result.Success(
                new ReplayDeadLetterTaskResponse(id, "queued", 0, outcome.AvailableAt!.Value)),
            ReplayDeadLetterOutcome.NotFound => Result.Failure<ReplayDeadLetterTaskResponse>(
                new Error(ApiErrorCode.TaskNotFound, "no task with that id exists", 404)),
            _ => Result.Failure<ReplayDeadLetterTaskResponse>(Error.Conflict(
                ApiErrorCode.TaskNotDeadLetter,
                "the task is not dead-lettered")),
        };
    }
}

/// <summary>
/// The 200 body of the replay endpoint (snake_case on the wire):
/// the row's id, its new <c>state</c>, the reset <c>attempts</c> and the
/// <c>available_at</c> the guarded update set.
/// </summary>
public sealed record ReplayDeadLetterTaskResponse(Guid Id, string State, int Attempts, DateTime AvailableAt);
