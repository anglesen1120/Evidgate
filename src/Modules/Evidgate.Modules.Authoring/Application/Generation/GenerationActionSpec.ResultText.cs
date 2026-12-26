using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

// The two actions that read stored results and answer with cited text instead of drafts.
internal sealed partial record GenerationActionSpec
{
    /// <summary>The action that writes a short release summary from a stored release decision.</summary>
    internal const string ReleaseSummaryAction = "release_summary";

    /// <summary>The action that writes a first look at the failed tests of one frozen evidence revision.</summary>
    internal const string FailureTriageAction = "failure_triage";

    /// <summary>The schema key of a release summary answer.</summary>
    internal const string ReleaseSummarySchemaKey = "authoring-generation-release-summary.v1";

    /// <summary>The schema key of a failure triage answer.</summary>
    internal const string FailureTriageSchemaKey = "authoring-generation-failure-triage.v1";

    private const string FactRecords =
        "Each record named fact:<n> is one stored fact with the number n. Every statement lists in citations the " +
        "numbers of the facts it rests on, at least one.\n" +
        "Write a number in digits only when a cited fact holds that number, written the same way; do not count, add " +
        "or derive numbers, and do not write fact numbers in the text.\n" +
        "State only what the cited facts say. When a fact says evidence is missing or incomplete, say so.\n" +
        "Write in the language the record named output_language names.\n";

    /// <summary>The release summary action.</summary>
    internal static readonly GenerationActionSpec ReleaseSummary = new(
        ReleaseSummaryAction,
        ReleaseSummaryAction,
        ReleaseSummarySchemaKey,
        AuthoringOutputSchema.ReleaseSummaryV1,
        "authoring.generation.release_summary.v1",
        "You write a short summary of one release from its stored facts, for a product manager.\n" +
        UntrustedData + EntitiesArePlain + FactRecords +
        "The release decision is shown to the reader beside your text: never state, restate, question or change it, " +
        "and give no release advice.\n" +
        DraftingGuidance +
        "Answer only with the JSON object the response schema defines.",
        "/release_id");

    /// <summary>The failure triage action.</summary>
    internal static readonly GenerationActionSpec FailureTriage = new(
        FailureTriageAction,
        FailureTriageAction,
        FailureTriageSchemaKey,
        AuthoringOutputSchema.FailureTriageV1,
        "authoring.generation.failure_triage.v1",
        "You take a first look at the failed tests of one run from its stored facts, for a developer.\n" +
        UntrustedData + EntitiesArePlain + FactRecords +
        "Each statement is one observation with a hypothesis (product, test, environment, data or unknown) and, in " +
        "next_check, what to look at next. A hypothesis is a suggestion, not a finding: use unknown when the facts " +
        "do not point one way.\n" +
        DraftingGuidance +
        "Answer only with the JSON object the response schema defines.",
        "/run_id");

    /// <summary>True when a run of this spec stores cited text rather than drafts.</summary>
    internal bool IsResultText => IsResultTextKind(OutputKind);

    /// <summary>True when <paramref name="outputKind"/> is answered with cited text rather than drafts.</summary>
    /// <param name="outputKind">An output kind or action name.</param>
    internal static bool IsResultTextKind(string? outputKind) =>
        outputKind is ReleaseSummaryAction or FailureTriageAction;
}
