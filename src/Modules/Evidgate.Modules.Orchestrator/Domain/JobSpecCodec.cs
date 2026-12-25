using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>
/// The one strict serialisation the job-spec writer and reader share: snake_case wire names, null optionals left out,
/// unknown members and null values for non-nullable members refused, and every document hashed over its RFC 8785
/// canonical form against <c>contracts/schemas/jobspec.v1.json</c>.
/// </summary>
internal static class JobSpecCodec
{
    /// <summary>The schema key of the document (<c>contracts/schemas/jobspec.v1.json</c>).</summary>
    internal const string SchemaKey = "jobspec.v1";

    /// <summary>The hosted runner's document (<c>contracts/schemas/jobspec.v2.json</c>).</summary>
    internal const string HostedSchemaKey = "jobspec.v2";

    /// <summary>The strict options shared by the writer and the reader, so one cannot accept what the other refuses.</summary>
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    /// <summary>The canonical UTF-8 bytes of <paramref name="spec"/>; throws when the record cannot be serialised.</summary>
    internal static byte[] Canonicalize(JobSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        return JsonCanonicalizer.CanonicalizeUtf8(JsonSerializer.SerializeToUtf8Bytes(spec, Strict));
    }

    /// <summary>The canonical UTF-8 bytes of the hosted document, written with the same strict options.</summary>
    internal static byte[] Canonicalize(HostedJobSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        return JsonCanonicalizer.CanonicalizeUtf8(JsonSerializer.SerializeToUtf8Bytes(spec, Strict));
    }

    /// <summary>The canonical UTF-8 bytes of stored JSON text; throws when the text is not valid JSON.</summary>
    internal static byte[] Canonicalize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        return JsonCanonicalizer.CanonicalizeUtf8(json);
    }

    /// <summary>The <c>sha256:</c> hash of canonical UTF-8 bytes.</summary>
    internal static string Hash(ReadOnlySpan<byte> canonicalUtf8) => CanonicalHash.FromCanonical(canonicalUtf8);

    /// <summary>The canonical bytes as text, the parameter the <c>jsonb</c> column receives.</summary>
    internal static string Text(byte[] canonicalUtf8) => Encoding.UTF8.GetString(canonicalUtf8);

    /// <summary>Writes a part of a job document (a pool's profile, a job's requirement) in the document's wire names.</summary>
    internal static string Write<T>(T value) => JsonSerializer.Serialize(value, Strict);

    /// <summary>The document of strict canonical bytes, or null when any member is missing, unknown, null or of the wrong shape.</summary>
    internal static JobSpec? Deserialize(ReadOnlySpan<byte> canonicalUtf8) => Read<JobSpec>(canonicalUtf8);

    /// <summary>Reads what <see cref="Write"/> wrote, or null when it is not exactly that shape.</summary>
    internal static T? Read<T>(ReadOnlySpan<byte> utf8)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(utf8, Strict);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
