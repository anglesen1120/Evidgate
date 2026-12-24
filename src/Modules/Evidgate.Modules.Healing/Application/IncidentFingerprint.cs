using System.Buffers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>What a fingerprint is computed from: the stored, masked columns of one incident and nothing else.</summary>
internal sealed record IncidentFingerprintInput(
    Guid CaseId,
    string ErrorClass,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    string? ErrorText);

/// <summary>A fingerprint and the version of the rules that made it; a null value means nothing identifies the break.</summary>
internal sealed record IncidentFingerprint(string Version, string? Value);

/// <summary>The fingerprint algorithms by version; new incidents take the current one, stored values never change.</summary>
internal sealed class IncidentFingerprintRegistry(
    string currentVersion,
    IReadOnlyDictionary<string, Func<IncidentFingerprintInput, string?>> algorithms)
{
    internal static IncidentFingerprintRegistry Default { get; } = new(
        IncidentFingerprintV1.Version,
        new Dictionary<string, Func<IncidentFingerprintInput, string?>>(StringComparer.Ordinal)
        {
            [IncidentFingerprintV1.Version] = IncidentFingerprintV1.Compute,
        });

    internal IncidentFingerprint Compute(IncidentFingerprintInput input) =>
        new(currentVersion, algorithms[currentVersion](input));
}

/// <summary>
/// Fingerprint <c>fp1</c>, specified in <c>docs/specs/incident-fingerprint-v1.md</c>. Frozen: a change to this class or
/// to the normalisers it calls is a new version, never an edit, or stored values stop matching new ones.
/// </summary>
internal static class IncidentFingerprintV1
{
    internal const string Version = "fp1";

    internal static string? Compute(IncidentFingerprintInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var head = IncidentErrorHead.From(input.ErrorText, input.ErrorClass);
        if (head is null && input.LocatorStrategy is null && input.ErrorClass == IncidentErrorClassifier.Other)
        {
            return null;
        }

        var (value, named) = Locator(input);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("fingerprint", Version);
            writer.WriteString("case_id", input.CaseId);
            writer.WriteString("error_class", input.ErrorClass);
            writer.WriteString("locator_strategy", input.LocatorStrategy);
            writer.WriteString("locator_value", value);
            writer.WriteBoolean("locator_named", named);
            writer.WriteString("locator_action", input.LocatorAction);
            writer.WriteString("error_head", head);
            writer.WriteEndObject();
        }

        return CanonicalHash.Compute(buffer.WrittenSpan);
    }

    // Text a user reads (an accessible name, a label, visible text) is a translation, so only its presence enters.
    private static (string? Value, bool Named) Locator(IncidentFingerprintInput input) => input.LocatorStrategy switch
    {
        null => (null, false),
        "role" => (input.OldLocator, input.OldLocatorName is not null),
        "label" or "text" => (null, true),
        "testid" => (input.OldLocator is { } id ? IncidentDynamicParts.Replace(id) : null, false),
        "css" => (input.OldLocator is { } css ? IncidentSelectorText.Css(css) : null, false),
        "xpath" => (input.OldLocator is { } path ? IncidentSelectorText.XPath(path) : null, false),
        _ => (input.OldLocator, false),
    };
}
