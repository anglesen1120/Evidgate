using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Domain;
using Evidgate.Modules.Policy.Infrastructure.Persistence;

namespace Evidgate.Modules.Policy.Application.Releases;

/// <summary>Aggregates one release's per-component decisions into an append-only <c>release_decision</c> row.</summary>
/// <param name="ReleaseId">The release to aggregate.</param>
internal sealed record AggregateReleaseDecisionCommand(Guid ReleaseId);

/// <summary>
/// Handler of <see cref="AggregateReleaseDecisionCommand"/>. Only the outbox consumers call it, inside the task's tenant
/// scope; no route does, so a read can never write. It reads the release side through the Orchestrator contracts, the
/// newest live verdicts in one statement, resolves the project's active policy and inserts with
/// <c>on conflict do nothing</c>: a redelivered task, or a second event for the same inputs, reads the stored row back.
/// </summary>
internal sealed partial class AggregateReleaseDecisionCommandHandler(
    IReleaseAggregationReader releases,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IReleaseComponentSetReader components,
    IManualEvidenceReader manualEvidence)
{
    private static readonly JsonSerializerOptions HashOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>
    /// Returns the id of the stored aggregate (new or existing), or null when there is nothing to store: the release is
    /// not visible, a draft under a manual policy, or none of its components has a live verdict under an automated one.
    /// </summary>
    /// <param name="command">The release to aggregate.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<Guid?> Handle(AggregateReleaseDecisionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Policy, nameof(AggregateReleaseDecisionCommand));

        var orgId = scopes.Require().OrgId;
        await LockAsync(command.ReleaseId, orgId, cancellationToken).ConfigureAwait(false);
        var inputs = await releases.GetInputsAsync(command.ReleaseId, cancellationToken).ConfigureAwait(false);
        if (inputs is null)
        {
            return null;
        }

        var active = await ReleaseEvidencePolicyReader.ReadActiveAsync(db, orgId, inputs.ProjectId, cancellationToken).ConfigureAwait(false);
        return active is { IsManual: true }
            ? await AggregateManualAsync(inputs, active, orgId, cancellationToken).ConfigureAwait(false)
            : await AggregateVerdictsAsync(inputs, active, orgId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles <c>orchestrator.release.activated</c>: a release that became active under an automated policy writes
    /// nothing until a verdict or binding exists, so the trigger returns before taking any lock or reading bindings.
    /// </summary>
    /// <param name="releaseId">The release that became active.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async ValueTask<Guid?> HandleActivatedAsync(Guid releaseId, CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var projectId = await releases.GetProjectIdAsync(releaseId, cancellationToken).ConfigureAwait(false);
        if (projectId is not { } project)
        {
            return null;
        }

        var active = await ReleaseEvidencePolicyReader.ReadActiveAsync(db, orgId, project, cancellationToken).ConfigureAwait(false);
        if (active is null || !active.IsManual)
        {
            return null;
        }

        return await Handle(new AggregateReleaseDecisionCommand(releaseId), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask LockAsync(Guid releaseId, Guid orgId, CancellationToken cancellationToken) =>
        await db.ScalarAsync<int?>(
            ReleaseDecisionSql.LockRelease,
            new { lock_key = $"release_decision:{orgId:N}:{releaseId:N}" },
            cancellationToken).ConfigureAwait(false);

    private async ValueTask<Guid?> AggregateVerdictsAsync(
        ReleaseAggregationInputs inputs,
        ReleaseEvidencePolicy? active,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        var aggregate = await AggregateAutomatedAsync(inputs, orgId, cancellationToken).ConfigureAwait(false);
        // With no verdict left (a replacement run is bound but not evaluated yet) the release keeps the revision of its
        // last aggregate, so the stale decision is superseded by an incomplete one instead of staying current.
        var candidate = aggregate.PolicyRevisionId
            ?? await db.QuerySingleOrDefaultAsync<Guid?>(
                ReleaseDecisionSql.LastPolicyRevision,
                new { org_id = orgId, release_id = inputs.ReleaseId },
                cancellationToken).ConfigureAwait(false);
        if (candidate is not { } policyRevisionId)
        {
            return null;
        }

        // An older verdict or aggregate may name a manual revision; automated facts must not be stored under it.
        if (active is not null && policyRevisionId != active.Id)
        {
            var named = await ReleaseEvidencePolicyReader
                .ReadByIdAsync(db, orgId, inputs.ProjectId, policyRevisionId, cancellationToken)
                .ConfigureAwait(false);
            if (named is { IsManual: true })
            {
                policyRevisionId = active.Id;
            }
        }

        return await StoreAsync(inputs.ReleaseId, orgId, policyRevisionId, aggregate, manual: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReleaseAggregate> AggregateAutomatedAsync(
        ReleaseAggregationInputs inputs,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        var componentFacts = inputs.Components.Select(c => (c.ComponentKey, c.Digest)).ToList();
        if (inputs.BindingsExceeded)
        {
            return ReleaseAggregationRules.Exceeded(componentFacts);
        }

        var runIds = inputs.Bindings
            .Where(b => !string.Equals(b.Purpose, "replay", StringComparison.Ordinal))
            .Select(b => b.RunId)
            .Distinct()
            .ToArray();
        var verdicts = runIds.Length == 0
            ? []
            : (await db.QueryAsync<VerdictRow>(
                    ReleaseDecisionSql.LiveVerdicts,
                    new { org_id = orgId, ids = runIds },
                    cancellationToken).ConfigureAwait(false))
                .ToDictionary(
                    v => v.RunId,
                    v => new AggregationVerdict(v.RunId, v.EvaluationId, v.EvidenceRevision, v.PolicyRevisionId, v.Decision));

        return ReleaseAggregationRules.Aggregate(
            componentFacts,
            [.. inputs.Bindings.Select(b => new AggregationBinding(b.RunId, b.ComponentKey, b.Purpose, b.RunDigest))],
            verdicts);
    }

    private async ValueTask<Guid?> StoreAsync(
        Guid releaseId,
        Guid orgId,
        Guid policyRevisionId,
        ReleaseAggregate aggregate,
        ManualInputsDocument? manual,
        CancellationToken cancellationToken)
    {
        var manualJson = manual is null ? null : JsonSerializer.Serialize(manual, HashOptions);
        var manualHash = manualJson is null ? null : CanonicalHash.Compute(manualJson);
        var componentsJson = JsonSerializer.Serialize(aggregate.Components);
        var inputsHash = InputsHash(releaseId, policyRevisionId, aggregate.Components, manual);
        var id = Guid.CreateVersion7();
        var inserted = await db.QuerySingleOrDefaultAsync<Guid?>(
            ReleaseDecisionSql.Insert,
            new
            {
                id,
                org_id = orgId,
                release_id = releaseId,
                policy_revision_id = policyRevisionId,
                component_evaluations = componentsJson,
                completeness = aggregate.Completeness,
                decision = aggregate.Decision,
                reasons = string.Join(EvaluationSql.ArraySeparator, aggregate.Reasons),
                array_separator = EvaluationSql.ArraySeparator,
                inputs_hash = inputsHash,
                manual_inputs = manualJson ?? string.Empty,
                manual_inputs_hash = manualHash ?? string.Empty,
            },
            cancellationToken).ConfigureAwait(false);
        if (inserted is not null)
        {
            return inserted;
        }

        return await db.QuerySingleOrDefaultAsync<Guid?>(
            ReleaseDecisionSql.Winner,
            new { org_id = orgId, release_id = releaseId, policy_revision_id = policyRevisionId, inputs_hash = inputsHash },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"the conflicting release decision of release {releaseId:D} could not be read back, so the task is retried");
    }

    /// <summary>
    /// <c>sha256:&lt;hex&gt;</c> over the RFC 8785 form of the release, the policy revision and the component facts,
    /// with the manual inputs document included only when the policy reads manual evidence.
    /// </summary>
    internal static string InputsHash(
        Guid releaseId,
        Guid policyRevisionId,
        IReadOnlyList<ComponentEvaluation> components,
        ManualInputsDocument? manual = null) =>
        CanonicalHash.Compute(manual is null
            ? JsonSerializer.Serialize(
                new { release_id = releaseId, policy_revision_id = policyRevisionId, component_evaluations = components },
                HashOptions)
            : JsonSerializer.Serialize(
                new { release_id = releaseId, policy_revision_id = policyRevisionId, component_evaluations = components, manual_inputs = manual },
                HashOptions));

    private sealed class VerdictRow
    {
        public Guid RunId { get; set; }

        public Guid EvaluationId { get; set; }

        public int EvidenceRevision { get; set; }

        public Guid PolicyRevisionId { get; set; }

        public string Decision { get; set; } = string.Empty;
    }
}
