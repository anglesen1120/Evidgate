using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application.Artifacts;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Endpoints;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.ScriptArtifacts;

/// <summary>The stored page files of one generated script.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
internal sealed record ListGeneratedScriptArtifacts(Guid ProjectId, Guid ScriptId)
    : IQuery<Result<GeneratedScriptArtifactList>>;

/// <summary>
/// Handler of <see cref="ListGeneratedScriptArtifacts"/>. The pipeline authorizes <c>authoring:read</c>;
/// <c>artifact:read_sensitive</c> is asked once and decides which rows are gated, as the run's file list does. A file
/// that never completed is not listed; one removed by retention stays, without content.
/// </summary>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListGeneratedScriptArtifactsHandler(
    ITenantDb db,
    IGeneratedScriptEvidenceTargets scripts,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IPermissionEvaluator permissions)
    : IQueryHandler<ListGeneratedScriptArtifacts, Result<GeneratedScriptArtifactList>>
{
    private const string Sql = $"""
        select a.id,
               a.kind,
               a.media_type,
               a.state,
               a.scan_state,
               a.script_step_nos,
               a.created_at,
               gated.content_gated,
               case when gated.content_gated then null else a.bytes end as bytes
        {ArtifactReadModel.Source}
         where a.org_id = @org_id
           and a.project_id = @project_id
           and a.generated_script_id = @script_id
           and a.state in ('ready', 'pending_delete', 'deleted')
         order by a.script_step_nos[1], a.kind, a.id
        """;

    /// <inheritdoc />
    public async ValueTask<Result<GeneratedScriptArtifactList>> Handle(
        ListGeneratedScriptArtifacts query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Evidence, nameof(ListGeneratedScriptArtifacts));

        var context = tenant.Require();
        if (EvidenceProjectScope.Project(query.ProjectId, principals.Current?.ProjectScope, context.ProjectId) is { } mismatch)
        {
            return Result.Failure<GeneratedScriptArtifactList>(mismatch);
        }

        var target = await scripts.FindAsync(context.OrgId, query.ScriptId, cancellationToken).ConfigureAwait(false);
        if (target is null || target.ProjectId != query.ProjectId)
        {
            return Result.Failure<GeneratedScriptArtifactList>(EvidenceErrors.ScriptNotFound);
        }

        var canReadSensitive = principals.Current is { } principal
            && (await permissions
                .EvaluateAsync(Permissions.Artifact.ReadSensitive, principal, context, cancellationToken)
                .ConfigureAwait(false)).IsGranted;

        var rows = await db.QueryAsync<Row>(
                Sql,
                new
                {
                    org_id = context.OrgId,
                    project_id = query.ProjectId,
                    script_id = query.ScriptId,
                    can_read_sensitive = canReadSensitive,
                },
                cancellationToken)
            .ConfigureAwait(false);

        var items = new GeneratedScriptArtifact[rows.Count];
        for (var i = 0; i < items.Length; i++)
        {
            var row = rows[i];
            items[i] = new GeneratedScriptArtifact(
                row.Id,
                row.Kind,
                row.MediaType,
                row.Bytes,
                row.ScriptStepNos,
                row.CreatedAt,
                row.State,
                row.ScanState,
                row.ContentGated,
                ListRunArtifactsHandler.UnavailableReason(row.State, row.ScanState));
        }

        return Result.Success(new GeneratedScriptArtifactList(items));
    }

    /// <summary>One file as the list reads it.</summary>
    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = string.Empty;

        public string MediaType { get; set; } = string.Empty;

        public string State { get; set; } = string.Empty;

        public string? ScanState { get; set; }

        public short[] ScriptStepNos { get; set; } = [];

        public DateTimeOffset CreatedAt { get; set; }

        public bool ContentGated { get; set; }

        public long? Bytes { get; set; }
    }
}
