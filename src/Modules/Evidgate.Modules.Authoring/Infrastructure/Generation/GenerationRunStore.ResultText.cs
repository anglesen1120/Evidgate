using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationRunStore
{
    // A checked answer writes what its kind produces, in the transaction that finishes the run: drafts, or the one
    // result text row, which the database accepts only while the run is still running.
    private async Task<DraftWriteResult> WriteOutputAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        GenerationOutput output,
        IReadOnlyList<GenerationTarget> targets,
        GenerationSource? sent,
        bool fromCache,
        CancellationToken cancellationToken)
    {
        if (output.Statements.Count == 0)
        {
            return await WriteDraftsAsync(orgId, projectId, row, output, targets, fromCache, cancellationToken)
                .ConfigureAwait(false);
        }

        if (sent?.FactsJson is not { } facts)
        {
            return new DraftWriteResult(false, "[]", "input_unavailable", false);
        }

        await db.ExecuteAsync(
            AuthoringResultTextSql.Insert,
            new
            {
                id = row.Id,
                org_id = orgId,
                project_id = projectId,
                output_kind = row.OutputKind,
                statements = ResultTextDocuments.Statements(output.Statements),
                facts,
            },
            cancellationToken).ConfigureAwait(false);
        return new DraftWriteResult(true, "[]", string.Empty, false);
    }
}
