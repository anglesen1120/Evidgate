namespace Evidgate.Modules.Healing.Domain;

/// <summary>The three context files an incident links; null where it lacks one.</summary>
internal sealed record IncidentContextFiles(Guid? Trace, Guid? Dom, Guid? A11y)
{
    /// <summary>Whether any file is still missing, so that a settle has something to look for.</summary>
    public bool LacksAny => Trace is null || Dom is null || A11y is null;
}

/// <summary>What the settle writes: the files, the reasons that remain and the resulting context state.</summary>
internal sealed record IncidentContextSettlement(
    IncidentContextFiles Files, IReadOnlyList<string> Missing, IncidentContextState State);

/// <summary>
/// Closes a captured context. A linked file is kept as it is; a lacking one is linked when the current selection has
/// it, and otherwise keeps one reason, the current one. Reasons that do not name a file never change.
/// </summary>
internal static class IncidentContextSettler
{
    /// <summary>The reason of a context closed although its run's evidence can never be frozen.</summary>
    internal const string FreezeRefused = "freeze_refused";

    /// <summary>
    /// Closes a captured context of such a run: nothing new is linked, every captured reason stays, and a context that
    /// still lacks a file also names the refusal.
    /// </summary>
    internal static IncidentContextSettlement SettleRefused(
        IncidentContextFiles captured, IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(missing);
        if (!captured.LacksAny)
        {
            return Settle(captured, missing, current: null);
        }

        List<string> remaining = [.. missing, FreezeRefused];
        remaining.Sort(StringComparer.Ordinal);
        return new(captured, remaining, IncidentContextState.Partial);
    }

    internal static IncidentContextSettlement Settle(
        IncidentContextFiles captured, IReadOnlyList<string> missing, IncidentFileSelection? current)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(missing);
        var files = new IncidentContextFiles(
            captured.Trace ?? current?.Trace?.Id,
            captured.Dom ?? current?.Dom?.Id,
            captured.A11y ?? current?.A11y?.Id);
        var remaining = missing.Where(code => !IsFileCode(code)).ToList();
        AddReason(remaining, "trace_", files.Trace, missing, current);
        AddReason(remaining, "dom_", files.Dom, missing, current);
        AddReason(remaining, "a11y_", files.A11y, missing, current);
        remaining.Sort(StringComparer.Ordinal);
        var state = remaining.Count == 0 ? IncidentContextState.Complete : IncidentContextState.Partial;
        return new(files, remaining, state);
    }

    private static bool IsFileCode(string code) =>
        code.StartsWith("trace_", StringComparison.Ordinal)
        || code.StartsWith("dom_", StringComparison.Ordinal)
        || code.StartsWith("a11y_", StringComparison.Ordinal);

    private static void AddReason(
        List<string> remaining,
        string prefix,
        Guid? file,
        IReadOnlyList<string> captured,
        IncidentFileSelection? current)
    {
        var earlier = captured.FirstOrDefault(code => code.StartsWith(prefix, StringComparison.Ordinal));
        if (file is not null || earlier is null)
        {
            return;
        }

        remaining.Add(current?.Missing.FirstOrDefault(code => code.StartsWith(prefix, StringComparison.Ordinal)) ?? earlier);
    }
}
