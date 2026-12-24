using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Evidence.Application.ManualEvidence;

/// <summary>
/// Reads manual result files by id on the caller's open tenant transaction, one statement for any count: only rows
/// of this project that belong to a manual run case are answered, so an authoring input, a run artifact or a row of
/// another project is simply absent and no object key is ever read here.
/// </summary>
internal sealed class ManualEvidenceFiles(ITenantDb db) : IManualEvidenceFiles
{
    /// <summary>The manual file columns of this project for the named ids; <c>@ids</c> is a uuid array.</summary>
    private const string ReadSql = """
        select a.id,
               a.manual_run_case_id,
               a.kind,
               a.bytes,
               a.state,
               a.scan_state,
               a.checksum,
               a.file_name
          from public.artifact a
         where a.org_id = @org_id
           and a.project_id = @project_id
           and a.manual_run_case_id is not null
           and a.id = any(@ids)
         order by a.id
        """;

    private const string LockSql = ReadSql + "\n for share of a";

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ManualEvidenceFile>> ReadAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> artifactIds,
        CancellationToken cancellationToken) =>
        QueryAsync(ReadSql, orgId, projectId, artifactIds, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ManualEvidenceFile>> LockAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> artifactIds,
        CancellationToken cancellationToken) =>
        QueryAsync(LockSql, orgId, projectId, artifactIds, cancellationToken);

    private async ValueTask<IReadOnlyList<ManualEvidenceFile>> QueryAsync(
        string sql,
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> artifactIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artifactIds);

        if (artifactIds.Count == 0)
        {
            return [];
        }

        var rows = await db.QueryAsync<ManualFileRow>(
            sql,
            new { org_id = orgId, project_id = projectId, ids = artifactIds.ToArray() },
            cancellationToken).ConfigureAwait(false);

        return rows
            .Select(row => new ManualEvidenceFile(
                row.Id,
                row.ManualRunCaseId,
                row.Kind,
                row.Bytes,
                row.State,
                row.ScanState,
                row.Checksum,
                row.FileName))
            .ToArray();
    }

    /// <summary>One row of <see cref="ReadSql"/>.</summary>
    /// <param name="Id">The artifact id.</param>
    /// <param name="ManualRunCaseId">The run case that owns the file.</param>
    /// <param name="Kind">One of the contract kinds.</param>
    /// <param name="Bytes">The stored size, or null.</param>
    /// <param name="State">The artifact lifecycle state.</param>
    /// <param name="ScanState">The scan state, or null.</param>
    /// <param name="Checksum">The declared content address.</param>
    /// <param name="FileName">The cleaned file name, or null.</param>
    private sealed record ManualFileRow(
        Guid Id,
        Guid ManualRunCaseId,
        string Kind,
        long? Bytes,
        string State,
        string? ScanState,
        string Checksum,
        string? FileName);
}
