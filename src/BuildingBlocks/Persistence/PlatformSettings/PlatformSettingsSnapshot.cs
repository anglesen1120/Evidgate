using System.Text.Json;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>
/// One whole, validated revision of a group as a consumer applies it. It never changes: a consumer that must use
/// one value for one operation keeps the snapshot it was admitted with.
/// </summary>
public sealed class PlatformSettingsSnapshot
{
    private readonly JsonElement _fields;
    private readonly IReadOnlyDictionary<string, Guid> _secrets;

    internal PlatformSettingsSnapshot(
        string group,
        Guid? revisionId,
        long sequence,
        JsonElement fields,
        IReadOnlyDictionary<string, Guid> secrets)
    {
        Group = group;
        RevisionId = revisionId;
        Sequence = sequence;
        _fields = fields;
        _secrets = secrets;
    }

    /// <summary>The group.</summary>
    public string Group { get; }

    /// <summary>The revision; null while the group has none and the configured baseline applies.</summary>
    public Guid? RevisionId { get; }

    /// <summary>The revision's place in the group's history; 0 for the configured baseline.</summary>
    public long Sequence { get; }

    /// <summary>An integer field's value.</summary>
    public int GetInt32(string field) => _fields.GetProperty(field).GetInt32();

    /// <summary>A wide integer field's value.</summary>
    public long GetInt64(string field) => _fields.GetProperty(field).GetInt64();

    /// <summary>A boolean field's value.</summary>
    public bool GetBoolean(string field) => _fields.GetProperty(field).GetBoolean();

    /// <summary>A text field's value.</summary>
    public string GetString(string field) => _fields.GetProperty(field).GetString()!;

    internal bool Matches(string field, JsonElement value) =>
        _fields.TryGetProperty(field, out var held) && JsonElement.DeepEquals(held, value);

    // Whether the stored value hands the field back to the configuration.
    internal bool Leaves(PlatformSettingField field) =>
        field.Unset is { } unset && _fields.TryGetProperty(field.Name, out var held) && unset(held);

    /// <summary>The secret version the slot names, or null when the slot has never been written.</summary>
    public Guid? SecretVersion(string slot) => _secrets.TryGetValue(slot, out var version) ? version : null;
}
