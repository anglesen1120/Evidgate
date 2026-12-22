using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>The lifetime the insert returned, computed on the database clock.</summary>
internal sealed class ShareIssuedRow
{
    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }
}

/// <summary>One link of the list; the status is derived by the database.</summary>
internal sealed class ShareListRow
{
    public Guid Id { get; set; }

    public string Status { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }
}

/// <summary>The outcome of a revoke: whether the link exists and whether this call changed it.</summary>
internal sealed class ShareRevokeRow
{
    public bool Found { get; set; }

    public bool Changed { get; set; }
}

/// <summary>One readable share with its report snapshot; the JSON columns arrive as text.</summary>
internal sealed class SharedReportRow
{
    public byte[] TokenHmac { get; set; } = [];

    public int PepperVersion { get; set; }

    public DateTime ExpiresAt { get; set; }

    public string ScopeKind { get; set; } = string.Empty;

    public string Language { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    public int SchemaVersion { get; set; }

    public string Sections { get; set; } = "[]";

    public string Payload { get; set; } = "{}";
}

/// <summary>The scoped reads and writes of <c>test_report_share</c>, inside the caller's open tenant scope.</summary>
/// <param name="db">The tenant-bound database of the open scope.</param>
internal sealed class TestReportShareStore(ITenantDb db)
{
    /// <summary>Whether the report exists in the open scope's organization and this project.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="reportId">The report from the route.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<bool> ReportExistsAsync(Guid orgId, Guid projectId, Guid reportId, CancellationToken cancellationToken) =>
        await db.ScalarAsync<int?>(
            TestReportShareSql.ReportExists,
            new { org_id = orgId, project_id = projectId, id = reportId },
            cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Inserts one link and returns its database-computed lifetime.</summary>
    /// <param name="id">The new share id.</param>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="reportId">The report the link points at.</param>
    /// <param name="prefix">The public lookup prefix.</param>
    /// <param name="tokenHmac">The HMAC of the secret half.</param>
    /// <param name="pepperVersion">The pepper version the hash was computed under.</param>
    /// <param name="expiresInDays">1..90 days.</param>
    /// <param name="createdBy">The caller's membership, or null for a service principal.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task<ShareIssuedRow?> InsertAsync(
        Guid id,
        Guid orgId,
        Guid projectId,
        Guid reportId,
        string prefix,
        byte[] tokenHmac,
        int pepperVersion,
        int expiresInDays,
        Guid? createdBy,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<ShareIssuedRow>(
            TestReportShareSql.Insert,
            new
            {
                id,
                org_id = orgId,
                project_id = projectId,
                report_id = reportId,
                prefix,
                token_hmac = tokenHmac,
                pepper_version = pepperVersion,
                expires_in_days = expiresInDays,
                created_by = createdBy,
            },
            cancellationToken);

    /// <summary>One newest-first page of a report's links.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="reportId">The report from the route.</param>
    /// <param name="afterCreatedAt">The keyset position of the previous page, or null.</param>
    /// <param name="afterId">The keyset position of the previous page, or null.</param>
    /// <param name="limit">The row count to read.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task<IReadOnlyList<ShareListRow>> ListAsync(
        Guid orgId,
        Guid projectId,
        Guid reportId,
        DateTimeOffset? afterCreatedAt,
        Guid? afterId,
        int limit,
        CancellationToken cancellationToken) =>
        db.QueryAsync<ShareListRow>(
            TestReportShareSql.List,
            new
            {
                org_id = orgId,
                project_id = projectId,
                report_id = reportId,
                after_created_at = afterCreatedAt,
                after_id = afterId,
                limit,
            },
            cancellationToken);

    /// <summary>Revokes one link of the report; reports existence and whether the write changed the row.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="reportId">The report from the route.</param>
    /// <param name="shareId">The link from the route.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<ShareRevokeRow> RevokeAsync(
        Guid orgId,
        Guid projectId,
        Guid reportId,
        Guid shareId,
        CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<ShareRevokeRow>(
            TestReportShareSql.Revoke,
            new { org_id = orgId, project_id = projectId, report_id = reportId, id = shareId },
            cancellationToken).ConfigureAwait(false) ?? new ShareRevokeRow();

    /// <summary>The readable share and its report snapshot, or null when unknown, revoked or expired.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project the resolver named.</param>
    /// <param name="shareId">The share the resolver named.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task<SharedReportRow?> ReadSharedAsync(
        Guid orgId,
        Guid projectId,
        Guid shareId,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<SharedReportRow>(
            TestReportShareSql.ReadShared,
            new { org_id = orgId, project_id = projectId, id = shareId },
            cancellationToken);
}
