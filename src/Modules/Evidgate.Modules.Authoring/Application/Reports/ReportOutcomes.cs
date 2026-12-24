namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>The outcomes an automated case can show in a report. Only <see cref="Passed"/> reads as passed.</summary>
internal static class ReportOutcomes
{
    internal const string Passed = "passed";
    internal const string Failed = "failed";
    internal const string TimedOut = "timed_out";
    internal const string Error = "error";
    internal const string Blocked = "blocked";
    internal const string Skipped = "skipped";

    /// <summary>Passed only after an earlier attempt failed.</summary>
    internal const string Flaky = "flaky";

    /// <summary>A recorded status this report has no word for.</summary>
    internal const string Unknown = "unknown";

    /// <summary>Planned, with no attempt in the evidence the decision read.</summary>
    internal const string NoResult = "no_result";

    /// <summary>The order the counts are shown in.</summary>
    internal static readonly string[] Ordered = [Passed, Failed, TimedOut, Error, Blocked, Skipped, Flaky, Unknown, NoResult];

    // Worst first: a case whose executions differ shows the first of these that any of them has.
    private static readonly string[] Severity = [Failed, Error, TimedOut, Blocked, Unknown, NoResult, Flaky, Skipped, Passed];

    /// <summary>The outcome of one planned execution.</summary>
    /// <param name="status">The latest admitted attempt's status, or null when there is none.</param>
    /// <param name="flaky">True when that attempt passed after an earlier failure.</param>
    internal static string Of(string? status, bool flaky) => status switch
    {
        null => NoResult,
        Passed => flaky ? Flaky : Passed,
        Failed or TimedOut or Error or Blocked or Skipped => status,
        _ => Unknown,
    };

    /// <summary>The worse of two outcomes, so one passing execution never hides another that did not pass.</summary>
    internal static string Worst(string first, string second) =>
        Array.IndexOf(Severity, first) <= Array.IndexOf(Severity, second) ? first : second;
}
