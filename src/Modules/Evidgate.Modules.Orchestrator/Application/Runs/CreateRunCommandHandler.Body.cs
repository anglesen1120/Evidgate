using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Contracts;
using Mediator;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

internal sealed partial class CreateRunCommandHandler
{
    /// <summary>The largest serialised <c>components</c> object accepted (stricter than the column's 64 KiB CHECK).</summary>
    internal const int MaxComponentsBytes = 8 * 1024;

    /// <summary>The longest <c>release</c> name, in code points (Postgres <c>char_length</c> semantics).</summary>
    internal const int MaxReleaseRunes = 128;

    /// <summary>The most <c>script_revisions</c> entries a run may pin.</summary>
    internal const int MaxScriptPins = 200;

    /// <summary>
    /// The largest absolute decimal exponent a numeric literal in <c>components</c> may carry. PostgreSQL stores
    /// <c>jsonb</c> numbers as <c>numeric</c>, whose exponent is bounded (about 131072 digits before the radix point
    /// and 16383 after); a literal such as <c>1e9999999</c> is a handful of bytes but the cast raises SQLSTATE 22003,
    /// which would surface as a 500. This bound sits far inside those limits and far above anything component
    /// metadata holds, so it refuses only values the database cannot store.
    /// </summary>
    internal const long MaxComponentNumberExponent = 1000;

    /// <summary>The optional <c>agent</c> member: a closed object naming the pool key, or absent for a CI run.</summary>
    private static (string? PoolKey, Error? Refusal) ParseAgent(JsonElement body)
    {
        if (!body.TryGetProperty("agent", out var agent))
        {
            return (null, null);
        }

        if (agent.ValueKind != JsonValueKind.Object)
        {
            return (null, Error.Invalid("agent must be a JSON object", [new ErrorDetail("/agent", InvalidValue)]));
        }

        foreach (var member in agent.EnumerateObject())
        {
            if (member.Name != "pool_key")
            {
                return (null, Error.Invalid(
                    "agent carries an unknown field",
                    [new ErrorDetail(RequestMemberPath.ForUnknown(member.Name, "/agent"), "additional_properties")]));
            }
        }

        if (!agent.TryGetProperty("pool_key", out var keyElement) || keyElement.ValueKind != JsonValueKind.String)
        {
            return (null, Error.Invalid("agent requires pool_key as a string", [new ErrorDetail("/agent/pool_key", InvalidValue)]));
        }

        var key = keyElement.GetString();
        if (!AgentPoolRules.IsPoolKey(key))
        {
            return (null, Error.Invalid("agent pool_key is not a valid key", [new ErrorDetail("/agent/pool_key", InvalidValue)]));
        }

        return (key, null);
    }

    /// <summary>The optional legacy <c>release</c> name: a string of 1..<see cref="MaxReleaseRunes"/> code points, or a 422.</summary>
    private static (string? Release, Error? Refusal) ParseReleaseName(JsonElement body)
    {
        string? release = null;
        if (body.TryGetProperty("release", out var releaseElement))
        {
            if (releaseElement.ValueKind != JsonValueKind.String)
            {
                return (null, Error.Invalid("release must be a string", [new ErrorDetail("/release", InvalidValue)]));
            }

            release = releaseElement.GetString();
            var runes = release!.EnumerateRunes().Count();
            if (runes is < 1 or > MaxReleaseRunes)
            {
                return (null, Error.Invalid(
                    $"release must be 1..{MaxReleaseRunes} characters",
                    [new ErrorDetail("/release", InvalidValue)]));
            }
        }

        return (release, null);
    }

    /// <summary>The optional <c>components</c> object: shape, serialised size and storable numbers, or a 422.</summary>
    private static (JsonElement? Components, Error? Refusal) ParseComponents(JsonElement body)
    {
        JsonElement? components = null;
        if (body.TryGetProperty("components", out var componentsElement))
        {
            if (componentsElement.ValueKind != JsonValueKind.Object)
            {
                return (null, Error.Invalid("components must be a JSON object", [new ErrorDetail("/components", InvalidValue)]));
            }

            if (Encoding.UTF8.GetByteCount(componentsElement.GetRawText()) > MaxComponentsBytes)
            {
                return (null, Error.Invalid(
                    $"components must be at most {MaxComponentsBytes} bytes serialised",
                    [new ErrorDetail("/components", InvalidValue)]));
            }

            // A number the jsonb column cannot hold is refused here, before any write: a literal like `1e9999999` is
            // a few bytes but Postgres refuses the cast with 22003, which would escape the tenant transaction as a 500.
            if (HasUnstorableNumber(componentsElement))
            {
                return (null, Error.Invalid(
                    "components carries a number that cannot be stored",
                    [new ErrorDetail("/components", InvalidValue)]));
            }

            components = componentsElement;
        }

        return (components, null);
    }

    /// <summary>True when any number anywhere inside <paramref name="element"/> has an exponent jsonb cannot hold.</summary>
    private static bool HasUnstorableNumber(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => NumberOverflows(element.GetRawText()),
        JsonValueKind.Array => element.EnumerateArray().Any(HasUnstorableNumber),
        JsonValueKind.Object => element.EnumerateObject().Any(member => HasUnstorableNumber(member.Value)),
        _ => false,
    };

    /// <summary>
    /// True when the JSON number token <paramref name="raw"/> (already accepted by <see cref="JsonDocument.Parse"/>)
    /// carries a decimal exponent outside <see cref="MaxComponentNumberExponent"/>, or one too large to parse. A token
    /// with no exponent, or a small one, is representable: the 8 KiB <c>components</c> cap bounds its digit count far
    /// below jsonb's 131072-digit limit.
    /// </summary>
    private static bool NumberOverflows(string raw)
    {
        var marker = raw.AsSpan().IndexOfAny('e', 'E');
        if (marker < 0)
        {
            return false;
        }

        return !long.TryParse(raw.AsSpan(marker + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent)
               || exponent < -MaxComponentNumberExponent
               || exponent > MaxComponentNumberExponent;
    }

    /// <summary>The optional <c>origin</c>: absent is <c>unknown</c>, and only <c>ci</c> or <c>local</c> may be declared.</summary>
    private static (string Origin, Error? Refusal) ParseOrigin(JsonElement body)
    {
        if (!body.TryGetProperty("origin", out var element))
        {
            return ("unknown", null);
        }

        if (element.ValueKind == JsonValueKind.String && element.GetString() is "ci" or "local")
        {
            return (element.GetString()!, null);
        }

        return ("unknown", Error.Invalid("origin must be \"ci\" or \"local\"", [new ErrorDetail("/origin", InvalidValue)]));
    }

    /// <summary>
    /// The optional <c>script_revisions</c>: at most <see cref="MaxScriptPins"/> entries, each one script with a
    /// <c>sha256:</c> content hash, and no script twice. Shape only; approval is a database answer.
    /// </summary>
    private static (IReadOnlyList<ScriptRevisionPin> Pins, Error? Refusal) ParseScriptRevisions(JsonElement body)
    {
        if (!body.TryGetProperty("script_revisions", out var element))
        {
            return ([], null);
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return ([], Error.Invalid("script_revisions must be an array", [new ErrorDetail("/script_revisions", InvalidValue)]));
        }

        if (element.GetArrayLength() > MaxScriptPins)
        {
            return ([], Error.Invalid(
                $"script_revisions holds at most {MaxScriptPins} entries",
                [new ErrorDetail("/script_revisions", InvalidValue)]));
        }

        var pins = new List<ScriptRevisionPin>(element.GetArrayLength());
        var seen = new HashSet<Guid>();
        var errors = new List<ErrorDetail>();
        var index = 0;
        foreach (var entry in element.EnumerateArray())
        {
            if (ParsePinEntry(entry, $"/script_revisions/{index}", errors) is { } pin)
            {
                if (!seen.Add(pin.ScriptId))
                {
                    AddPinDetail(errors, new ErrorDetail($"/script_revisions/{index}/script_id", InvalidValue));
                }
                else
                {
                    pins.Add(pin);
                }
            }

            index++;
        }

        return errors.Count > 0 ? ([], Error.Invalid("script_revisions carries an invalid entry", errors)) : (pins, null);
    }

    /// <summary>One <c>script_revisions</c> entry, or null when any member is missing, unknown or out of shape.</summary>
    private static ScriptRevisionPin? ParsePinEntry(JsonElement entry, string path, List<ErrorDetail> errors)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            AddPinDetail(errors, new ErrorDetail(path, InvalidValue));
            return null;
        }

        Guid? scriptId = null;
        string? contentHash = null;
        var hadMemberError = false;
        foreach (var member in entry.EnumerateObject())
        {
            switch (member.Name)
            {
                case "script_id" when member.Value.ValueKind == JsonValueKind.String && member.Value.TryGetGuid(out var id) && id != Guid.Empty:
                    scriptId = id;
                    break;
                case "content_hash" when member.Value.ValueKind == JsonValueKind.String && DigestShape.IsSha256(member.Value.GetString()):
                    contentHash = member.Value.GetString()!;
                    break;
                case "script_id" or "content_hash":
                    AddPinDetail(errors, new ErrorDetail($"{path}/{member.Name}", InvalidValue));
                    hadMemberError = true;
                    break;
                default:
                    AddPinDetail(errors, new ErrorDetail(RequestMemberPath.ForUnknown(member.Name, path), "additional_properties"));
                    hadMemberError = true;
                    break;
            }
        }

        if (scriptId is null && !hadMemberError)
        {
            AddPinDetail(errors, new ErrorDetail($"{path}/script_id", "required"));
            hadMemberError = true;
        }

        if (contentHash is null && !hadMemberError)
        {
            AddPinDetail(errors, new ErrorDetail($"{path}/content_hash", "required"));
            hadMemberError = true;
        }

        return hadMemberError || errors.Count > 0 ? null : new ScriptRevisionPin(scriptId!.Value, contentHash!);
    }

    private static void AddPinDetail(List<ErrorDetail> errors, ErrorDetail detail)
    {
        if (errors.Count < ContractValidationResult.MaxDetails)
        {
            errors.Add(detail);
        }
        else if (errors.Count == ContractValidationResult.MaxDetails)
        {
            errors.Add(new ErrorDetail(string.Empty, "truncated"));
        }
    }

    private static Result<RunCreateOutcome> BodyInvalid(string message, IReadOnlyList<ErrorDetail> details) =>
        Result.Failure<RunCreateOutcome>(Error.Invalid(message, details));

    /// <summary>The manifest row the handler derives from (Dapper maps the snake_case columns).</summary>
    private sealed class ManifestRow
    {
        public Guid SuiteRevisionId { get; set; }

        public Guid? EnvironmentRevisionId { get; set; }

        public string Document { get; set; } = string.Empty;
    }

    /// <summary>Whether the manifest's suite and environment revisions resolve in the project.</summary>
    private sealed class RevisionRow
    {
        public bool SuiteKnown { get; set; }

        public bool EnvironmentKnown { get; set; }
    }
}
