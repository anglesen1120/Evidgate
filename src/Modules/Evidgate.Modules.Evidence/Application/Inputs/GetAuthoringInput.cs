using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Endpoints;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.Inputs;

/// <summary>
/// The upload and scan state of one requirement-input artifact
/// (<c>GET /v1/projects/{p}/authoring/inputs/{a}</c>): the member-readable state without the object key, the
/// checksum or any content.
/// </summary>
/// <param name="ProjectId">The project the route names.</param>
/// <param name="ArtifactId">The artifact the route names.</param>
internal sealed record GetAuthoringInput(Guid ProjectId, Guid ArtifactId)
    : IQuery<Result<AuthoringInputView>>;

/// <summary>
/// Handler of <see cref="GetAuthoringInput"/>: one statement under the caller's tenant scope (RLS hides another
/// tenant's row), filtered to the route's project and to the run-less requirement row shape, so an unknown, another
/// tenant's, another project's or a run-bound artifact id are all the one 404 <c>artifact_not_found</c>.
/// </summary>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetAuthoringInputHandler(
    ITenantDb db,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<GetAuthoringInput, Result<AuthoringInputView>>
{
    /// <summary>The one row read: no key, checksum or sensitivity, only the upload and scan state.</summary>
    private const string InputSql = """
        select a.id as artifact_id,
               a.kind,
               a.media_type,
               a.file_name,
               a.bytes,
               a.state,
               a.scan_state,
               a.failure_code,
               a.created_at
          from public.artifact a
         where a.id = @artifact_id
           and a.project_id = @project_id
           and a.run_id is null
           and a.org_id = @org_id
           and a.kind in ('requirement_document', 'requirement_image')
        """;

    /// <inheritdoc />
    public async ValueTask<Result<AuthoringInputView>> Handle(
        GetAuthoringInput query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(GetAuthoringInput));

        var context = tenant.Require();
        if (EvidenceProjectScope.Project(query.ProjectId, principals.Current?.ProjectScope, context.ProjectId) is { } mismatch)
        {
            return Result.Failure<AuthoringInputView>(mismatch);
        }

        var row = await db
            .QuerySingleOrDefaultAsync<AuthoringInputRow>(
                InputSql,
                new { artifact_id = query.ArtifactId, project_id = query.ProjectId, org_id = context.OrgId },
                cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<AuthoringInputView>(EvidenceErrors.ArtifactNotFound);
        }

        return Result.Success(new AuthoringInputView(
            row.ArtifactId,
            row.Kind,
            row.MediaType,
            row.FileName,
            row.Bytes,
            row.State,
            row.ScanState,
            row.FailureCode,
            row.CreatedAt));
    }
}

/// <summary>The scalar columns of the one row read.</summary>
/// <param name="ArtifactId">The artifact id.</param>
/// <param name="Kind">The requirement kind.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="FileName">The cleaned file name, or null.</param>
/// <param name="Bytes">The declared or verified size.</param>
/// <param name="State">The lifecycle state.</param>
/// <param name="ScanState">The scan state.</param>
/// <param name="FailureCode">A rejection reason, or null.</param>
/// <param name="CreatedAt">When the row was created.</param>
internal sealed record AuthoringInputRow(
    Guid ArtifactId,
    string Kind,
    string MediaType,
    string? FileName,
    long? Bytes,
    string State,
    string? ScanState,
    string? FailureCode,
    DateTimeOffset CreatedAt);
