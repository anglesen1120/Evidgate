using static Evidgate.Modules.Authoring.Domain.ScriptStabilityVocabulary;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>One counted run as the policy sees it.</summary>
/// <param name="Green">The run passed every required execution on its first attempt; a retry-green run is not green.</param>
/// <param name="Build">The build the run tested.</param>
/// <param name="FinishedAt">When the run first finished.</param>
internal readonly record struct ScriptStabilityRun(bool Green, ScriptBuild Build, DateTimeOffset FinishedAt = default);

/// <summary>What the policy decides about one script.</summary>
/// <param name="State">The script state after the history.</param>
/// <param name="Signal">The signal of the newest run's build.</param>
/// <param name="Build">The build of the newest counted run, or null without one.</param>
/// <param name="Greens">The best current run of consecutive green runs on one build.</param>
internal sealed record ScriptStabilityVerdict(string State, string Signal, ScriptBuild? Build, int Greens);

/// <summary>
/// The activation policy: three green runs on one build make a script active, any run that is not green makes an
/// active script flaky, and three greens on one build after that run clear it again. A script never goes back to
/// draft and a retired script does not move. The history is replayed from draft every time, so evaluating one
/// history again changes nothing; the stored state only keeps a script that was once active from being draft.
/// </summary>
internal static class ScriptStabilityPolicy
{
    /// <summary>Green runs on one build that activate a script and clear a flaky one.</summary>
    internal const int GreensRequired = 3;

    /// <summary>The runs read and folded for one script.</summary>
    internal const int HistoryWindow = 100;

    /// <summary>Folds <paramref name="history"/> into the state it leads to, given the stored <paramref name="state"/>.</summary>
    /// <param name="state">The stored state.</param>
    /// <param name="activatable">The script has an approved revision and no unbound step; only then may a draft activate.</param>
    /// <param name="history">The counted runs, oldest first.</param>
    /// <param name="activatedAt">
    /// When the script first became active, or null. The window can have lost the activating streak, so a run finished
    /// after this instant is judged as a run of an active script, never by the draft rule.
    /// </param>
    internal static ScriptStabilityVerdict Evaluate(
        string state,
        bool activatable,
        IReadOnlyList<ScriptStabilityRun> history,
        DateTimeOffset? activatedAt = null)
    {
        ArgumentNullException.ThrowIfNull(history);

        // Before activation a run that is not green ends the streak of its own build; after it, of every build.
        var streaks = new Dictionary<ScriptBuild, int>();
        var sinceFailure = new Dictionary<ScriptBuild, int>();
        var activated = false;
        var flaky = false;
        var failed = false;
        foreach (var run in history)
        {
            activated = activated || run.FinishedAt > activatedAt;
            if (run.Green)
            {
                var streak = streaks.GetValueOrDefault(run.Build) + 1;
                streaks[run.Build] = streak;
                sinceFailure[run.Build] = sinceFailure.GetValueOrDefault(run.Build) + 1;
                if (streak >= GreensRequired && (activated || activatable))
                {
                    activated = true;
                    flaky = false;
                }

                continue;
            }

            failed = true;
            sinceFailure.Clear();
            if (activated)
            {
                flaky = true;
                streaks.Clear();
            }
            else
            {
                streaks[run.Build] = 0;
            }
        }

        var replayed = !activated ? State.Draft : flaky ? State.Flaky : State.Active;
        var cleared = sinceFailure.Values.Any(greens => greens >= GreensRequired);
        var final = state switch
        {
            State.Draft => replayed,
            State.Active when activated => replayed,
            State.Active => cleared || !failed ? State.Active : State.Flaky,
            State.Flaky => cleared ? State.Active : State.Flaky,
            _ => state,
        };

        return history.Count == 0
            ? new ScriptStabilityVerdict(final, Signal.NoEvidence, null, 0)
            : new ScriptStabilityVerdict(
                final, SignalOf(history), history[^1].Build, streaks.Count == 0 ? 0 : streaks.Values.Max());
    }

    /// <summary>The signal of the newest run's build: its last three runs, or fewer when the build has fewer.</summary>
    /// <param name="history">The counted runs, oldest first.</param>
    internal static string SignalOf(IReadOnlyList<ScriptStabilityRun> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.Count == 0)
        {
            return Signal.NoEvidence;
        }

        var build = history[^1].Build;
        var seen = 0;
        for (var i = history.Count - 1; i >= 0 && seen < GreensRequired; i--)
        {
            if (!history[i].Build.Equals(build))
            {
                continue;
            }

            if (!history[i].Green)
            {
                return Signal.Unstable;
            }

            seen++;
        }

        return seen >= GreensRequired ? Signal.Stable : Signal.Insufficient;
    }
}
