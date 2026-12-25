using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Evidence.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>What one viewer address names: exactly one artifact of one project, until a moment.</summary>
internal sealed record ViewerClaims(
    Guid OrgId,
    Guid ProjectId,
    Guid ArtifactId,
    string Kind,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Signs and checks the token in a viewer address: <c>base64url(canonical claims).base64url(HMAC)</c>. The token is
/// a bearer value and is not single use: it opens its one artifact as often as asked until it expires.
/// </summary>
internal sealed class ViewerTokens
{
    /// <summary>How long an issued address works.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    // Far above any token this class writes; a longer value is refused before it is decoded.
    private const int MaxTokenLength = 512;

    private readonly HmacKeyRing _keys;
    private readonly IParsing _parsing;
    private readonly TimeProvider _time;

    public ViewerTokens(IOptions<ViewerOptions> options, IParsing parsing, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(parsing);
        ArgumentNullException.ThrowIfNull(time);

        var value = options.Value;
        _keys = new HmacKeyRing(value.Key, value.KeyVersion, value.PreviousKey, value.PreviousKeyVersion);
        _parsing = parsing;
        _time = time;
    }

    /// <summary>A token for one artifact, valid for <see cref="Lifetime"/>.</summary>
    internal string Issue(Guid orgId, Guid projectId, Guid artifactId, string kind)
    {
        var version = _keys.CurrentVersion;
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("artifact_id", artifactId);
            json.WriteNumber("expires_at", _time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds());
            json.WriteString("kind", kind);
            json.WriteString("org_id", orgId);
            json.WriteString("project_id", projectId);
            json.WriteNumber("v", version);
            json.WriteEndObject();
        }

        var claims = JsonCanonicalizer.CanonicalizeUtf8(buffer.WrittenSpan);
        var mac = _keys.Sign(version, claims)!;

        return Base64Url.EncodeToString(claims) + "." + Base64Url.EncodeToString(mac);
    }

    /// <summary>The claims of a token this platform signed and that has not expired; otherwise null.</summary>
    internal ViewerClaims? Verify(string? token)
    {
        if (token is null || token.Length is 0 or > MaxTokenLength)
        {
            return null;
        }

        var dot = token.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || !Base64Url.IsValid(token.AsSpan(0, dot)))
        {
            return null;
        }

        var claims = Base64Url.DecodeFromChars(token.AsSpan(0, dot));
        if (Read(claims) is not { } parsed || _keys.Sign(parsed.Version, claims) is not { } mac)
        {
            return null;
        }

        // Compared as text: two spellings of one MAC must not both pass.
        var expected = Encoding.ASCII.GetBytes(Base64Url.EncodeToString(mac));
        var presented = Encoding.ASCII.GetBytes(token[(dot + 1)..]);

        return CryptographicOperations.FixedTimeEquals(expected, presented) && _time.GetUtcNow() < parsed.Claims.ExpiresAt
            ? parsed.Claims
            : null;
    }

    // The claims are read before the signature can be checked, so they go through the bounded parser profile.
    private (int Version, ViewerClaims Claims)? Read(byte[] utf8)
    {
        using var content = new MemoryStream(utf8, writable: false);
        var parsed = _parsing.ParseJson(content, MaxTokenLength, CancellationToken.None);
        if (!parsed.IsSuccess)
        {
            return null;
        }

        try
        {
            using var document = parsed.Value;
            var root = document.RootElement;

            return (
                root.GetProperty("v").GetInt32(),
                new ViewerClaims(
                    root.GetProperty("org_id").GetGuid(),
                    root.GetProperty("project_id").GetGuid(),
                    root.GetProperty("artifact_id").GetGuid(),
                    root.GetProperty("kind").GetString() ?? string.Empty,
                    DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("expires_at").GetInt64())));
        }
        catch (Exception exception) when (exception is KeyNotFoundException
            or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
