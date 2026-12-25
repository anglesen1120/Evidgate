namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Collects the findings of each separate masking call under the field it masked and hashes the merged report. Only
/// rule ids and counts are kept, so the report and its hash never hold a value.
/// </summary>
internal sealed class IncidentRedactionReport
{
    private readonly List<RedactionFinding> findings = [];

    /// <summary>Adds the findings of one masked field; the call's own path is replaced by the incident field name.</summary>
    internal void Add(string fieldPath, RedactionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        Add(fieldPath, outcome.Report.Findings);
    }

    /// <summary>Adds findings already made for one field, such as those of an earlier read of a file.</summary>
    internal void Add(string fieldPath, IReadOnlyList<RedactionFinding> masked)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        ArgumentNullException.ThrowIfNull(masked);
        foreach (var finding in masked)
        {
            findings.Add(finding with { FieldPath = fieldPath });
        }
    }

    /// <summary>The <c>sha256:</c> digest of the merged report, in a fixed field and rule order.</summary>
    internal string Hash() => new RedactionReport(RedactionRules.Version, Ordered()).Hash;

    private List<RedactionFinding> Ordered() =>
        findings
            .GroupBy(finding => (finding.FieldPath, finding.RuleId))
            .Select(group => new RedactionFinding(group.Key.RuleId, group.Key.FieldPath, group.Sum(f => f.Count)))
            .OrderBy(finding => finding.FieldPath, StringComparer.Ordinal)
            .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
            .ToList();
}
