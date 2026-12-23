using System.Text.Json;

namespace Evidgate.Modules.Identity.Operators.Settings;

/// <summary>A publish request: every field of the group, and the secrets being written.</summary>
/// <param name="Fields">The complete field object.</param>
/// <param name="Secrets">New secret values by slot; a slot left out or sent blank keeps what it has.</param>
internal sealed record SettingsPublishRequest(JsonElement Fields, IReadOnlyDictionary<string, string> Secrets)
{
    /// <summary>The request in <paramref name="body"/>, or null when it is not exactly this shape.</summary>
    internal static SettingsPublishRequest? Parse(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? fields = null;
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            if (property.NameEquals("fields") && property.Value.ValueKind == JsonValueKind.Object)
            {
                fields = property.Value;
            }
            else if (!property.NameEquals("secrets") || property.Value.ValueKind != JsonValueKind.Object
                || !TryReadSecrets(property.Value, secrets))
            {
                return null;
            }
        }

        return fields is { } value ? new SettingsPublishRequest(value, secrets) : null;
    }

    private static bool TryReadSecrets(JsonElement element, Dictionary<string, string> secrets)
    {
        foreach (var slot in element.EnumerateObject())
        {
            if (slot.Value.ValueKind != JsonValueKind.String || !secrets.TryAdd(slot.Name, slot.Value.GetString()!))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Never prints a secret.</summary>
    public override string ToString() => nameof(SettingsPublishRequest);
}

/// <summary>Who made a revision and when.</summary>
internal sealed record SettingsRevisionHead(
    Guid Id, long Seq, string ActorType, Guid? ActorId, string? RequestId, DateTimeOffset CreatedAt);

/// <summary>What a secret slot shows: whether it holds one and since when. Never the secret.</summary>
internal sealed record SettingsSecretStatus(bool Configured, DateTimeOffset? RotatedAt);

/// <summary>A group's current revision.</summary>
internal sealed record SettingsView(
    string Group,
    int SchemaVersion,
    SettingsRevisionHead Revision,
    JsonElement Fields,
    IReadOnlyDictionary<string, SettingsSecretStatus> Secrets);

/// <summary>One revision in a group's history.</summary>
internal sealed record SettingsHistoryItem(
    Guid Id,
    long Seq,
    Guid? PredecessorId,
    int SchemaVersion,
    JsonElement? Before,
    JsonElement After,
    string? PreviousHash,
    string NewHash,
    string[] ChangedSecrets,
    string ActorType,
    Guid? ActorId,
    string? RequestId,
    DateTimeOffset CreatedAt);

/// <summary>A page of history, newest first.</summary>
internal sealed record SettingsHistoryPage(IReadOnlyList<SettingsHistoryItem> Items, string? NextCursor);
