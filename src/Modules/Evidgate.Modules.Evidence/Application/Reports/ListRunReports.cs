using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.Reports;

/// <summary>One page of a run's stored reports (<c>GET /v1/runs/{r}/reports</c>), newest first.</summary>
/// <param name="RunId">The run the route names.</param>
/// <param name="Cursor">Opaque cursor of the next page, or null for the first page.</param>
/// <param name="Limit">Page size, 1–200 (00 §9.1).</param>
internal sealed record ListRunReports(Guid RunId, string? Cursor, int Limit) : IQuery<Result<RunReportPage>>;

/// <summary>
/// Handler of <see cref="ListRunReports"/>: the run's project for the scope check, then one keyset page. An unknown run,
/// another tenant's run and a sibling project's run take the one 404 of <see cref="EvidenceErrors.RunNotFound"/>
/// (00 §5.4: no existence oracle); a run that exists and holds no report answers an empty page.
/// </summary>
[Permission(Permissions.Run.Read)]
internal sealed class ListRunReportsHandler(
    ITenantDb db,
    IRunPlanReader runs,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<ListRunReports, Result<RunReportPage>>
{
    /// <inheritdoc />
    public async ValueTask<Result<RunReportPage>> Handle(ListRunReports query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(ListRunReports));

        var context = tenant.Require();

        // Only the run's project is wanted; the empty execution key names no planned execution.
        var run = await runs.FindAsync(query.RunId, string.Empty, cancellationToken).ConfigureAwait(false);

        if (run is null
            || EvidenceProjectScope.Project(run.ProjectId, principals.Current?.ProjectScope, context.ProjectId) is not null)
        {
            return Result.Failure<RunReportPage>(EvidenceErrors.RunNotFound);
        }

        var firstPage = query.Cursor is null;
        DateTimeOffset cursorCreatedAt = default;
        var cursorId = Guid.Empty;
        if (!firstPage && !KeysetCursor.TryDecodeDescending(query.Cursor, out cursorCreatedAt, out cursorId))
        {
            return Result.Failure<RunReportPage>(EvidenceErrors.CursorNotIssued);
        }

        var rows = await db.QueryAsync<RunReportRow>(
                firstPage ? RunReportListSql.FirstPage : RunReportListSql.NextPage,
                new
                {
                    run_id = query.RunId,
                    cursor_created_at = cursorCreatedAt,
                    cursor_id = cursorId,
                    limit = query.Limit + 1,
                },
                cancellationToken)
            .ConfigureAwait(false);

        var hasMore = rows.Count > query.Limit;
        IReadOnlyList<RunReportRow> page = hasMore ? [.. rows.Take(query.Limit)] : rows;

        var unread = await UnreadReports
            .ReadAsync(db, context.OrgId, run.ProjectId, query.RunId, countedOnly: false, cancellationToken)
            .ConfigureAwait(false);

        return Result.Success(new RunReportPage(
            [.. page.Select(View)],
            hasMore ? KeysetCursor.EncodeDescending(page[^1].CreatedAt, page[^1].Id) : null,
            [.. unread.OrderBy(report => report.ReplacedBy is null ? 0 : 1).Take(MaxUnread).Select(UnreadView)]));
    }

    // The contract's cap. The missing ones come first, so a cut list never hides that evidence is missing.
    private const int MaxUnread = 200;

    private static UnreadRunReport UnreadView(UnreadReport report) => new(
        report.ArtifactId,
        report.ExecutionKey,
        report.AttemptNo,
        report.Reason,
        report.ReplacedBy);

    private static RunReport View(RunReportRow row) => new(
        row.Id,
        row.ArtifactId,
        row.ProducerKind,
        row.ParserId,
        row.ParserVersion,
        row.Outcome,
        row.Reason,
        row.Reprocessed,
        row.CreatedAt);

    /// <summary>One stored report as the list reads it.</summary>
    private sealed class RunReportRow
    {
        public Guid Id { get; set; }

        public Guid ArtifactId { get; set; }

        public string ProducerKind { get; set; } = string.Empty;

        public string? ParserId { get; set; }

        public string? ParserVersion { get; set; }

        public string Outcome { get; set; } = string.Empty;

        public string? Reason { get; set; }

        public bool Reprocessed { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}
