using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain.Changes;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Changes;

/// <summary>
/// Apply a selection of pending changes as one version (<c>POST …/authoring/changes:apply</c>, 13.1.2 §5):
/// <paramref name="IfMatch"/> is the batch ETag the selection was read with, and every selected change commits or none
/// does.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ChangeIds">The selected pending changes, 1..200.</param>
/// <param name="Body">The parsed request body, read for the optional batch <c>reason</c>.</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: the batch ETag of the selection.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record ApplyAuthoringChangesCommand(
    Guid ProjectId,
    IReadOnlyList<Guid> ChangeIds,
    JsonElement Body,
    string? IfMatch,
    string IdempotencyKey) : ICommand<Result<ApplyAuthoringChangesResponse>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="ApplyAuthoringChangesCommand"/>: one transaction that locks the changes, locks the union of
/// their affected items, refuses a stale selection or a non-empty delete target without writing, then writes one
/// <c>batch_id</c>'s versions and flips every selected row to <c>applied</c>.
/// </summary>
/// <remarks>
/// The two lock statements sort before they lock, and the item statement covers the union of every change's affected set
/// — targets <b>and</b> payload items — so two appliers take the same rows in the same order and a stale selection is
/// found by the item versions, not only by the header. Every refusal happens before the first write: the pipeline rolls
/// the transaction back on a failed <see cref="Result"/>, and the handler additionally proves the "nothing written"
/// answer by checking first.
/// </remarks>
[AuditedAction("authoring.change.apply")]
[Permission(Permissions.Authoring.Write)]
internal sealed partial class ApplyAuthoringChangesCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    AuthoringVersionWriter writer,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<ApplyAuthoringChangesCommand, Result<ApplyAuthoringChangesResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ApplyAuthoringChangesResponse>> Handle(
        ApplyAuthoringChangesCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ApplyAuthoringChangesCommand));

        ArgumentNullException.ThrowIfNull(command);

        var (admitted, rejection) = await AdmitAsync(command, cancellationToken).ConfigureAwait(false);
        if (rejection is not null || admitted is null)
        {
            return Refuse(rejection!);
        }

        var (prepared, refusal) = await PrepareAsync(command, admitted, cancellationToken).ConfigureAwait(false);
        if (refusal is not null || prepared is null)
        {
            return Refuse(refusal!);
        }

        var batchId = Guid.CreateVersion7();
        var (written, writeError) = await WriteAsync(command, admitted, batchId, prepared, cancellationToken)
            .ConfigureAwait(false);
        if (writeError is not null || written is null)
        {
            return Refuse(writeError!);
        }

        RecordApplied(batchId, command.ChangeIds.Count);
        return Result.Success(new ApplyAuthoringChangesResponse(
            batchId,
            command.ChangeIds,
            written.Versions,
            written.Lineage,
            clock.GetUtcNow()));
    }

    /// <summary>What the request itself proves before any row is locked: scope, selection, tag, caller and reason.</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async ValueTask<(AdmittedApply? Admitted, Error? Error)> AdmitAsync(
        ApplyAuthoringChangesCommand command,
        CancellationToken cancellationToken)
    {
        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return (null, scopeError);
        }

        if (AuthoringChangeApplyRules.SelectionError(command.ChangeIds) is { } selectionError)
        {
            return (null, selectionError);
        }

        if (AuthoringChangeApplyRules.NormalizeTag(command.IfMatch) is not { } presented)
        {
            return (null, AuthoringChangeApplyRules.MissingIfMatch());
        }

        var orgId = scopes.Require().OrgId;

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, command.ProjectId, cancellationToken).ConfigureAwait(false)
            is { } missingProject)
        {
            return (null, missingProject);
        }

        if (await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false)
            is not { } actor)
        {
            return (null, Error.Forbidden("applying pending changes needs an active membership in this organization"));
        }

        return AuthoringReasonText.ReadOptional(command.Body, out var batchReason) is { } reasonError
            ? (null, reasonError)
            : (new AdmittedApply(orgId, actor, presented, batchReason), null);
    }

    /// <summary>
    /// Every write of the batch: merge and split first (cases move before their item is soft-deleted), then the plain
    /// changes, then the flip of the selected rows. A refusal rolls the transaction back.
    /// </summary>
    /// <param name="command">The command.</param>
    /// <param name="admitted">The admitted request.</param>
    /// <param name="batchId">The batch of this call.</param>
    /// <param name="prepared">The locked plan.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async ValueTask<(WrittenApply? Written, Error? Error)> WriteAsync(
        ApplyAuthoringChangesCommand command,
        AdmittedApply admitted,
        Guid batchId,
        PreparedAuthoringApply prepared,
        CancellationToken cancellationToken)
    {
        var (orgId, actor, _, batchReason) = admitted;
        var run = new StructureRun(orgId, command.ProjectId, batchId, actor, batchReason, prepared);

        if (await ExecuteStructureAsync(run, cancellationToken).ConfigureAwait(false) is { } structureError)
        {
            return (null, structureError);
        }

        var (written, writeError) = await AppendAsync(orgId, command.ProjectId, batchId, actor, prepared.Plan, cancellationToken)
            .ConfigureAwait(false);
        if (writeError is not null || written is null)
        {
            return (null, writeError);
        }

        run.Versions.AddRange(written);

        return await FlipAsync(orgId, command.ProjectId, batchId, actor, command.ChangeIds, cancellationToken)
                .ConfigureAwait(false) != command.ChangeIds.Count
            ? (null, AuthoringChangeApplyRules.ChangeNotPending())
            : (new WrittenApply(
                run.Versions,
                [.. run.Lineage.Select(row => new AppliedAuthoringLineageDto(row.FromItemId, row.ToItemId, row.Relation))]), null);
    }

    /// <summary>The audit row of the batch, and its counters once it commits.</summary>
    /// <param name="batchId">The batch of this call.</param>
    /// <param name="batchSize">How many changes it applied.</param>
    private void RecordApplied(Guid batchId, int batchSize)
    {
        audit.Describe(new AuditObject(
            "authoring_change",
            batchId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["count"] = batchSize.ToString(CultureInfo.InvariantCulture),
                ["outcome"] = AuthoringApplyOutcomes.Applied,
            }));

        scopes.Require().AfterCommit(() =>
        {
            EvidgateTelemetry.RecordAuthoringApply(AuthoringApplyOutcomes.Applied);
            EvidgateTelemetry.RecordAuthoringApplyBatchSize(batchSize);
        });
    }

    /// <summary>The one version write of the batch, through the module's writer; a comment-only batch writes none.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="batchId">The batch of this call.</param>
    /// <param name="actor">The caller's membership.</param>
    /// <param name="plan">The plan of the selection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async ValueTask<(IReadOnlyList<AppliedAuthoringVersionDto>? Versions, Error? Error)> AppendAsync(
        Guid orgId,
        Guid projectId,
        Guid batchId,
        Guid actor,
        AuthoringChangePlan plan,
        CancellationToken cancellationToken)
    {
        if (plan.Writes.Count == 0)
        {
            return ([], null);
        }

        var appended = await writer
            .AppendAsync(orgId, projectId, batchId, actor, plan.Writes, context: null, cancellationToken)
            .ConfigureAwait(false);

        return appended.IsSuccess
            ? ([.. appended.Value!.Versions.Select(ToVersionDto)], null)
            : (null, appended.Error);
    }

    /// <summary>Flips every selected row to <c>applied</c> under the batch, answering how many rows moved.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="batchId">The batch of this call.</param>
    /// <param name="actor">The caller's membership.</param>
    /// <param name="changeIds">The selection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private Task<int> FlipAsync(
        Guid orgId,
        Guid projectId,
        Guid batchId,
        Guid actor,
        IReadOnlyList<Guid> changeIds,
        CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            AuthoringChangeApplySql.ApplyChanges,
            new { org_id = orgId, project_id = projectId, batch_id = batchId, actor, ids = changeIds.ToArray() },
            cancellationToken);

    /// <summary>Answers a refusal, counting it under the plan's closed outcome vocabulary.</summary>
    /// <param name="error">The refusal.</param>
    private static Result<ApplyAuthoringChangesResponse> Refuse(Error error)
    {
        if (error.Status is 412)
        {
            EvidgateTelemetry.RecordAuthoringApply(AuthoringApplyOutcomes.Stale);
        }
        else if (error.Status is 409)
        {
            EvidgateTelemetry.RecordAuthoringApply(AuthoringApplyOutcomes.Conflict);
        }

        return Result.Failure<ApplyAuthoringChangesResponse>(error);
    }
}

/// <summary>The closed <c>outcome</c> vocabulary of the apply counter (13.1.2 §8): never a change type or an id.</summary>
internal static class AuthoringApplyOutcomes
{
    /// <summary>The batch committed.</summary>
    internal const string Applied = "applied";

    /// <summary>A precondition failed: the selection or an affected item moved.</summary>
    internal const string Stale = "stale";

    /// <summary>A selected change already left <c>pending</c>.</summary>
    internal const string Conflict = "conflict";
}
