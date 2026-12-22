using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>Cancels one generation of the project (<c>POST …/authoring/generations/{g}/cancel</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="GenerationId">The generation from the route.</param>
/// <param name="IdempotencyKey">The client's idempotency key.</param>
internal sealed record CancelGenerationCommand(
    Guid ProjectId,
    Guid GenerationId,
    string IdempotencyKey) : ICommand<Result<CancelGenerationResponse>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CancelGenerationCommand"/>: the row is locked, a queued row becomes canceled at zero cost, a
/// running row becomes canceled with its cost left for the run to record, and a terminal row answers changed false.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="audit">The audit trail; one entry per cancel that changed the row.</param>
/// <param name="clock">The clock the finish instant is read from.</param>
[AuditedAction("authoring.generation.cancel")]
[Permission(Permissions.Authoring.Generate)]
internal sealed class CancelGenerationCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit,
    TimeProvider clock) : ICommandHandler<CancelGenerationCommand, Result<CancelGenerationResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CancelGenerationResponse>> Handle(
        CancelGenerationCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CancelGenerationCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<CancelGenerationResponse>(refusal);
        }

        var orgId = scopes.Require().OrgId;

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            var state = await db.QuerySingleOrDefaultAsync<string>(
                AuthoringGenerationQuerySql.LockForCancel,
                new { org_id = orgId, project_id = command.ProjectId, id = command.GenerationId },
                cancellationToken).ConfigureAwait(false);
            if (state is null)
            {
                return Result.Failure<CancelGenerationResponse>(
                    AuthoringErrors.NotFound("the generation does not exist in this project"));
            }

            if (state is not ("queued" or "running"))
            {
                audit.Suppress();
                return Result.Success(new CancelGenerationResponse(state, false));
            }

            var sql = state == "queued"
                ? AuthoringGenerationQuerySql.CancelQueued
                : AuthoringGenerationQuerySql.CancelRunning;
            await db.ExecuteAsync(
                sql,
                new { org_id = orgId, id = command.GenerationId, now = clock.GetUtcNow() },
                cancellationToken).ConfigureAwait(false);

            audit.Describe(new AuditObject(
                "authoring_generation",
                command.GenerationId.ToString("D"),
                Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = "canceled" },
                ProjectId: command.ProjectId));

            return Result.Success(new CancelGenerationResponse("canceled", true));
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<CancelGenerationResponse>(AuthoringErrors.Unavailable());
        }
    }
}
