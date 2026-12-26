using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationRunStore
{
    private sealed record ReadAnswer(
        GenerationOutput? Output,
        IReadOnlyList<GenerationTarget> Targets,
        GenerationTerminal? Refusal);

    // Judges an answer inside the write transaction: the rows it was asked about are locked and read again, so one
    // accepted, edited or deleted while the provider answered keeps what happened to it.
    private async Task<ReadAnswer> ReadAnswerAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        string? content,
        GenerationSource? sent,
        CancellationToken cancellationToken)
    {
        var criteria = await ReadCriteriaAsync(orgId, projectId, row.AiSettingsRef, cancellationToken).ConfigureAwait(false);
        var refs = ParseInputRefs(row.InputRefs);
        var spec = RunSpec(row, refs);
        if (criteria is null || spec is null)
        {
            return Unwritten("input_unavailable");
        }
        GenerationSource? current = null;
        if (spec.IsTargeted)
        {
            if (refs.TargetKind is { } kind)
            {
                await AcceptGenerationDrafts.LockAsync(
                    db,
                    AuthoringWireValues.EntityKindName(kind),
                    orgId,
                    projectId,
                    [.. refs.TargetIds],
                    cancellationToken).ConfigureAwait(false);
            }

            current = await ReadSourceAsync(orgId, row, spec, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return Unwritten("stale_target");
            }
        }

        var output = GenerationOutput.Parse(
            spec,
            schemas.Value,
            content,
            current?.ChecklistItemIds ?? refs.ItemIds,
            current?.Targets ?? [],
            criteria,
            sent?.Records ?? []);
        return output is null
            ? new ReadAnswer(null, [], new GenerationTerminal(
                "failed", "llm_schema_violation", GenerationRunMapping.ValidateStage, "llm_schema_violation", false, null, null))
            : new ReadAnswer(output, current?.Targets ?? [], null);
    }

    private static ReadAnswer Unwritten(string code) =>
        new(null, [], GenerationRunMapping.FromValidationFailure(code, GenerationRunMapping.ValidateStage));
}
