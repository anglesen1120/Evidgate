namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Raised once per process until a call succeeds, so a key or account the provider refuses reaches the operator once
/// and not once per call.
/// </summary>
internal sealed class ProviderAccountLatch
{
    private int _raised;

    /// <summary>True for the one caller that must alert.</summary>
    internal bool TryRaise() => Interlocked.Exchange(ref _raised, 1) == 0;

    /// <summary>Arms the latch again: a call went through, or the alert could not be delivered.</summary>
    internal void Clear() => Volatile.Write(ref _raised, 0);
}
