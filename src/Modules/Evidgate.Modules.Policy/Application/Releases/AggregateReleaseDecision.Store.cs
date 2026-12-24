using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Policy.Domain;
using Evidgate.Modules.Policy.Infrastructure.Persistence;

namespace Evidgate.Modules.Policy.Application.Releases;

internal sealed partial class AggregateReleaseDecisionCommandHandler
{
    private async ValueTask<Guid?> StoreAsync(
        Guid releaseId,
        Guid orgId,
        Guid policyRevisionId,
        ReleaseAggregate aggregate,
        ManualInputsDocument? manual,
        CancellationToken cancellationToken)
    {
        var manualJson = manual is null ? null : JsonSerializer.Serialize(manual, HashOptions);
        var row = new
        {
            org_id = orgId,
            release_id = releaseId,
            policy_revision_id = policyRevisionId,
            component_evaluations = JsonSerializer.Serialize(aggregate.Components),
            completeness = aggregate.Completeness,
            decision = aggregate.Decision,
            reasons = string.Join(EvaluationSql.ArraySeparator, aggregate.Reasons),
            array_separator = EvaluationSql.ArraySeparator,
            manual_inputs = manualJson ?? string.Empty,
            manual_inputs_hash = manualJson is null ? string.Empty : CanonicalHash.Compute(manualJson),
        };
        var inputsHash = InputsHash(releaseId, policyRevisionId, aggregate.Components, manual);
        if (await InsertAsync(inputsHash).ConfigureAwait(false) is { } inserted)
        {
            return inserted;
        }

        var newest = await db.QuerySingleOrDefaultAsync<NewestRow>(ReleaseDecisionSql.Newest, row, cancellationToken)
            .ConfigureAwait(false) ?? throw Unreadable(releaseId);
        if (newest.Same)
        {
            return newest.Id;
        }

        if (manual is null && !newest.Manual)
        {
            return await db.QuerySingleOrDefaultAsync<Guid?>(
                ReleaseDecisionSql.Winner,
                new { org_id = orgId, release_id = releaseId, policy_revision_id = policyRevisionId, inputs_hash = inputsHash },
                cancellationToken).ConfigureAwait(false) ?? throw Unreadable(releaseId);
        }

        // The release returned to inputs it had before. That state must become the served decision again, so it is
        // appended under a key naming the row it replaces.
        var superseding = CanonicalHash.Compute(JsonSerializer.Serialize(new { inputs_hash = inputsHash, supersedes = newest.Id }, HashOptions));
        return await InsertAsync(superseding).ConfigureAwait(false) ?? throw Unreadable(releaseId);

        Task<Guid?> InsertAsync(string hash) =>
            db.QuerySingleOrDefaultAsync<Guid?>(
                ReleaseDecisionSql.Insert,
                new
                {
                    id = Guid.CreateVersion7(),
                    row.org_id,
                    row.release_id,
                    row.policy_revision_id,
                    row.component_evaluations,
                    row.completeness,
                    row.decision,
                    row.reasons,
                    row.array_separator,
                    inputs_hash = hash,
                    row.manual_inputs,
                    row.manual_inputs_hash,
                },
                cancellationToken);
    }

    private static InvalidOperationException Unreadable(Guid releaseId) =>
        new($"the conflicting release decision of release {releaseId:D} could not be read back, so the task is retried");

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

    private sealed class NewestRow
    {
        public Guid Id { get; set; }

        public bool Manual { get; set; }

        public bool Same { get; set; }
    }
}
