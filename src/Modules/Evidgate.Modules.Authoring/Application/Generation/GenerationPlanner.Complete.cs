using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Generation;

namespace Evidgate.Modules.Authoring.Application.Generation;

internal sealed partial class GenerationPlanner
{
    // The steps every action ends with: the size bound, the values a send would change and the role text screen.
    private (PreparedGeneration? Prepared, Error? Error) Complete(
        GenerationAsk ask,
        GenerationActionSpec spec,
        GenerationSource source,
        AiSettingsView settings,
        ResolvedProfile? profile,
        Error? refusal)
    {
        var note = PreparedNote(ask);
        var profileText = profile is null ? null : GenerationEnvelopeBuilder.PromptText(profile.Document.ToJson());
        var envelope = GenerationEnvelopeBuilder.Build(
            source, GenerationEnvelopeBuilder.PromptText(settings.Settings.ToJson()), profileText, note);
        if (!GenerationEnvelopeBuilder.Fits(envelope))
        {
            return (null, GenerationErrors.Invalid(spec.InputPath, "input_too_large", "the input exceeds the generation size limit"));
        }

        if (spec.IsTargeted && refusal is null && MaskedTarget(ask, source) is { } masked)
        {
            return (null, masked);
        }

        var (redactedNote, textRefusal) = refusal is null ? ScreenRoleText(profile, profileText, note) : (null, null);
        var inputChars = envelope.Inputs.Sum(input => (long)input.Text.Length) + spec.Instructions.Length;
        return (new PreparedGeneration(spec, source, settings, profile, redactedNote, refusal ?? textRefusal, inputChars), null);
    }
}
