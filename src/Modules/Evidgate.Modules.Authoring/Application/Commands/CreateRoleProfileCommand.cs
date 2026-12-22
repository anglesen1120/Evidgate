using System.Text.Json;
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
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Tenancy.Contracts;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Commands;

/// <summary>
/// Create one custom role profile, from a content document or as an exact clone of a platform seed template.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Content">The content member, or null when cloning a seed.</param>
/// <param name="CloneSeedId">The seed template id, or null when creating from content.</param>
/// <param name="CloneSeedVersion">The seed template version, or null.</param>
/// <param name="Reason">The caller's reason, or null.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateRoleProfileCommand(
    Guid ProjectId,
    JsonElement? Content,
    Guid? CloneSeedId,
    int? CloneSeedVersion,
    string? Reason,
    string IdempotencyKey) : ICommand<Result<RoleProfileReceipt>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateRoleProfileCommand"/>: validate, check the project and membership, then take the
/// organization's create lock, check both profile ceilings and append the identity with its first version.
/// </summary>
/// <param name="db">The tenant-scoped data access of the open command transaction.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="principals">The request principal.</param>
/// <param name="tenant">The request tenant context.</param>
/// <param name="audit">The audit buffer the pipeline appends just before commit.</param>
/// <param name="limits">The tenant ceiling of custom role profiles.</param>
[AuditedAction("authoring.role_profile.create")]
[Permission(Permissions.Project.Write)]
internal sealed class CreateRoleProfileCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit,
    ITenantLimits limits) : ICommandHandler<CreateRoleProfileCommand, Result<RoleProfileReceipt>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RoleProfileReceipt>> Handle(
        CreateRoleProfileCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CreateRoleProfileCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RoleProfileReceipt>(scopeError);
        }

        var (document, reason, cloning, refusal) = RoleProfileValidation.ReadCreate(command);
        if (refusal is not null)
        {
            return Result.Failure<RoleProfileReceipt>(refusal);
        }

        var orgId = scopes.Require().OrgId;

        if (await db.ScalarAsync<int?>(
                RoleProfileSql.ProjectExists,
                new { org_id = orgId, project_id = command.ProjectId },
                cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<RoleProfileReceipt>(AuthoringRules.ProjectNotFound);
        }

        var resolved = document;
        RoleProfileSeed? seed = null;

        if (cloning)
        {
            var (cloned, templateSeed, templateError) = await ResolveCloneAsync(command, cancellationToken)
                .ConfigureAwait(false);

            if (templateError is not null || cloned is null || templateSeed is null)
            {
                return Result.Failure<RoleProfileReceipt>(templateError!);
            }

            resolved = cloned;
            seed = templateSeed;
        }

        if (resolved is null)
        {
            throw new InvalidOperationException("a validated create request has no content document");
        }

        var author = await AuthoringRequestScope
            .ActorMembershipAsync(db, orgId, principals, cancellationToken)
            .ConfigureAwait(false);

        if (author is null)
        {
            return Result.Failure<RoleProfileReceipt>(Error.Forbidden(
                "creating a role profile needs an active membership in this organization"));
        }

        return await WriteAsync(command.ProjectId, resolved, reason, cloning, seed, orgId, author.Value, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<(RoleProfileDocument? Document, RoleProfileSeed? Seed, Error? Refusal)> ResolveCloneAsync(
        CreateRoleProfileCommand command,
        CancellationToken cancellationToken)
    {
        var template = await db.QuerySingleOrDefaultAsync<RoleProfileSql.TemplateLookupRow>(
            RoleProfileSql.TemplateLookup,
            new { id = command.CloneSeedId!.Value, seed_version = command.CloneSeedVersion!.Value },
            cancellationToken).ConfigureAwait(false);

        if (template is null)
        {
            return (null, null, RoleProfileValidation.UnknownSeed);
        }

        try
        {
            using var document = JsonDocument.Parse(template.ProfileDefaults);
            var (defaults, details) = RoleProfileDocument.Parse(document.RootElement, "/clone_seed");

            if (defaults is null)
            {
                var reason = details.Count > 0 ? details[0].Reason : "invalid";

                return (null, null, Error.Invalid(
                    "the seed template defaults are not a valid role profile document",
                    [new ErrorDetail("/clone_seed", reason)]));
            }

            return (defaults, new RoleProfileSeed(template.SeedCode, template.SeedVersion, template.OutputKind, template.Locale), null);
        }
        catch (JsonException)
        {
            return (null, null, Error.Invalid(
                "the seed template defaults are not valid JSON",
                [new ErrorDetail("/clone_seed", "invalid")]));
        }
    }

    private async ValueTask<Result<RoleProfileReceipt>> WriteAsync(
        Guid projectId,
        RoleProfileDocument document,
        string? reason,
        bool cloning,
        RoleProfileSeed? seed,
        Guid orgId,
        Guid author,
        CancellationToken cancellationToken)
    {
        var sourcePath = cloning ? "/clone_seed" : "/content";

        try
        {
            await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);

            await db.ExecuteAsync(
                RoleProfileSql.LockOrgCreates,
                new { org_id = orgId },
                cancellationToken).ConfigureAwait(false);

            if (await QuotaAsync(projectId, orgId, sourcePath, cancellationToken).ConfigureAwait(false) is { } quotaError)
            {
                return Result.Failure<RoleProfileReceipt>(quotaError);
            }

            var profileId = Guid.CreateVersion7();
            var contentHash = document.ContentHash(retired: false);

            await db.ExecuteAsync(
                RoleProfileSql.InsertProfile,
                new
                {
                    id = profileId,
                    org_id = orgId,
                    project_id = projectId,
                    seed_code = seed?.Code,
                    seed_version = seed?.Version,
                    seed_output_kind = seed?.OutputKind,
                    seed_locale = seed?.Locale,
                },
                cancellationToken).ConfigureAwait(false);

            await InsertVersionAsync(profileId, projectId, orgId, 1, document, retired: false, contentHash, author, reason, cancellationToken)
                .ConfigureAwait(false);

            audit.Describe(RoleProfileValidation.AuditObject(
                profileId,
                projectId,
                null,
                contentHash,
                RoleProfileValidation.OutcomeCreated,
                1,
                seed));

            return Result.Success(new RoleProfileReceipt(profileId, 1, contentHash), 201);
        }
        catch (PostgresException exception) when (AuthoringLockGuard.IsContention(exception))
        {
            return Result.Failure<RoleProfileReceipt>(AuthoringErrors.Unavailable());
        }
    }

    private async ValueTask<Error?> QuotaAsync(
        Guid projectId,
        Guid orgId,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        var projectCount = await db.ScalarAsync<int>(
            RoleProfileSql.CountProjectProfiles,
            new { org_id = orgId, project_id = projectId, cap = RoleProfileText.MaxProfilesPerProject },
            cancellationToken).ConfigureAwait(false);

        if (projectCount >= RoleProfileText.MaxProfilesPerProject)
        {
            return RoleProfileValidation.ProfileQuotaExceeded(sourcePath);
        }

        var tenantCap = limits.MaxRoleProfilesPerOrganization;
        var orgCount = await db.ScalarAsync<int>(
            RoleProfileSql.CountOrgProfiles,
            new { org_id = orgId, cap = tenantCap },
            cancellationToken).ConfigureAwait(false);

        return orgCount >= tenantCap ? RoleProfileValidation.ProfileQuotaExceeded(sourcePath) : null;
    }

    private async ValueTask InsertVersionAsync(
        Guid profileId,
        Guid projectId,
        Guid orgId,
        int versionNo,
        RoleProfileDocument document,
        bool retired,
        string contentHash,
        Guid author,
        string? reason,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<RoleProfileSql.InsertedVersionRow>(
            RoleProfileSql.InsertVersion,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = projectId,
                profile_id = profileId,
                version_no = versionNo,
                content = document.ToJson().ToJsonString(),
                retired,
                content_hash = contentHash,
                author_membership_id = author,
                reason,
            },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            throw new InvalidOperationException("a new role profile version could not be stored");
        }
    }
}
