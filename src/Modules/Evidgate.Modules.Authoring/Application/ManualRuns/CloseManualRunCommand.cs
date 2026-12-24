using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>Closes a manual run into an immutable evidence revision (<c>POST /v1/manual-runs/{r}/close</c>).</summary>
/// <param name="RunId">The run from the route.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CloseManualRunCommand(Guid RunId, string IdempotencyKey)
    : ICommand<Result<ManualRunCloseDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CloseManualRunCommand"/>. The run row is locked before anything is read, so a concurrent
/// result append or release bind either lands before the snapshot is taken or is refused <c>manual_run_closed</c>; no
/// accepted result falls outside the revision. A run that is already closed answers its stored revision and writes
/// nothing. The statement count does not depend on the number of pinned cases.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, who must be a member.</param>
/// <param name="tenant">The request's own tenant context, whose project must be the run's when set.</param>
/// <param name="releases">The component set of the bound release.</param>
/// <param name="outbox">The outbox the close event is written to.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.manual_run.close")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class CloseManualRunCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseComponentSetReader releases,
    IOutboxWriter outbox,
    IAuditTrail audit) : ICommandHandler<CloseManualRunCommand, Result<ManualRunCloseDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualRunCloseDto>> Handle(CloseManualRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CloseManualRunCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (principals.Current is not { Kind: PrincipalKind.Member })
        {
            return Result.Failure<ManualRunCloseDto>(Error.Forbidden("closing a manual run needs a signed-in member"));
        }

        var orgId = scopes.Require().OrgId;
        var locked = await db.QuerySingleOrDefaultAsync<ManualRunLockRow>(
            ManualRunLockSql.LockRun,
            new { run_id = command.RunId, org_id = orgId },
            cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return Result.Failure<ManualRunCloseDto>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(locked.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunCloseDto>(scopeError);
        }

        if (await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false) is null)
        {
            return Result.Failure<ManualRunCloseDto>(Error.Forbidden("closing a manual run needs an active membership"));
        }

        return locked.State == ManualRunStates.Open
            ? await CloseAsync(orgId, command.RunId, locked, cancellationToken).ConfigureAwait(false)
            : await ReceiptAsync(orgId, command.RunId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The stored answer of a run that is already closed; the repeat is not audited and writes nothing.</summary>
    private async ValueTask<Result<ManualRunCloseDto>> ReceiptAsync(Guid orgId, Guid runId, CancellationToken cancellationToken)
    {
        audit.Suppress();
        var receipt = await db.QuerySingleOrDefaultAsync<ManualRevisionReceiptRow>(
            ManualRunCloseSql.ReadReceipt,
            new { org_id = orgId, run_id = runId },
            cancellationToken).ConfigureAwait(false);

        // A closed run without a revision is refused at commit, so only a run closed outside this route lacks one.
        return receipt is null
            ? Result.Failure<ManualRunCloseDto>(ManualRunErrors.Closed)
            : Result.Success(new ManualRunCloseDto(
                runId,
                receipt.Id,
                receipt.ReleaseId,
                receipt.ContentHash,
                receipt.CaseCount,
                receipt.WithoutResultCount));
    }

    private async ValueTask<Result<ManualRunCloseDto>> CloseAsync(
        Guid orgId,
        Guid runId,
        ManualRunLockRow locked,
        CancellationToken cancellationToken)
    {
        string? componentsHash = null;
        if (locked.ReleaseId is { } releaseId)
        {
            var set = await releases.FindAsync(releaseId, locked.ProjectId, cancellationToken).ConfigureAwait(false);
            if (set is null)
            {
                return Result.Failure<ManualRunCloseDto>(ManualRunErrors.NotFound);
            }

            if (!set.Active)
            {
                return Result.Failure<ManualRunCloseDto>(ManualRunErrors.ReleaseNotActive);
            }

            componentsHash = ReleaseComponentSet.Hash(set.Components);
        }

        var rows = (await db.QueryAsync<ManualSnapshotSqlRow>(
            ManualRunCloseSql.ReadSnapshot,
            new { org_id = orgId, project_id = locked.ProjectId, run_id = runId },
            cancellationToken).ConfigureAwait(false))
            .Select(r => new ManualSnapshotRow(
                r.ManualTestCaseId,
                r.AuthoringVersionId,
                r.RunCaseId,
                r.ResultId,
                r.Status,
                r.ExecutedAt,
                ParseFiles(r.Files)))
            .ToList();

        var revisionId = Guid.CreateVersion7();
        var contentHash = ManualEvidenceSnapshot.ContentHash(runId, locked.ReleaseId, componentsHash, rows);
        var inserted = await db.QuerySingleOrDefaultAsync<ManualRevisionInsertRow>(
            ManualRunCloseSql.InsertRevision,
            new
            {
                id = revisionId,
                org_id = orgId,
                project_id = locked.ProjectId,
                run_id = runId,
                release_id = locked.ReleaseId,
                release_components_hash = componentsHash,
                results = ManualEvidenceSnapshot.ResultsJson(rows),
                content_hash = contentHash,
                canonical_version = ManualEvidenceSnapshot.CanonicalVersion,
            },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the evidence revision insert returned no row");

        await db.ExecuteAsync(
            ManualRunCloseSql.CloseRun,
            new
            {
                org_id = orgId,
                run_id = runId,
                closed_at = DateTime.SpecifyKind(inserted.ClosedAt, DateTimeKind.Utc),
                release_components_hash = componentsHash,
            },
            cancellationToken).ConfigureAwait(false);

        Describe(runId, revisionId, locked);
        if (locked.ReleaseId is { } bound)
        {
            await outbox.EnqueueAsync(
                ManualRunClosedContract.OutboxTaskType,
                ManualRunClosedContract.PayloadJson(bound, runId, revisionId),
                ManualRunClosedContract.AggregateType,
                runId,
                ManualRunClosedContract.IdempotencyKey(runId),
                cancellationToken).ConfigureAwait(false);
        }

        return Result.Success(new ManualRunCloseDto(
            runId,
            revisionId,
            locked.ReleaseId,
            contentHash,
            rows.Count,
            rows.Count(r => r.ResultId is null)));
    }

    // The file aggregate of the snapshot row is a json array of {artifact_id, sha256}.
    private static List<ManualSnapshotFile> ParseFiles(string filesJson)
    {
        using var document = JsonDocument.Parse(filesJson);
        return document.RootElement.EnumerateArray()
            .Select(e => new ManualSnapshotFile(
                e.GetProperty("artifact_id").GetGuid(),
                e.GetProperty("sha256").GetString()!))
            .ToList();
    }

    // Ids only: the revision holds results and no note, tester or build label reaches the trail.
    private void Describe(Guid runId, Guid revisionId, ManualRunLockRow locked)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["run_id"] = runId.ToString("D"),
            ["manual_evidence_revision_id"] = revisionId.ToString("D"),
        };
        if (locked.ReleaseId is { } releaseId)
        {
            metadata["release_id"] = releaseId.ToString("D");
        }

        audit.Describe(new AuditObject("manual_run", runId.ToString("D"), Metadata: metadata, ProjectId: locked.ProjectId));
    }
}
