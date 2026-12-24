using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>The derived identity of one generated script: the content-derived row id, its content hash and the fingerprint.</summary>
/// <param name="ScriptId">The UUIDv8 derived from the preimage.</param>
/// <param name="Fingerprint">The lowercase hex SHA-256 of the preimage (the client's Idempotency-Key).</param>
/// <param name="ContentHash"><c>sha256:</c> over the whole content text.</param>
internal sealed record GeneratedScriptIdentity(Guid ScriptId, string Fingerprint, string ContentHash);

/// <summary>
/// The script id derivation: the id is a function of the tenant, the project, the case version, the environment
/// revision and the content body, so the same bytes register once per tenant and the server never trusts a client id.
/// </summary>
internal static class GeneratedScriptIdentityRules
{
    /// <summary>The first line marker the content must start with.</summary>
    internal const string MarkerPrefix = "// evidgate.script: ";

    private const string PreimageVersion = "evidgate.generated-script.v1";

    /// <summary>Whether <paramref name="content"/> starts with the marker line naming <paramref name="scriptId"/>.</summary>
    /// <param name="content">The whole content text.</param>
    /// <param name="scriptId">The id derived from the content.</param>
    internal static bool HasMatchingMarker(string content, Guid scriptId)
    {
        ArgumentNullException.ThrowIfNull(content);

        var lineEnd = content.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = lineEnd < 0 ? content : content[..lineEnd];

        return string.Equals(firstLine, MarkerPrefix + scriptId.ToString("D"), StringComparison.Ordinal);
    }

    /// <summary>Derives the script id, fingerprint and content hash of one registration request.</summary>
    /// <param name="orgId">The organization of the caller.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="caseId">The manual test case.</param>
    /// <param name="caseVersionNo">The approved case version the script was generated from.</param>
    /// <param name="environmentKey">The environment key.</param>
    /// <param name="environmentRevisionHash">The environment revision hash.</param>
    /// <param name="content">The whole content text, first line included.</param>
    internal static GeneratedScriptIdentity Derive(
        Guid orgId,
        Guid projectId,
        Guid caseId,
        int caseVersionNo,
        string environmentKey,
        string environmentRevisionHash,
        string content)
    {
        ArgumentNullException.ThrowIfNull(environmentKey);
        ArgumentNullException.ThrowIfNull(environmentRevisionHash);
        ArgumentNullException.ThrowIfNull(content);

        var body = Body(content);
        var preimage = string.Join(
            '\n',
            PreimageVersion,
            orgId.ToString("D"),
            projectId.ToString("D"),
            caseId.ToString("D"),
            caseVersionNo.ToString(CultureInfo.InvariantCulture),
            environmentKey,
            environmentRevisionHash,
            Hex(Sha256(body)));

        var digest = Sha256(preimage);
        var id = new Guid(digest.AsSpan(0, 16), bigEndian: true);
        var bytes = id.ToByteArray(bigEndian: true);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        id = new Guid(bytes, bigEndian: true);

        return new GeneratedScriptIdentity(id, Hex(digest), ContentHashOf(content));
    }

    /// <summary>The content address of one script text: <c>sha256:</c> over its whole UTF-8 bytes.</summary>
    /// <param name="content">The whole content text, first line included.</param>
    internal static string ContentHashOf(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        return "sha256:" + Hex(Sha256(content));
    }

    /// <summary>The content after its first line, without the separating newline.</summary>
    private static string Body(string content)
    {
        var lineEnd = content.IndexOf('\n', StringComparison.Ordinal);

        return lineEnd < 0 ? string.Empty : content[(lineEnd + 1)..];
    }

    private static byte[] Sha256(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
