using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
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
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Orchestrator.Application.HostedOrigins;

/// <summary>List a project's live hosted origins (<c>GET /v1/projects/{p}/hosted-origins</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
internal sealed record ListHostedOriginsQuery(Guid ProjectId) : IQuery<Result<HostedOriginListDto>>;

/// <summary>Handler of <see cref="ListHostedOriginsQuery"/>: at most ten rows, oldest first.</summary>
[Permission(Permissions.Project.Read)]
internal sealed class ListHostedOriginsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<ListHostedOriginsQuery, Result<HostedOriginListDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HostedOriginListDto>> Handle(ListHostedOriginsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(ListHostedOriginsQuery));

        if (OrchestratorScope.Project(query.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<HostedOriginListDto>(mismatch);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.QuerySingleOrDefaultAsync<Guid?>(HostedOriginSql.ProjectExists, new { org_id = orgId, project_id = query.ProjectId }, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<HostedOriginListDto>(OrchestratorErrors.ProjectNotFound);
        }

        var rows = await db.QueryAsync<OriginRow>(HostedOriginSql.ListLive, new { org_id = orgId, project_id = query.ProjectId }, cancellationToken).ConfigureAwait(false);
        return Result.Success(new HostedOriginListDto([.. rows.Select(row => row.ToDto())]));
    }

    /// <summary>The stored columns of one live origin.</summary>
    private sealed class OriginRow
    {
        public Guid Id { get; set; }

        public string Host { get; set; } = string.Empty;

        public int Port { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public HostedOriginDto ToDto() => new(Id, new HostedOrigin(Host, Port).Render(), CreatedAt);
    }
}

/// <summary>
/// Add a hosted origin (<c>POST /v1/projects/{p}/hosted-origins</c>).
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The raw UTF-8 body, parsed and schema-checked after authorization.</param>
/// <param name="BodySha256">Hex SHA-256 of <paramref name="Body"/>: what the idempotency store compares.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record AddHostedOriginCommand(
    Guid ProjectId,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string BodySha256,
    string IdempotencyKey)
    : ICommand<Result<HostedOriginDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="AddHostedOriginCommand"/>. A per-project advisory lock makes the count and the insert one
/// step, so parallel creates cannot pass the cap together; the live-key index keeps duplicates out.
/// </summary>
[AuditedAction("hosted_origin.add")]
[Permission(Permissions.Project.Write)]
internal sealed class AddHostedOriginCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    Lazy<ContractSchemaSet> schemas,
    IAuditTrail audit)
    : ICommandHandler<AddHostedOriginCommand, Result<HostedOriginDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HostedOriginDto>> Handle(AddHostedOriginCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(AddHostedOriginCommand));

        if (OrchestratorScope.Project(command.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<HostedOriginDto>(mismatch);
        }

        var (origin, refusal) = ReadBody(command.Body, schemas.Value);
        if (origin is null)
        {
            return Result.Failure<HostedOriginDto>(refusal!);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.QuerySingleOrDefaultAsync<Guid?>(HostedOriginSql.ProjectExists, new { org_id = orgId, project_id = command.ProjectId }, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<HostedOriginDto>(OrchestratorErrors.ProjectNotFound);
        }

        return await InsertAsync(orgId, command.ProjectId, origin, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<HostedOriginDto>> InsertAsync(
        Guid orgId,
        Guid projectId,
        HostedOrigin origin,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(HostedOriginSql.LockProject, new { project_id = projectId }, cancellationToken).ConfigureAwait(false);

        // Its own statement: it starts after the lock is held, so it sees every add committed meanwhile.
        var live = await db.ScalarAsync<long>(HostedOriginSql.CountLive, new { org_id = orgId, project_id = projectId }, cancellationToken).ConfigureAwait(false);
        if (live >= HostedOrigin.MaxPerProject)
        {
            return Result.Failure<HostedOriginDto>(HostedOriginErrors.Limit);
        }

        if (await db.QuerySingleOrDefaultAsync<Guid?>(HostedOriginSql.FindLive, new { org_id = orgId, project_id = projectId, host = origin.Host, port = origin.Port }, cancellationToken).ConfigureAwait(false) is not null)
        {
            return Result.Failure<HostedOriginDto>(HostedOriginErrors.Duplicate);
        }

        var inserted = await db.QuerySingleOrDefaultAsync<InsertedOrigin>(
            HostedOriginSql.Insert,
            new { id = Guid.CreateVersion7(), org_id = orgId, project_id = projectId, host = origin.Host, port = origin.Port },
            cancellationToken).ConfigureAwait(false);
        if (inserted is null)
        {
            return Result.Failure<HostedOriginDto>(HostedOriginErrors.Duplicate);
        }

        var dto = new HostedOriginDto(inserted.Id, origin.Render(), inserted.CreatedAt);
        audit.Describe(new AuditObject("hosted_origin", dto.Id.ToString("D"), ProjectId: projectId));

        return Result.Success(dto, status: 201);
    }

    /// <summary>The parsed origin, or the 422 refusal when the body or the origin breaks a rule.</summary>
    private static (HostedOrigin? Origin, Error? Error) ReadBody(ReadOnlyMemory<byte> body, ContractSchemaSet schemas)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (null, HostedOriginErrors.Invalid("the body is not JSON", [new ErrorDetail(string.Empty, "invalid_json")]));
        }

        using (document)
        {
            var root = document.RootElement;
            if (UnstorableJsonText.HasUnstorableText(root))
            {
                return (null, HostedOriginErrors.Invalid("the body carries a string that cannot be stored", [new ErrorDetail(string.Empty, "invalid_value")]));
            }

            var verdict = schemas.Validate(ContractSchemaKeys.HostedOriginRequest, root);
            if (!verdict.IsValid)
            {
                return (null, HostedOriginErrors.Invalid(
                    "the body does not match hosted-origin-request.v1",
                    [.. verdict.Errors.Select(error => new ErrorDetail(JsonBody.SafePath(error), error.Reason, error.Index))]));
            }

            var origin = HostedOriginParser.Parse(root.GetProperty("origin").GetString(), out var reason);
            return origin is null ? (null, HostedOriginErrors.Invalid(reason)) : (origin, null);
        }
    }

    /// <summary>The inserted row's id and creation instant.</summary>
    private sealed class InsertedOrigin
    {
        public Guid Id { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}

/// <summary>Remove a hosted origin (<c>DELETE /v1/projects/{p}/hosted-origins/{origin}</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="OriginId">The origin from the route.</param>
internal sealed record RemoveHostedOriginCommand(Guid ProjectId, Guid OriginId) : ICommand<Result>;

/// <summary>Handler of <see cref="RemoveHostedOriginCommand"/>: only a live origin of the project is removed; anything else is 404.</summary>
[AuditedAction("hosted_origin.remove")]
[Permission(Permissions.Project.Write)]
internal sealed class RemoveHostedOriginCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit)
    : ICommandHandler<RemoveHostedOriginCommand, Result>
{
    /// <inheritdoc />
    public async ValueTask<Result> Handle(RemoveHostedOriginCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(RemoveHostedOriginCommand));

        if (OrchestratorScope.Project(command.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure(mismatch);
        }

        var changed = await db.ExecuteAsync(
            HostedOriginSql.Remove,
            new { org_id = scopes.Require().OrgId, project_id = command.ProjectId, id = command.OriginId },
            cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            return Result.Failure(HostedOriginErrors.NotFound);
        }

        audit.Describe(new AuditObject("hosted_origin", command.OriginId.ToString("D"), ProjectId: command.ProjectId));
        return Result.Success(StatusCodes.Status204NoContent);
    }
}
