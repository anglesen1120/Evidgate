using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>The value types a setting field may have.</summary>
public enum PlatformSettingKind
{
    /// <summary>A whole number inside the field's range.</summary>
    WholeNumber,

    /// <summary>True or false.</summary>
    Boolean,

    /// <summary>A short string that is not credential-shaped.</summary>
    Text,
}

/// <summary>One nonsecret field of a settings group.</summary>
/// <param name="Name">The field's name in requests, responses and stored revisions.</param>
/// <param name="Kind">Its type.</param>
/// <param name="ConfigurationKey">The deployment key whose value is the field's baseline.</param>
/// <param name="Minimum">Smallest accepted integer.</param>
/// <param name="Maximum">Largest accepted integer.</param>
/// <param name="MaxLength">Longest accepted string.</param>
/// <param name="Unset">
/// Whether a stored value means nothing was published for the field, so consumers use the configured value.
/// </param>
public sealed record PlatformSettingField(
    string Name,
    PlatformSettingKind Kind,
    string ConfigurationKey,
    long Minimum = 0,
    long Maximum = int.MaxValue,
    int MaxLength = 256,
    Func<JsonElement, bool>? Unset = null);

/// <summary>One write-only secret of a settings group.</summary>
/// <param name="Name">The slot's name.</param>
/// <param name="MaxLength">Longest accepted secret.</param>
/// <param name="RefusesBlank">Whether a submitted blank value is an error; otherwise it keeps the version the slot has.</param>
/// <param name="Deployed">Whether the deployment supplies a secret that is used while none is published.</param>
public sealed record PlatformSecretSlot(
    string Name,
    int MaxLength = 4096,
    bool RefusesBlank = false,
    Func<CancellationToken, ValueTask<bool>>? Deployed = null);

/// <summary>One field's value as consumers use it now.</summary>
/// <param name="Value">The value in force.</param>
/// <param name="FromDeployment">Whether it is the deployment's configuration and not the stored revision.</param>
public readonly record struct PlatformSettingApplied(JsonElement Value, bool FromDeployment);

/// <summary>What a publish proposes, as a group's check sees it before anything is staged.</summary>
/// <param name="current">The fields now in force.</param>
/// <param name="proposed">The complete, shape-valid fields submitted.</param>
/// <param name="newSecrets">The secrets submitted to replace a slot's value; blank ones are left out.</param>
public sealed class PlatformSettingsCandidate(
    JsonElement current, JsonElement proposed, IReadOnlyDictionary<string, string> newSecrets)
{
    /// <summary>The fields now in force.</summary>
    public JsonElement Current { get; } = current;

    /// <summary>The fields submitted.</summary>
    public JsonElement Proposed { get; } = proposed;

    /// <summary>The value submitted for <paramref name="slot"/>, or null when the slot keeps its version.</summary>
    public string? NewSecret(string slot) => newSecrets.GetValueOrDefault(slot);

    /// <inheritdoc />
    public override string ToString() => nameof(PlatformSettingsCandidate);
}

/// <summary>
/// A settings group as code registers it: the only fields and secret slots staff can change. Anything a group does
/// not name is refused, so there is no generic key/value or secret surface.
/// </summary>
public sealed partial class PlatformSettingsGroup
{
    /// <summary>Declares a group.</summary>
    /// <param name="name">Stable group name.</param>
    /// <param name="schemaVersion">Version of the field set; a stored revision of another version is not applied.</param>
    /// <param name="fields">The nonsecret fields.</param>
    /// <param name="baseline">The configured value of every field, keyed by field name.</param>
    /// <param name="secretSlots">The secret slots, if any.</param>
    /// <param name="check">
    /// The group's own rule or outside-world check, run before anything is staged or published with no transaction or
    /// lock held. It returns why the candidate is refused, or null to let it through.
    /// </param>
    /// <param name="awaitsSecret">
    /// The stored fields apply only once a secret has been published; until then the configuration stays in use.
    /// </param>
    /// <param name="requiresRecentSignIn">
    /// Every publish needs a recent sign-in, not only one that submits a secret. The publish function holds the
    /// matching list of group names.
    /// </param>
    public PlatformSettingsGroup(
        string name,
        int schemaVersion,
        IReadOnlyList<PlatformSettingField> fields,
        IReadOnlyDictionary<string, object> baseline,
        IReadOnlyList<PlatformSecretSlot>? secretSlots = null,
        Func<PlatformSettingsCandidate, CancellationToken, ValueTask<Error?>>? check = null,
        bool awaitsSecret = false,
        bool requiresRecentSignIn = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentOutOfRangeException.ThrowIfLessThan(schemaVersion, 1);

        secretSlots ??= [];
        if (!GroupName().IsMatch(name)
            || fields.Any(field => !MemberName().IsMatch(field.Name) || !baseline.ContainsKey(field.Name))
            || secretSlots.Any(slot => !MemberName().IsMatch(slot.Name))
            || fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != fields.Count
            || secretSlots.Select(slot => slot.Name).Distinct(StringComparer.Ordinal).Count() != secretSlots.Count)
        {
            throw new ArgumentException($"the declaration of settings group '{name}' is not usable", nameof(name));
        }

        Name = name;
        SchemaVersion = schemaVersion;
        Fields = fields;
        SecretSlots = secretSlots;
        Baseline = baseline;
        Check = check;
        AwaitsSecret = awaitsSecret;
        RequiresRecentSignIn = requiresRecentSignIn;
    }

    /// <summary>Stable group name.</summary>
    public string Name { get; }

    /// <summary>Version of the field set.</summary>
    public int SchemaVersion { get; }

    /// <summary>The nonsecret fields.</summary>
    public IReadOnlyList<PlatformSettingField> Fields { get; }

    /// <summary>The secret slots.</summary>
    public IReadOnlyList<PlatformSecretSlot> SecretSlots { get; }

    /// <summary>The configured value of every field.</summary>
    public IReadOnlyDictionary<string, object> Baseline { get; }

    /// <summary>The group's check, when it has one.</summary>
    public Func<PlatformSettingsCandidate, CancellationToken, ValueTask<Error?>>? Check { get; }

    /// <summary>Whether the stored fields are inert until a secret slot has a version.</summary>
    public bool AwaitsSecret { get; }

    /// <summary>Whether every publish needs a recent sign-in.</summary>
    public bool RequiresRecentSignIn { get; }

    /// <summary>The reasons <paramref name="fields"/> is not a complete, valid value set; empty when it is.</summary>
    public IReadOnlyList<ErrorDetail> Validate(JsonElement fields)
    {
        if (fields.ValueKind != JsonValueKind.Object || UnstorableJsonText.HasUnstorableText(fields))
        {
            return [new ErrorDetail("/fields", "invalid")];
        }

        var problems = new List<ErrorDetail>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in fields.EnumerateObject())
        {
            var field = Fields.FirstOrDefault(candidate => candidate.Name == property.Name);
            if (field is null || !seen.Add(property.Name))
            {
                // The submitted name is not echoed: it is untrusted and may hold anything.
                problems.Add(new ErrorDetail("/fields", field is null ? "unknown" : "duplicate"));
            }
            else if (Problem(field, property.Value) is { } reason)
            {
                problems.Add(new ErrorDetail($"/fields/{field.Name}", reason));
            }
        }

        problems.AddRange(Fields
            .Where(field => !seen.Contains(field.Name))
            .Select(field => new ErrorDetail($"/fields/{field.Name}", "required")));
        return problems;
    }

    /// <summary>The stored form of a revision: the validated fields and the secret version each slot names.</summary>
    public string Compose(JsonElement fields, IReadOnlyDictionary<string, Guid> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        return Write(writer =>
        {
            foreach (var field in Fields)
            {
                writer.WritePropertyName(field.Name);
                fields.GetProperty(field.Name).WriteTo(writer);
            }
        }, secrets);
    }

    /// <summary>
    /// What each field means to a consumer of a stored revision: the configured value while the group still awaits its
    /// first secret or the stored value says nothing was published, else the stored one.
    /// </summary>
    /// <param name="stored">The stored field object.</param>
    /// <param name="publishedSlots">The secret slots the stored revision names a version for.</param>
    public IReadOnlyDictionary<string, PlatformSettingApplied> Applied(
        JsonElement stored, IReadOnlyCollection<string> publishedSlots)
    {
        ArgumentNullException.ThrowIfNull(publishedSlots);

        var configured = BaselineFields();
        var inert = AwaitsSecret && !SecretSlots.Any(slot => publishedSlots.Contains(slot.Name));
        return Fields.ToDictionary(
            field => field.Name,
            field =>
            {
                var value = stored.GetProperty(field.Name);
                return inert || field.Unset?.Invoke(value) == true
                    ? new PlatformSettingApplied(configured.GetProperty(field.Name), FromDeployment: true)
                    : new PlatformSettingApplied(value, FromDeployment: false);
            },
            StringComparer.Ordinal);
    }

    /// <summary>The configured baseline as a field object.</summary>
    public JsonElement BaselineFields()
    {
        var composed = Write(writer =>
        {
            foreach (var field in Fields)
            {
                switch (Baseline[field.Name])
                {
                    case int number:
                        writer.WriteNumber(field.Name, number);
                        break;
                    case long number:
                        writer.WriteNumber(field.Name, number);
                        break;
                    case bool flag:
                        writer.WriteBoolean(field.Name, flag);
                        break;
                    case string text:
                        writer.WriteString(field.Name, text);
                        break;
                    default:
                        throw new InvalidOperationException($"the baseline of '{Name}.{field.Name}' has no setting type");
                }
            }
        }, new Dictionary<string, Guid>());

        using var document = JsonDocument.Parse(composed);
        return document.RootElement.GetProperty("fields").Clone();
    }

    private static string Write(Action<Utf8JsonWriter> fields, IReadOnlyDictionary<string, Guid> secrets)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("fields");
            fields(writer);
            writer.WriteEndObject();
            writer.WriteStartObject("secrets");
            foreach (var (slot, version) in secrets.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteString(slot, version);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string? Problem(PlatformSettingField field, JsonElement value) => field.Kind switch
    {
        PlatformSettingKind.WholeNumber => value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number)
            ? "invalid_type"
            : number < field.Minimum || number > field.Maximum ? "out_of_range" : null,
        PlatformSettingKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "invalid_type",
        _ => TextProblem(field, value),
    };

    private static string? TextProblem(PlatformSettingField field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return "invalid_type";
        }

        var text = value.GetString()!;
        if (text.Length > field.MaxLength)
        {
            return "too_long";
        }

        // A nonsecret field is shown in responses and history, so a pasted credential must not get in.
        return SecretShape.ValueLooksSecret(text) ? "secret_shaped" : null;
    }

    [GeneratedRegex("^[a-z][a-z0-9_.]{0,63}$", RegexOptions.None, 100)]
    private static partial Regex GroupName();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.None, 100)]
    private static partial Regex MemberName();
}
