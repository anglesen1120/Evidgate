using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.AgentPools;

/// <summary>The members a pool body carries; null is a member the body did not name.</summary>
/// <param name="PoolKey">Present on create only.</param>
/// <param name="ConcurrencyCap">The cap, in bounds.</param>
/// <param name="Capability">The capability text to store, already accepted.</param>
/// <param name="State">The state, on change only.</param>
/// <param name="ExecutionProfile">
/// Read against the pool's capability by the handler; a JSON null clears the stored profile.
/// </param>
internal sealed record AgentPoolFields(
    string? PoolKey, int? ConcurrencyCap, string? Capability, string? State, JsonElement? ExecutionProfile);

/// <summary>
/// The closed bodies of the agent pool routes, parsed once. Bytes that are not JSON are 400; a member the route does
/// not accept or a member out of bounds is 422 <c>request_invalid</c>; a capability is refused by the capability
/// reader's own codes.
/// </summary>
internal static class AgentPoolBody
{
    private const string CapabilityPath = "/capability";
    private const string ProfileMember = "execution_profile";

    private static readonly string[] CreateMembers = ["pool_key", "concurrency_cap", "capability", ProfileMember];

    private static readonly string[] ChangeMembers = ["concurrency_cap", "capability", "state", ProfileMember];

    /// <summary>The create body: every member is required except <c>execution_profile</c>.</summary>
    internal static (AgentPoolFields? Fields, Error? Error) ReadCreate(ReadOnlyMemory<byte> content, ICapabilityReader reader) =>
        Read(content, reader, CreateMembers, allRequired: true);

    /// <summary>The change body: at least one member, each optional.</summary>
    internal static (AgentPoolFields? Fields, Error? Error) ReadChange(ReadOnlyMemory<byte> content, ICapabilityReader reader) =>
        Read(content, reader, ChangeMembers, allRequired: false);

    private static (AgentPoolFields? Fields, Error? Error) Read(
        ReadOnlyMemory<byte> content,
        ICapabilityReader reader,
        string[] members,
        bool allRequired)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content);
        }
        catch (JsonException)
        {
            return (null, Error.BadRequest("the body is not valid JSON", [new ErrorDetail(string.Empty, "invalid_json")]));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, Invalid("$", "invalid_type"));
            }

            return ReleaseBody.Members(root, members, null) is { } closed
                ? (null, closed)
                : ReadMembers(root, reader, allRequired);
        }
    }

    private static (AgentPoolFields? Fields, Error? Error) ReadMembers(JsonElement root, ICapabilityReader reader, bool allRequired)
    {
        string? poolKey = null;
        if (root.TryGetProperty("pool_key", out var keyElement))
        {
            poolKey = Text(keyElement);
            if (!AgentPoolRules.IsPoolKey(poolKey))
            {
                return (null, Invalid("/pool_key", "invalid_value"));
            }
        }
        else if (allRequired)
        {
            return (null, Invalid("/pool_key", "required"));
        }

        int? cap = null;
        if (root.TryGetProperty("concurrency_cap", out var capElement))
        {
            if (capElement.ValueKind != JsonValueKind.Number
                || !capElement.TryGetInt32(out var value)
                || !AgentPoolRules.IsConcurrencyCap(value))
            {
                return (null, Invalid("/concurrency_cap", "invalid_value"));
            }

            cap = value;
        }
        else if (allRequired)
        {
            return (null, Invalid("/concurrency_cap", "required"));
        }

        string? state = null;
        if (root.TryGetProperty("state", out var stateElement))
        {
            state = Text(stateElement);
            if (!AgentPoolRules.IsState(state))
            {
                return (null, Invalid("/state", "invalid_value"));
            }
        }

        string? capability = null;
        if (root.TryGetProperty("capability", out var capabilityElement))
        {
            if (ReadCapability(capabilityElement, reader) is { } refused)
            {
                return (null, refused);
            }

            capability = capabilityElement.GetRawText();
        }
        else if (allRequired)
        {
            return (null, Invalid("/capability", "required"));
        }

        JsonElement? profile = root.TryGetProperty(ProfileMember, out var profileElement) ? profileElement.Clone() : null;

        return poolKey is null && cap is null && capability is null && state is null && profile is null
            ? (null, Invalid("$", "nothing_to_change"))
            : (new AgentPoolFields(poolKey, cap, capability, state, profile), null);
    }

    /// <summary>The reader's verdict, plus the one rule a pool adds: its adapter has to execute jobs.</summary>
    private static Error? ReadCapability(JsonElement element, ICapabilityReader reader)
    {
        var read = reader.Read(element, CapabilityPath);
        if (!read.IsSuccess)
        {
            return read.Error;
        }

        if (read.Value.Mode != AdapterMode.Full)
        {
            return Error.Unprocessable(
                ApiErrorCode.CapabilityInvalid,
                "an ingest_only adapter executes no job, so it cannot describe a pool",
                [new ErrorDetail(CapabilityPath + "/mode", "invalid_value")]);
        }

        return HasExponent(element)
            ? Error.Unprocessable(
                ApiErrorCode.CapabilityInvalid,
                "write the capability's numbers without an exponent",
                [new ErrorDetail(CapabilityPath, "invalid_value")])
            : null;
    }

    /// <summary>
    /// The document is stored as sent, and jsonb writes a number out in full: a short exponent form can overflow its
    /// numeric type or grow past the column's size check. Every occurrence of a repeated member is walked.
    /// </summary>
    private static bool HasExponent(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetRawText().AsSpan().ContainsAny('e', 'E'),
        JsonValueKind.Object => element.EnumerateObject().Any(member => HasExponent(member.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasExponent),
        _ => false,
    };

    /// <summary>A member's text; null for a non-string and for an escape that cannot be read or stored.</summary>
    private static string? Text(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && !UnstorableJsonText.HasUnstorableText(element)
            ? element.GetString()
            : null;

    private static Error Invalid(string path, string reason) =>
        Error.Invalid("the agent pool body is not valid", [new ErrorDetail(path, reason)]);
}
