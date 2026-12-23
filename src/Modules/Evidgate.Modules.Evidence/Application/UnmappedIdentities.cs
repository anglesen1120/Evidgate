using Evidgate.Modules.Catalog.Contracts;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The testcases one report named that no planned execution matched, collected while the report is mapped so they can
/// be recorded as imported identities in one batch.
/// </summary>
internal sealed class UnmappedIdentities
{
    private readonly HashSet<ObservedCaseIdentity> _identities = [];

    /// <summary>The distinct storable identities.</summary>
    public IReadOnlyCollection<ObservedCaseIdentity> Identities => _identities;

    /// <summary>Testcases whose identity was not kept: unstorable text, or past the per-report bound.</summary>
    public int Dropped { get; private set; }

    /// <summary>True when the report named nothing unmapped, so nothing is written or counted.</summary>
    public bool IsEmpty => _identities.Count == 0 && Dropped == 0;

    /// <summary>Resolves through <paramref name="plan"/> and keeps what it could not attribute.</summary>
    public string? Resolve(PlannedExecutionIndex plan, string classname, string name)
    {
        var executionKey = plan.Resolve(classname, name);
        if (executionKey is null)
        {
            Add(classname, name);
        }

        return executionKey;
    }

    private void Add(string classname, string name)
    {
        if (!CaseImportLimits.IsStorable(classname, name))
        {
            Dropped++;
            return;
        }

        var identity = new ObservedCaseIdentity(classname, name);
        if (_identities.Count < CaseImportLimits.MaxObservedPerReport)
        {
            _identities.Add(identity);
        }
        else if (!_identities.Contains(identity))
        {
            Dropped++;
        }
    }
}
