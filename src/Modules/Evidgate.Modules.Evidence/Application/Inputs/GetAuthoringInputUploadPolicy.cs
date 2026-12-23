using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.Inputs;

/// <summary>
/// The upload limits of the two requirement-input kinds in one project
/// (<c>GET /v1/projects/{p}/authoring/inputs/upload-policy</c>): the effective kind policy of each kind, resolved
/// from the project's override row and the static per-kind defaults with the same rule the upload-url route uses, so
/// a client and the server never disagree about whether a file may be sent.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
internal sealed record GetAuthoringInputUploadPolicy(Guid ProjectId)
    : IQuery<Result<AuthoringInputUploadPolicyView>>;

/// <summary>
/// Handler of <see cref="GetAuthoringInputUploadPolicy"/>: the scope rule first, then the project's status so an
/// unknown, soft-deleted or other-tenant project is the one 404 rather than a page of defaults, and then one policy
/// read per requirement kind.
/// </summary>
[Permission(Permissions.Authoring.Generate)]
internal sealed class GetAuthoringInputUploadPolicyHandler(
    ITenantDb db,
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<GetAuthoringInputUploadPolicy, Result<AuthoringInputUploadPolicyView>>
{
    /// <summary>The project's status, so a missing, erased or other-tenant project is the one 404.</summary>
    private const string ProjectStatusSql = """
        select status
          from public.project
         where org_id = @org_id
           and id = @project_id
        """;

    /// <summary>The <c>project.status</c> a read refuses: a project being deleted is not a configuration surface.</summary>
    private const string ProjectDeleted = "deleted";

    /// <inheritdoc />
    public async ValueTask<Result<AuthoringInputUploadPolicyView>> Handle(
        GetAuthoringInputUploadPolicy query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(GetAuthoringInputUploadPolicy));

        var context = tenant.Require();
        if (EvidenceProjectScope.Project(query.ProjectId, principals.Current?.ProjectScope, context.ProjectId) is { } mismatch)
        {
            return Result.Failure<AuthoringInputUploadPolicyView>(mismatch);
        }

        var status = await db
            .QuerySingleOrDefaultAsync<string>(
                ProjectStatusSql,
                new { org_id = context.OrgId, project_id = query.ProjectId },
                cancellationToken)
            .ConfigureAwait(false);
        if (status is null || string.Equals(status, ProjectDeleted, StringComparison.Ordinal))
        {
            return Result.Failure<AuthoringInputUploadPolicyView>(EvidenceErrors.ProjectNotFound);
        }

        var kinds = new List<AuthoringInputUploadPolicyKind>(ArtifactKind.InputKinds.Count);
        foreach (var kind in ArtifactKind.InputKinds)
        {
            var policy = await ArtifactKindPolicyReader
                .ReadEffectiveAsync(contexts, context.OrgId, query.ProjectId, kind, cancellationToken)
                .ConfigureAwait(false);

            kinds.Add(new AuthoringInputUploadPolicyKind(
                kind,
                policy?.CaptureEnabled == true,
                policy?.MaxBytes ?? 0,
                policy?.MediaTypes ?? []));
        }

        return Result.Success(new AuthoringInputUploadPolicyView(kinds));
    }
}
