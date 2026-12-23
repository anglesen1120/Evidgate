using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Commands;

/// <summary>
/// Append one role profile version, or answer the no-op when the content and retired flag equal the head.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ProfileId">The profile from the route; another tenant's or another project's id is 404.</param>
/// <param name="Content">The content member.</param>
/// <param name="Retired">Whether the new version is retired.</param>
/// <param name="Reason">The caller's reason, or null.</param>
/// <param name="IfMatchVersion">The head the caller read; compared before the no-op check.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>, scoped to the profile id.</param>
internal sealed record SaveRoleProfileCommand(
    Guid ProjectId,
    Guid ProfileId,
    JsonElement Content,
    bool Retired,
    string? Reason,
    int IfMatchVersion,
    string IdempotencyKey) : ICommand<Result<RoleProfileReceipt>>, IIdempotentCommand
{
    /// <summary>The dedupe operation, scoped to the profile id so one key never crosses profiles.</summary>
    public string Operation => typeof(SaveRoleProfileCommand).FullName + ":" + ProfileId.ToString("D");
}

/// <summary>
/// Handler of <see cref="SaveRoleProfileCommand"/>: validate, take the profile's writer lock, read the head,
/// compare the precondition, then answer a no-op or append exactly one version.
/// </summary>
/// <remarks>
/// The precondition is compared <b>before</b> the content hash, so a stale tag answers 412 and writes nothing.
/// The chain is append-only and every response is built from stored values, never from the request.
/// </remarks>
/// <param name="db">The tenant-scoped data access of the open command transaction.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="principals">The request principal.</param>
/// <param name="tenant">The request tenant context.</param>
/// <param name="audit">The audit buffer the pipeline appends just before commit.</param>
[AuditedAction("authoring.role_profile.update")]
[Permission(Permissions.Project.Write)]
internal sealed class SaveRoleProfileCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit) : ICommandHandler<SaveRoleProfileCommand, Result<RoleProfileReceipt>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RoleProfileReceipt>> Handle(
        SaveRoleProfileCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(SaveRoleProfileCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RoleProfileReceipt>(scopeError);
        }

        var (document, reason, refusal) = RoleProfileValidation.ReadSave(command);
        if (refusal is not null || document is null)
        {
            return Result.Failure<RoleProfileReceipt>(refusal!);
        }

        var orgId = scopes.Require().OrgId;

        if (await db.ScalarAsync<int?>(
                RoleProfileSql.ProjectExists,
                new { org_id = orgId, project_id = command.ProjectId },
                cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<RoleProfileReceipt>(AuthoringRules.ProjectNotFound);
        }

        var author = await AuthoringRequestScope
            .ActorMembershipAsync(db, orgId, principals, cancellationToken)
            .ConfigureAwait(false);

        if (author is null)
        {
            return Result.Failure<RoleProfileReceipt>(Error.Forbidden(
                "saving a role profile needs an active membership in this organization"));
        }

        return await WriteAsync(command, document, reason, orgId, author.Value, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<RoleProfileReceipt>> WriteAsync(
        SaveRoleProfileCommand command,
        RoleProfileDocument document,
        string? reason,
        Guid orgId,
        Guid author,
        CancellationToken cancellationToken)
    {
        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            var lockKey = string.Create(
                CultureInfo.InvariantCulture,
                $"role_profile:{orgId:D}:{command.ProjectId:D}:{command.ProfileId:D}");

            await db.ExecuteAsync(
                RoleProfileSql.LockProfileSave,
                new { lock_key = lockKey },
                cancellationToken).ConfigureAwait(false);

            var head = await HeadAsync(command.ProjectId, command.ProfileId, orgId, cancellationToken).ConfigureAwait(false);
            if (head is null)
            {
                return Result.Failure<RoleProfileReceipt>(NotFound);
            }

            if (head.VersionNo != command.IfMatchVersion)
            {
                return Result.Failure<RoleProfileReceipt>(RoleProfileValidation.Stale(head.VersionNo));
            }

            var contentHash = document.ContentHash(command.Retired);

            if (string.Equals(head.ContentHash, contentHash, StringComparison.Ordinal) && head.Retired == command.Retired)
            {
                audit.Suppress();

                return Result.Success(new RoleProfileReceipt(command.ProfileId, head.VersionNo, head.ContentHash), 200);
            }

            return await AppendAsync(command, document, reason, contentHash, head, orgId, author, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<RoleProfileReceipt>(AuthoringErrors.Unavailable());
        }
    }

    private async ValueTask<Result<RoleProfileReceipt>> AppendAsync(
        SaveRoleProfileCommand command,
        RoleProfileDocument document,
        string? reason,
        string contentHash,
        RoleProfileSql.HeadRow head,
        Guid orgId,
        Guid author,
        CancellationToken cancellationToken)
    {
        var versionNo = head.VersionNo + 1;
        var row = await db.QuerySingleOrDefaultAsync<RoleProfileSql.InsertedVersionRow>(
            RoleProfileSql.InsertVersion,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = command.ProjectId,
                profile_id = command.ProfileId,
                version_no = versionNo,
                content = document.ToJson().ToJsonString(),
                retired = command.Retired,
                content_hash = contentHash,
                author_membership_id = author,
                reason,
            },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            var current = await HeadAsync(command.ProjectId, command.ProfileId, orgId, cancellationToken).ConfigureAwait(false);

            return Result.Failure<RoleProfileReceipt>(RoleProfileValidation.Stale(current?.VersionNo ?? head.VersionNo));
        }

        var seed = head.SeedCode is null
            ? null
            : new RoleProfileSeed(head.SeedCode, head.SeedVersion!.Value, head.SeedOutputKind!, head.SeedLocale!);

        audit.Describe(RoleProfileValidation.AuditObject(
            command.ProfileId,
            command.ProjectId,
            head.ContentHash,
            contentHash,
            RoleProfileValidation.OutcomeUpdated,
            versionNo,
            seed));

        return Result.Success(new RoleProfileReceipt(command.ProfileId, versionNo, contentHash), 201);
    }

    private Task<RoleProfileSql.HeadRow?> HeadAsync(
        Guid projectId,
        Guid profileId,
        Guid orgId,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<RoleProfileSql.HeadRow>(
            RoleProfileSql.Head,
            new { org_id = orgId, project_id = projectId, profile_id = profileId },
            cancellationToken);

    private static Error NotFound => AuthoringErrors.NotFound("no role profile with that id is visible in this project");
}
