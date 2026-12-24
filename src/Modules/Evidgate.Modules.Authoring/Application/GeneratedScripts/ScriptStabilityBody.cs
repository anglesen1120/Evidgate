using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// The bodies of the stability routes: the empty object of the check and the activate, and the closed retire reason.
/// </summary>
internal static class ScriptStabilityBody
{
    /// <summary>The closed reasons a script may be retired for.</summary>
    internal static readonly string[] RetireReasons =
        ["superseded", "obsolete_case", "replaced_by_new_generation", "withdrawn"];

    /// <summary>Judges the <c>{}</c> body of the stability check and the activate: no member at all.</summary>
    /// <param name="body">The parsed body.</param>
    internal static Error? EmptyObject(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return AuthoringErrors.Invalid(string.Empty, "invalid_type", "the body must be a JSON object");
        }

        foreach (var member in body.EnumerateObject())
        {
            return AuthoringErrors.Invalid(
                "/" + AuthoringText.Brief(member.Name),
                "unknown_field",
                "this body carries no fields");
        }

        return null;
    }

    /// <summary>Judges the retire body: exactly <c>reason</c> from the closed set.</summary>
    /// <param name="body">The parsed body.</param>
    /// <param name="reason">The accepted reason on success.</param>
    internal static Error? RetireReason(JsonElement body, out string reason)
    {
        reason = string.Empty;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return AuthoringErrors.Invalid(string.Empty, "invalid_type", "the body must be a JSON object");
        }

        foreach (var member in body.EnumerateObject())
        {
            if (!string.Equals(member.Name, "reason", StringComparison.Ordinal))
            {
                return AuthoringErrors.Invalid(
                    "/" + AuthoringText.Brief(member.Name),
                    "unknown_field",
                    "a retire body carries reason only");
            }
        }

        if (!body.TryGetProperty("reason", out var value))
        {
            return AuthoringErrors.Invalid("/reason", "required", "reason is required");
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return AuthoringErrors.Invalid("/reason", "invalid_type", "reason must be a string");
        }

        var raw = value.GetString()!;
        if (!RetireReasons.Contains(raw, StringComparer.Ordinal))
        {
            return AuthoringErrors.Invalid(
                "/reason",
                "value_invalid",
                "reason is one of superseded, obsolete_case, replaced_by_new_generation or withdrawn");
        }

        reason = raw;

        return null;
    }
}
