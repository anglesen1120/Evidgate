using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The <c>healing.generate_candidates</c> consumer. It opens its own tenant transactions because the page outline is
/// read from and the patch files are written to the object store, which no transaction may be open across: one reads
/// and is dropped, one writes and commits. A generation that may not mint ends the task with a counted reason; a
/// failure retries and dead-letters under the queue's own rules, and a redelivery finds its candidates and adds none.
/// </summary>
internal sealed partial class GenerateCandidatesTaskHandler(
    ITenantScopeFactory scopes,
    IServiceScopeFactory serviceScopes,
    IIncidentSnapshotReader snapshots,
    ILogger<GenerateCandidatesTaskHandler> logger) : ITransactionlessTaskHandler<GenerateCandidatesPayload>
{
    /// <inheritdoc />
    public string TaskType => IncidentTasks.GenerateCandidates;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        GenerateCandidatesPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.OrgId != orgId)
        {
            // The row's org is the only identity the work may run under; a payload naming another is a misrouted row.
            throw new InvalidOperationException(
                "the healing.generate_candidates task names another org than its row, so nothing is generated");
        }

        if (payload.ProjectId == Guid.Empty || payload.IncidentId == Guid.Empty)
        {
            throw new InvalidOperationException("the healing.generate_candidates task names no project or incident");
        }

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, "GenerateCandidates");
        var (basis, stop) = await PrepareAsync(orgId, payload, cancellationToken).ConfigureAwait(false);
        if (basis is null)
        {
            Stopped(payload.IncidentId, stop!);
            return;
        }

        var outline = await snapshots.ReadAsync(orgId, payload.ProjectId, payload.IncidentId, cancellationToken)
            .ConfigureAwait(false);
        var rules = LocatorRules.Propose(
            new LocatorRuleInput(basis.Old, basis.Action, OutlineOf(outline.Page), basis.EarlierTestIds));
        if (rules.Proposals.Count == 0)
        {
            Stopped(payload.IncidentId, CandidateStop.Of(rules.Refusal!.Value));
            return;
        }

        var drafts = basis.Drafts(rules.Proposals);
        if (drafts.Count == 0)
        {
            return;
        }

        var stored = await StoreAsync(orgId, payload.ProjectId, drafts, cancellationToken).ConfigureAwait(false);
        await MintAsync(orgId, payload, basis, stored, cancellationToken).ConfigureAwait(false);
    }

    // An element's subtree is not the searched document, and an outline written as the test ended proves nothing.
    private static LocatorOutline? OutlineOf(IncidentSnapshotPage? page) =>
        page is null || page.Scope == IncidentSnapshotScope.Element
            ? null
            : new LocatorOutline(
                page.Scope == IncidentSnapshotScope.Page,
                page.Truncated,
                [.. page.Nodes.Select(node => new OutlineNode(node.Role, node.Name))]);

    private async Task<(CandidateBasis? Basis, string? Stop)> PrepareAsync(
        Guid orgId, GenerateCandidatesPayload payload, CancellationToken cancellationToken)
    {
        await using var tenant = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        await using var services = serviceScopes.CreateAsyncScope();
        return await services.ServiceProvider.GetRequiredService<CandidatePreparer>()
            .PrepareAsync(payload.ProjectId, payload.IncidentId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<StoredCandidate>> StoreAsync(
        Guid orgId, Guid projectId, IReadOnlyList<CandidateDraft> drafts, CancellationToken cancellationToken)
    {
        await using var services = serviceScopes.CreateAsyncScope();
        var files = services.ServiceProvider.GetRequiredService<IPatchArtifactWriter>();
        var stored = new List<StoredCandidate>(drafts.Count);
        foreach (var draft in drafts)
        {
            var file = await files.StoreAsync(orgId, projectId, draft.Patch, cancellationToken).ConfigureAwait(false);
            stored.Add(new StoredCandidate(draft, file));
        }

        return stored;
    }

    private async Task MintAsync(
        Guid orgId,
        GenerateCandidatesPayload payload,
        CandidateBasis basis,
        IReadOnlyList<StoredCandidate> stored,
        CancellationToken cancellationToken)
    {
        CandidateMintResult result;
        await using (var tenant = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false))
        {
            await using var services = serviceScopes.CreateAsyncScope();
            result = await services.ServiceProvider.GetRequiredService<CandidateMinter>()
                .MintAsync(payload, basis, stored, cancellationToken)
                .ConfigureAwait(false);
            await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Counted after the commit, so a rolled back attempt adds nothing.
        foreach (var strategy in result.Strategies)
        {
            EvidgateTelemetry.RecordHealingCandidateMinted(strategy);
        }

        if (result.Strategies.Count > 0)
        {
            LogMinted(logger, payload.IncidentId, result.Strategies.Count);
        }

        if (result.Stop is { } stop)
        {
            Stopped(payload.IncidentId, stop);
        }
    }

    private void Stopped(Guid incidentId, string reason)
    {
        EvidgateTelemetry.RecordHealingCandidateRejected(reason);
        LogStopped(logger, incidentId, reason);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "incident {IncidentId} candidate generation wrote {Count} candidate(s)")]
    private static partial void LogMinted(ILogger logger, Guid incidentId, int count);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "incident {IncidentId} candidate generation stopped: {Reason}")]
    private static partial void LogStopped(ILogger logger, Guid incidentId, string reason);
}
