using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Authoring.Application.Generation;

// The two actions that read stored results: the same plan as every action, with their own source and language rule.
internal sealed partial class GenerationPlanner
{
    private static Error? ValidateResults(GenerationAsk ask)
    {
        if (ask.Action is GenerationActionSpec.ReleaseSummaryAction)
        {
            return ask.ReleaseId is null || ask.ReleaseId == Guid.Empty
                ? GenerationErrors.Invalid("/release_id", "required", "a release id is required")
                : null;
        }

        if (ask.RunId is null || ask.RunId == Guid.Empty)
        {
            return GenerationErrors.Invalid("/run_id", "required", "a run id is required");
        }

        return ask.EvidenceRevision is < 1
            ? GenerationErrors.Invalid("/evidence_revision", "invalid", "the evidence revision must be positive")
            : null;
    }

    private async Task<(PreparedGeneration? Prepared, Error? Error)> PrepareResultTextAsync(
        Guid orgId,
        GenerationAsk ask,
        GenerationActionSpec spec,
        CancellationToken cancellationToken)
    {
        // The text restates results, so the permission to read them comes before any of them is read or priced.
        if (await ResultTextPermissions
                .RefusalAsync(permissions, principals.Current, tenant.Require(), ask.OutputKind, cancellationToken)
                .ConfigureAwait(false) is { } forbidden)
        {
            return (null, forbidden);
        }

        var settings = await inputs.EffectiveSettingsAsync(orgId, ask.ProjectId, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return (null, AuthoringRules.ProjectNotFound);
        }

        if (ask.TargetLanguage is { } asked && !settings.Settings.Languages.Contains(asked, StringComparer.Ordinal))
        {
            return (null, GenerationErrors.Invalid(
                "/target_language", "language_not_enabled", "the language is not enabled in the project's AI settings"));
        }

        var (profile, refusal) = await ResolveProfileAsync(orgId, ask, spec, cancellationToken).ConfigureAwait(false);
        var language = ask.TargetLanguage ?? profile?.Document.Language ?? settings.Settings.Languages[0];
        var (source, sourceError) = ask.Action is GenerationActionSpec.ReleaseSummaryAction
            ? await results.ReleaseAsync(ask.ProjectId, ask.ReleaseId!.Value, language, cancellationToken)
                .ConfigureAwait(false)
            : await results.RunAsync(
                    orgId, ask.ProjectId, ask.RunId!.Value, ask.EvidenceRevision, language, cancellationToken)
                .ConfigureAwait(false);
        return source is null
            ? (null, sourceError)
            : Complete(ask, spec, source, settings, profile, refusal);
    }
}
