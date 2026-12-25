using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Usage.Contracts;

namespace Evidgate.Modules.Evidence.Application.MemberUploads;

/// <summary>
/// The one upload preflight of every member upload that belongs to a project and to no CI run: the project's
/// status, the effective kind policy (enabled, size cap, media-type allowlist), the advisory
/// <c>artifact_gb_month</c> quota peek and the staging-key presign. The requirement-input and the manual-result
/// upload routes share it so both refuse with the same answers and never drift apart.
/// </summary>
internal sealed class MemberUploadPreflight(
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    ITenantDb db,
    IQuotaGate quota,
    IObjectStorage storage)
{
    /// <summary>The project's status, so a missing or other-tenant project is the one 404.</summary>
    private const string ProjectStatusSql = """
        select status
          from public.project
         where org_id = @org_id
           and id = @project_id
        """;

    /// <summary>The <c>project.status</c> that refuses a new upload.</summary>
    private const string ProjectDeleted = "deleted";

    /// <summary>The declared-checksum prefix of the content address.</summary>
    internal const string ChecksumPrefix = "sha256:";

    /// <summary>
    /// The server-side refusals before any row exists: the project's status, the effective kind policy (enabled,
    /// size cap, media-type allowlist) and the advisory <c>artifact_gb_month</c> quota peek.
    /// </summary>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project the upload belongs to.</param>
    /// <param name="kind">One of the contract kinds the caller has already shape-checked.</param>
    /// <param name="mediaType">The declared media type.</param>
    /// <param name="declaredBytes">The declared size in bytes.</param>
    /// <param name="cancellationToken">Cancels the reads and the peek.</param>
    /// <returns>The resolved policy, or the refusal.</returns>
    public async Task<Result<EffectiveKindPolicy>> PreflightAsync(
        Guid orgId,
        Guid projectId,
        string kind,
        string mediaType,
        long declaredBytes,
        CancellationToken cancellationToken)
    {
        var status = await db
            .QuerySingleOrDefaultAsync<string>(
                ProjectStatusSql,
                new { org_id = orgId, project_id = projectId },
                cancellationToken)
            .ConfigureAwait(false);
        if (status is null)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.ProjectNotFound);
        }

        if (string.Equals(status, ProjectDeleted, StringComparison.Ordinal))
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.ProjectDeleting);
        }

        // The same effective kind policy the producer upload-url applies: the project's override row resolved
        // against the static per-kind defaults, so the cap, accepted media types and sensitivity are one answer.
        var policy = await ArtifactKindPolicyReader
            .ReadEffectiveAsync(contexts, orgId, projectId, kind, cancellationToken)
            .ConfigureAwait(false);
        if (policy is null || !policy.CaptureEnabled)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.KindDisabled);
        }

        if (declaredBytes > policy.MaxBytes)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.PayloadTooLarge);
        }

        if (!MediaTypes.IsAllowed(policy.MediaTypes, mediaType))
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.MediaTypeNotAllowed);
        }

        // Advisory peek on the period's artifact_gb_month counter: a counter with no room for this file refuses
        // here with 429 before any row is minted. It writes nothing and admits nothing; the declared size converted
        // to the metric's GB-month unit is the quantity a whole month of the file would hold.
        var quantity = declaredBytes / StorageUsageMath.BytesPerGb;
        var peek = await quota
            .PeekAsync(
                new QuotaCheckRequest(
                    UsageMetric.ArtifactGbMonth,
                    Period: null,
                    projectId,
                    quantity,
                    IncludeTenantScope: true),
                cancellationToken)
            .ConfigureAwait(false);

        return peek.Blocked
            ? Result.Failure<EffectiveKindPolicy>(EvidenceErrors.StorageQuotaExceeded)
            : Result.Success(policy);
    }

    /// <summary>Presigns the staging key of a minted row, then describes the one audit entry.</summary>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="record">The minted row.</param>
    /// <param name="declaredBytes">The declared size the presign signs.</param>
    /// <param name="checksum">The declared <c>sha256:</c> checksum the presign signs.</param>
    /// <returns>The upload URL answer.</returns>
    public Result<UploadUrlResponse> Presign(
        Guid orgId,
        ArtifactRecord record,
        long declaredBytes,
        string checksum)
    {
        // Presign the staging key. The URL is a bearer credential: never logged, thrown or audited.
        var stagingKey = ArtifactKeyMinter.StagingKey(orgId, record.ArtifactId);
        var presigned = storage.PresignPut(
            new PresignPutRequest(stagingKey, declaredBytes, checksum[ChecksumPrefix.Length..]));

        return Result.Success(new UploadUrlResponse(
            record.ArtifactId,
            stagingKey,
            presigned.Url,
            presigned.RequiredHeaders,
            presigned.ExpiresAt,
            record.Sensitivity));
    }
}
