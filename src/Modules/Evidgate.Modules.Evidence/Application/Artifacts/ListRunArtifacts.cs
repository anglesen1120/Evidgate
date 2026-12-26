using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Artifacts;

/// <summary>One page of a run's stored files (<c>GET /v1/runs/{r}/artifacts</c>), newest first.</summary>
/// <param name="RunId">The run the route names.</param>
/// <param name="Attempt">The one attempt whose files are wanted, or null for the whole run.</param>
/// <param name="Cursor">Opaque cursor of the next page, or null for the first page.</param>
/// <param name="Limit">Page size, 1–200 (00 §9.1).</param>
internal sealed record ListRunArtifacts(
    Guid RunId,
    (string ExecutionKey, int AttemptNo)? Attempt,
    string? Cursor,
    int Limit) : IQuery<Result<RunArtifactPage>>;

/// <summary>
/// Handler of <see cref="ListRunArtifacts"/>. The pipeline authorizes <c>run:read</c>; <c>artifact:read_sensitive</c>
/// is asked once and decides which rows of the page are gated. An unknown run, another tenant's run and a sibling
/// project's run are the one <see cref="EvidenceErrors.RunNotFound"/>.
/// </summary>
[Permission(Permissions.Run.Read)]
internal sealed class ListRunArtifactsHandler(
    ITenantDb db,
    IRunPlanReader runs,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IPermissionEvaluator permissions,
    IOptions<ViewerOptions> viewer)
    : IQueryHandler<ListRunArtifacts, Result<RunArtifactPage>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RunArtifactPage>> Handle(
        ListRunArtifacts query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(ListRunArtifacts));

        var context = tenant.Require();

        // Only the run's project is wanted; the empty execution key names no planned execution.
        var run = await runs.FindAsync(query.RunId, string.Empty, cancellationToken).ConfigureAwait(false);

        if (run is null
            || EvidenceProjectScope.Project(run.ProjectId, principals.Current?.ProjectScope, context.ProjectId) is not null)
        {
            return Result.Failure<RunArtifactPage>(EvidenceErrors.RunNotFound);
        }

        var firstPage = query.Cursor is null;
        DateTimeOffset cursorCreatedAt = default;
        var cursorId = Guid.Empty;
        if (!firstPage && !KeysetCursor.TryDecodeDescending(query.Cursor, out cursorCreatedAt, out cursorId))
        {
            return Result.Failure<RunArtifactPage>(EvidenceErrors.CursorNotIssued);
        }

        var canReadSensitive = principals.Current is { } principal
            && (await permissions
                .EvaluateAsync(Permissions.Artifact.ReadSensitive, principal, context, cancellationToken)
                .ConfigureAwait(false)).IsGranted;

        var rows = await db.QueryAsync<RunArtifactRow>(
                RunArtifactListSql.For(query.Attempt is not null, firstPage),
                new
                {
                    run_id = query.RunId,
                    execution_key = query.Attempt?.ExecutionKey,
                    attempt_no = query.Attempt?.AttemptNo,
                    cursor_created_at = cursorCreatedAt,
                    cursor_id = cursorId,
                    can_read_sensitive = canReadSensitive,
                    limit = query.Limit + 1,
                },
                cancellationToken)
            .ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        var items = new RunArtifact[hasMore ? query.Limit : rows.Count];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = View(rows[i], viewer.Value);
        }

        return Result.Success(new RunArtifactPage(
            items,
            hasMore ? KeysetCursor.EncodeDescending(items[^1].CreatedAt, items[^1].ArtifactId) : null));
    }

    private static RunArtifact View(RunArtifactRow row, ViewerOptions options) => new(
        row.Id,
        row.Kind,
        row.MediaType,
        row.Bytes,
        row.State,
        row.EffectiveSensitivity,
        row.ContentGated,
        row.ExecutionKey,
        row.AttemptNo,
        row.CreatedAt,
        PageOf(row, options),
        UnavailableReason(row.State, row.ScanState));

    // The page the file opens in here; whether this caller may read it is content_gated's answer, not this one's.
    private static string? PageOf(RunArtifactRow row, ViewerOptions options) =>
        ViewableArtifact.Of(row.Kind, row.MediaType, row.State, row.ScanState) switch
        {
            ArtifactView.Report when options.ContentUri is not null => "report",
            ArtifactView.Trace when options.TraceUri is not null => "trace",
            _ => null,
        };

    /// <summary>Why a listed file offers no action, or null when it does. An unknown state offers none.</summary>
    internal static string? UnavailableReason(string state, string? scanState) => state switch
    {
        ArtifactState.Ready => scanState == ArtifactScanState.Flagged ? "flagged" : null,
        ArtifactState.Rejected => "rejected",
        ArtifactState.PendingDelete or ArtifactState.Deleted => "deleted",
        _ => "not_ready",
    };

    /// <summary>One artifact as the list reads it.</summary>
    private sealed class RunArtifactRow
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = string.Empty;

        public string MediaType { get; set; } = string.Empty;

        public string State { get; set; } = string.Empty;

        public string? ScanState { get; set; }

        public string? ExecutionKey { get; set; }

        public int? AttemptNo { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public string EffectiveSensitivity { get; set; } = string.Empty;

        public bool ContentGated { get; set; }

        public long? Bytes { get; set; }
    }
}
