using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Identity.SignUp;

/// <summary>One language of one released legal document: what a person accepts is these exact bytes.</summary>
internal sealed record ReleasedDocument(string Document, string Version, string Language, string Sha256);

/// <summary>The terms and privacy notice a new account accepts today. Empty means nobody can sign up.</summary>
internal interface IReleasedDocuments
{
    IReadOnlyList<ReleasedDocument> Documents { get; }
}

/// <summary>
/// The list shipped inside the module. It is read once, at registration, and a malformed file stops the host: a
/// half-read list would either refuse everybody or accept a document nobody released.
/// </summary>
internal sealed partial class ReleasedDocuments : IReleasedDocuments
{
    internal const string Terms = "terms";

    internal const string Privacy = "privacy";

    private const string ResourceName = "Evidgate.Modules.Identity.SignUp.released-documents.json";

    private ReleasedDocuments(IReadOnlyList<ReleasedDocument> documents) => Documents = documents;

    public IReadOnlyList<ReleasedDocument> Documents { get; }

    public static ReleasedDocuments LoadEmbedded()
    {
        using var stream = typeof(ReleasedDocuments).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"the embedded resource {ResourceName} is missing");

        return Parse(stream);
    }

    /// <exception cref="InvalidOperationException">The file is not the documented shape.</exception>
    internal static ReleasedDocuments Parse(Stream json)
    {
        ReleasedFile? file;
        try
        {
            file = JsonSerializer.Deserialize(json, ReleasedDocumentsJsonContext.Default.ReleasedFile);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("released-documents.json is not valid JSON of the documented shape", exception);
        }

        var documents = file?.Documents
            ?? throw new InvalidOperationException("released-documents.json needs a documents array");

        Validate(documents);

        return new ReleasedDocuments(documents);
    }

    private static void Validate(IReadOnlyList<ReleasedDocument> documents)
    {
        var seen = new HashSet<(string, string)>();
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in documents)
        {
            if (entry is not
                {
                    Document: Terms or Privacy,
                    Language: "vi" or "en",
                    Version: { } version,
                    Sha256: { } sha256,
                }
                || !VersionShape().IsMatch(version)
                || !Sha256Shape().IsMatch(sha256))
            {
                throw new InvalidOperationException("released-documents.json holds an entry with a missing or malformed member");
            }

            if (!seen.Add((entry.Document, entry.Language)))
            {
                throw new InvalidOperationException("released-documents.json lists a document and language twice");
            }

            if (versions.TryGetValue(entry.Document, out var current) && current != version)
            {
                throw new InvalidOperationException("released-documents.json holds two current versions of one document");
            }

            versions[entry.Document] = version;
        }
    }

    // The two shapes the legal_acceptance columns also enforce.
    [GeneratedRegex(@"\A[0-9A-Za-z][0-9A-Za-z._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionShape();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Shape();

    internal sealed record ReleasedFile(IReadOnlyList<ReleasedDocument>? Documents);

    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(ReleasedFile))]
    private sealed partial class ReleasedDocumentsJsonContext : JsonSerializerContext
    {
    }
}
