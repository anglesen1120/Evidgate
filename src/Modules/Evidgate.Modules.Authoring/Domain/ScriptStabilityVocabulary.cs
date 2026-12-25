namespace Evidgate.Modules.Authoring.Domain;

/// <summary>The closed vocabularies of script stability, written to and read from <c>generated_script_run</c>.</summary>
internal static class ScriptStabilityVocabulary
{
    /// <summary>The script states the stability evaluation moves along.</summary>
    internal static class State
    {
        internal const string Draft = "draft";
        internal const string Active = "active";
        internal const string Flaky = "flaky";
        internal const string Retired = "retired";
    }

    /// <summary>What one counted run showed, plus <see cref="Excluded"/> for a run that does not count.</summary>
    internal static class Outcome
    {
        internal const string Green = "green";
        internal const string RetryGreen = "retry_green";
        internal const string Red = "red";
        internal const string Excluded = "excluded";
    }

    /// <summary>Why a run does not count.</summary>
    internal static class Reason
    {
        internal const string ScriptRetired = "script_retired";
        internal const string OriginNotCi = "origin_not_ci";
        internal const string ForkRun = "fork_run";
        internal const string HashMismatch = "hash_mismatch";
        internal const string NoLinkedCase = "no_linked_case";
        internal const string CaseNotRun = "case_not_run";
        internal const string BuildIncomplete = "build_incomplete";
        internal const string BeforeApproval = "before_approval";
    }

    /// <summary>What the newest counted runs of one build say.</summary>
    internal static class Signal
    {
        internal const string Stable = "stable";
        internal const string Unstable = "unstable";
        internal const string Insufficient = "insufficient";
        internal const string NoEvidence = "no_evidence";
    }

    /// <summary>The origin a run declared at create.</summary>
    internal const string OriginCi = "ci";

    /// <summary>A run Evidgate executed itself; it counts like a CI run.</summary>
    internal const string OriginHosted = "hosted";
}

/// <summary>
/// The build a run tested: two runs count towards one streak only when all four values are equal.
/// </summary>
/// <param name="TestCommit">The commit the run declared.</param>
/// <param name="EnvironmentRevisionId">The environment revision of the run.</param>
/// <param name="ComponentsHash">The <c>sha256:</c> hash of the canonical component map.</param>
/// <param name="CaseRevisionId">The case revision the run planned.</param>
internal sealed record ScriptBuild(string TestCommit, Guid EnvironmentRevisionId, string ComponentsHash, Guid CaseRevisionId);
