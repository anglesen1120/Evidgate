using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Builds the one context write from the attempt's facts, the execution's context artifacts and the masking pipeline.
/// Pure over its inputs: no database, no clock, so the same inputs always give the same hash and report hash.
/// </summary>
internal static class IncidentContextBuilder
{
    /// <summary>The selection rules over the artifact rows as the evidence contract reads them.</summary>
    internal static IncidentFileSelection SelectFiles(
        IReadOnlyList<AttemptArtifact> artifacts, Guid attemptId, int attemptNo) =>
        IncidentContextSelection.Select(
            artifacts
                .Select(a => new IncidentContextArtifact(
                    a.Id, a.Kind, a.State, a.AttemptNo, a.AttemptId, a.Checksum, a.CreatedAt))
                .ToList(),
            attemptId,
            attemptNo);

    internal static IncidentContextWrite Build(
        IncidentContextTarget target,
        IncidentAttemptFacts facts,
        IReadOnlyList<AttemptArtifact> artifacts,
        IRedactionPipeline redaction,
        IncidentFingerprintRegistry fingerprints,
        IncidentSnapshotMasking? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(redaction);
        ArgumentNullException.ThrowIfNull(fingerprints);

        var codes = new List<string>();
        var report = new IncidentRedactionReport();
        var cleaned = UntrustedErrorText.Clean(facts.ErrorSummary);
        var (errorText, truncated, firstLine) = BuildError(cleaned, redaction, report, codes);
        var parsed = IncidentFailedLocatorRules.Parse(facts.FailedLocatorJson);
        var storedLocator = BuildLocator(parsed, redaction, report, codes);
        var errorClass = IncidentErrorClassifier.Classify(firstLine, parsed.Locator?.Match, parsed.Locator?.Action);

        var selection = SelectFiles(artifacts, target.AttemptId, facts.AttemptNo);
        codes.AddRange(selection.Missing);
        // Findings of a file that is no longer the selected one describe nothing this row links.
        if (snapshot is not null && selection.A11y?.Id == snapshot.ArtifactId)
        {
            report.Add("a11y_snapshot", snapshot.Findings);
        }
        var missing = codes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var linked = new[] { selection.A11y, selection.Dom, selection.Trace }
            .Where(file => file is not null)
            .Select(file => file!)
            .OrderBy(file => file.Kind, StringComparer.Ordinal)
            .ToList();
        var locator = storedLocator is null
            ? null
            : new IncidentContextLocator(storedLocator.Strategy, storedLocator.Value, storedLocator.Name, storedLocator.Action);
        var contentHash = IncidentContextHash.Compute(new IncidentContextBundle(
            errorText, truncated ?? false, errorClass, locator, linked, target.CaseRevisionId,
            facts.SuiteRevisionId, facts.EnvironmentRevisionId));

        // Computed from the values about to be stored, so a backfill of this row gives the same hash.
        var fingerprint = fingerprints.Compute(new IncidentFingerprintInput(
            target.CaseId, errorClass, storedLocator?.Strategy, storedLocator?.Value, storedLocator?.Name,
            storedLocator?.Action, errorText));

        return new IncidentContextWrite(
            errorText, truncated, errorClass,
            storedLocator?.Strategy, storedLocator?.Value, storedLocator?.Name, storedLocator?.Action,
            facts.SuiteRevisionId, facts.EnvironmentRevisionId,
            selection.Dom?.Id, selection.A11y?.Id, selection.Trace?.Id,
            contentHash, report.Hash(), missing, fingerprint);
    }

    private static (string? Text, bool? Truncated, string? FirstLine) BuildError(
        string cleaned, IRedactionPipeline redaction, IncidentRedactionReport report, List<string> codes)
    {
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            codes.Add("error_text_absent");
            return (null, null, null);
        }

        var firstLine = IncidentErrorText.FirstLine(cleaned);
        var outcome = redaction.Redact(cleaned);
        report.Add("error_text", outcome);
        if (outcome.Blocked)
        {
            codes.Add("error_text_refused");
            return (null, null, firstLine);
        }

        var text = IncidentErrorText.TruncateUtf8(outcome.Text, IncidentErrorText.MaxErrorTextBytes, out var truncated);
        return (text, truncated, firstLine);
    }

    private static FailedLocator? BuildLocator(
        IncidentLocatorParse parsed, IRedactionPipeline redaction, IncidentRedactionReport report, List<string> codes)
    {
        if (parsed.State == IncidentLocatorState.Absent)
        {
            codes.Add("locator_absent");
            return null;
        }

        if (parsed.State == IncidentLocatorState.Dropped)
        {
            codes.Add("locator_dropped");
            return null;
        }

        var valid = parsed.Locator!;
        var valueOutcome = redaction.Redact(valid.Value);
        report.Add("locator_value", valueOutcome);
        var nameOutcome = valid.Name is null ? null : redaction.Redact(valid.Name);
        if (nameOutcome is not null)
        {
            report.Add("locator_name", nameOutcome);
        }

        if (valueOutcome.Blocked || nameOutcome is { Blocked: true })
        {
            codes.Add("locator_refused");
            return null;
        }

        var value = UntrustedErrorText.TruncateRunes(valueOutcome.Text, IncidentErrorText.MaxLocatorValueChars);
        var name = nameOutcome is null
            ? null
            : UntrustedErrorText.TruncateRunes(nameOutcome.Text, IncidentErrorText.MaxLocatorNameChars);
        return new FailedLocator(valid.Strategy, value, name, valid.Action, valid.Match);
    }
}
