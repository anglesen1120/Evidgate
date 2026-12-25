using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// <see cref="IRunScriptPins"/> over the caller's open tenant transaction. A pin is valid only against the approved
/// revision of the same project with exactly that content hash; a retired script keeps its revision, so a pin of it is
/// still accepted. The pin and evidence rows are insert-only, so a refused or rolled-back run create leaves none.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope.</param>
/// <param name="scopes">The ambient tenant scope the organisation predicate comes from.</param>
internal sealed class RunScriptPins(ITenantDb db, ITenantScopeAccessor scopes) : IRunScriptPins
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async Task<PinnedScriptRevision?> LockRevisionAsync(
        Guid projectId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<RevisionFactsRow>(
                RunScriptPinsSql.LockRevision,
                new { org_id = scopes.Require().OrgId, project_id = projectId, revision_id = revisionId },
                cancellationToken)
            .ConfigureAwait(false);

        return row is null ? null : new PinnedScriptRevision(row.ScriptId, row.ContentHash, row.TestCaseId, row.Retired);
    }

    /// <inheritdoc />
    public async Task<ScriptPinFault?> FindFaultAsync(
        Guid projectId,
        IReadOnlyList<ScriptRevisionPin> pins,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pins);
        if (pins.Count == 0)
        {
            return null;
        }

        var indexed = pins.Select((pin, index) => new { Idx = index, pin.ScriptId, pin.ContentHash });
        var fault = await db.QuerySingleOrDefaultAsync<PinFaultRow>(
                RunScriptPinsSql.FirstFault,
                new { org_id = scopes.Require().OrgId, project_id = projectId, pins = JsonSerializer.Serialize(indexed, Wire) },
                cancellationToken)
            .ConfigureAwait(false);

        return fault is null ? null : new ScriptPinFault(fault.Index, fault.Reason);
    }

    /// <inheritdoc />
    public async Task PinAsync(
        Guid projectId,
        Guid runId,
        IReadOnlyList<ScriptRevisionPin> pins,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pins);
        if (pins.Count == 0)
        {
            return;
        }

        await db.ExecuteAsync(
                RunScriptPinsSql.Pin,
                new
                {
                    org_id = scopes.Require().OrgId,
                    project_id = projectId,
                    run_id = runId,
                    pins = JsonSerializer.Serialize(pins, Wire),
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RequeueAsync(Guid projectId, Guid runId, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
                RunScriptPinsSql.Requeue,
                new { org_id = scopes.Require().OrgId, project_id = projectId, run_id = runId },
                cancellationToken)
            .ConfigureAwait(false);

    /// <inheritdoc />
    public async Task CopyAsync(Guid projectId, Guid parentRunId, Guid runId, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(
                RunScriptPinsSql.Copy,
                new { org_id = scopes.Require().OrgId, project_id = projectId, parent_run_id = parentRunId, run_id = runId },
                cancellationToken)
            .ConfigureAwait(false);
}
