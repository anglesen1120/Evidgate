using System.Text.Json;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>Whether a stored <c>ext.failed_locator</c> member was absent, valid, or refused by re-validation.</summary>
internal enum IncidentLocatorState
{
    Absent,
    Valid,
    Dropped,
}

/// <summary>The outcome of re-validating the stored member: absent, valid with its locator, or dropped.</summary>
internal readonly record struct IncidentLocatorParse(IncidentLocatorState State, FailedLocator? Locator);

/// <summary>
/// Re-validates the stored member: it is untrusted, and the ingest marker or anything outside the closed shape is
/// dropped.
/// </summary>
internal static class IncidentFailedLocatorRules
{
    /// <summary>Parses and validates the stored member; a null or empty text is absent.</summary>
    internal static IncidentLocatorParse Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(IncidentLocatorState.Absent, null);
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return FailedLocator.TryRead(document.RootElement) is { } locator
                ? new(IncidentLocatorState.Valid, locator)
                : new(IncidentLocatorState.Dropped, null);
        }
        catch (JsonException)
        {
            return new(IncidentLocatorState.Dropped, null);
        }
    }
}
