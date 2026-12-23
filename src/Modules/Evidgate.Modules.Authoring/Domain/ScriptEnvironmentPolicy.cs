using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>The resolved environment a generation session may visit: one base URL and the origins it allows.</summary>
/// <param name="Key">The environment key.</param>
/// <param name="BaseUrl">The stored base URL the session starts at.</param>
/// <param name="RevisionHash">The revision hash the base URL came from.</param>
/// <param name="AllowedOrigins">The distinct origins of every stored base URL, sorted.</param>
internal sealed record ScriptEnvironmentResolution(
    string Key,
    string BaseUrl,
    string RevisionHash,
    IReadOnlyList<string> AllowedOrigins);

/// <summary>
/// The origin rules of a script generation context: the stored base URLs are judged by the shared URL rule, the base
/// URL is <c>web</c> or the only entry, every origin must share one scheme and one host class, plain http is loopback
/// only, and link-local, unspecified and metadata addresses are refused whatever their spelling.
/// </summary>
internal static class ScriptEnvironmentPolicy
{
    /// <summary>The refusal of a stored URL that the shared URL rule rejects.</summary>
    internal const string InvalidUrl = "invalid_url";

    /// <summary>The refusal of origins that are not one scheme and one approved host class.</summary>
    internal const string NotApproved = "environment_not_approved";

    private static readonly IPAddress MetadataV6 = IPAddress.Parse("fd00:ec2::254");

    private enum HostClass
    {
        Refused,
        Loopback,
        Private,
        Public,
    }

    /// <summary>Resolves the stored revision, or the refusal reason (<see cref="InvalidUrl"/> or <see cref="NotApproved"/>).</summary>
    /// <param name="key">The environment key.</param>
    /// <param name="revisionHash">The revision hash of the stored configuration.</param>
    /// <param name="baseUrls">The stored base URLs by name.</param>
    internal static (ScriptEnvironmentResolution? Resolution, string? Refusal) Resolve(
        string key,
        string revisionHash,
        IReadOnlyDictionary<string, string> baseUrls)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(revisionHash);
        ArgumentNullException.ThrowIfNull(baseUrls);

        var parsed = new List<(string Name, string Url, Uri Uri)>(baseUrls.Count);
        foreach (var (name, url) in baseUrls)
        {
            if (UrlSafety.Problem(name, url) is not null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return (null, InvalidUrl);
            }

            parsed.Add((name, url, uri));
        }

        if (SelectBase(parsed) is not { } baseEntry)
        {
            return (null, NotApproved);
        }

        var classes = new HashSet<HostClass>();
        var schemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var origins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in parsed)
        {
            var hostClass = ClassifyHost(entry.Uri);
            if (hostClass == HostClass.Refused
                || (entry.Uri.Scheme == Uri.UriSchemeHttp && hostClass != HostClass.Loopback))
            {
                return (null, NotApproved);
            }

            classes.Add(hostClass);
            schemes.Add(entry.Uri.Scheme);
            origins.Add(Origin(entry.Uri));
        }

        if (classes.Count != 1 || schemes.Count != 1)
        {
            return (null, NotApproved);
        }

        return (new ScriptEnvironmentResolution(
            key,
            baseEntry.Url,
            revisionHash,
            [.. origins.Order(StringComparer.Ordinal)]), null);
    }

    private static (string Name, string Url, Uri Uri)? SelectBase(List<(string Name, string Url, Uri Uri)> entries)
    {
        var web = entries.FirstOrDefault(entry => string.Equals(entry.Name, "web", StringComparison.Ordinal));
        if (web.Url is not null)
        {
            return web;
        }

        return entries.Count == 1 ? entries[0] : null;
    }

    private static string Origin(Uri uri)
    {
        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(CultureInfo.InvariantCulture);

        // IdnHost drops the brackets of an IPv6 literal, and an origin without them is not a URL.
        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost + "]" : uri.IdnHost;

        return uri.Scheme.ToLowerInvariant() + "://" + host.ToLowerInvariant() + port;
    }

    private static HostClass ClassifyHost(Uri uri)
    {
        var host = uri.IdnHost.TrimEnd('.');
        var bare = host.Trim('[', ']');

        if (IPAddress.TryParse(bare, out var ip) || TryParseNumericIpv4(uri.Host, out ip))
        {
            return ClassifyIp(ip);
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return HostClass.Loopback;
        }

        if (string.Equals(host, "metadata.google.internal", StringComparison.OrdinalIgnoreCase)
            || PublicNetworkAddress.IsBlockedName(host))
        {
            return HostClass.Refused;
        }

        return HostClass.Public;
    }

    private static HostClass ClassifyIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(MetadataV6))
        {
            return HostClass.Refused;
        }

        if (IPAddress.IsLoopback(ip))
        {
            return HostClass.Loopback;
        }

        var bytes = ip.GetAddressBytes();
        if (IsLinkLocal(ip, bytes) || IsMulticast(ip, bytes))
        {
            return HostClass.Refused;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return IsPrivateV4(bytes) ? HostClass.Private
                : PublicNetworkAddress.IsBlocked(ip) ? HostClass.Refused : HostClass.Public;
        }

        if ((bytes[0] & 0xfe) == 0xfc)
        {
            return HostClass.Private;
        }

        return PublicNetworkAddress.IsBlocked(ip) ? HostClass.Refused : HostClass.Public;
    }

    private static bool IsLinkLocal(IPAddress ip, byte[] b) =>
        (ip.AddressFamily == AddressFamily.InterNetwork && b[0] == 169 && b[1] == 254)
        || (ip.AddressFamily == AddressFamily.InterNetworkV6 && b[0] == 0xfe && (b[1] & 0xc0) == 0x80);

    private static bool IsMulticast(IPAddress ip, byte[] b) =>
        (ip.AddressFamily == AddressFamily.InterNetwork && b[0] >= 224)
        || (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6Multicast);

    private static bool IsPrivateV4(byte[] b) =>
        b[0] == 10
        || (b[0] == 172 && b[1] is >= 16 and <= 31)
        || (b[0] == 192 && b[1] == 168);

    /// <summary>
    /// Parses the loose IPv4 spellings (a single 32-bit number, two or three dotted parts, octal and hex parts) that
    /// resolvers accept, so a numeric spelling of a refused address is never classified as a public DNS name.
    /// </summary>
    private static bool TryParseNumericIpv4(string host, out IPAddress address)
    {
        address = IPAddress.None;

        var parts = host.Split('.', StringSplitOptions.None);
        if (parts.Length is 0 or > 4)
        {
            return false;
        }

        var values = new uint[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            if (!TryParsePart(parts[index], out values[index]))
            {
                return false;
            }
        }

        uint packed;
        if (parts.Length == 1)
        {
            packed = values[0];
        }
        else
        {
            packed = 0;
            for (var index = 0; index < parts.Length - 1; index++)
            {
                if (values[index] > 255)
                {
                    return false;
                }

                packed = (packed << 8) | values[index];
            }

            var tailBits = 8 * (5 - parts.Length);
            var tailMax = (1u << tailBits) - 1;
            if (values[^1] > tailMax)
            {
                return false;
            }

            packed = (packed << tailBits) | values[^1];
        }

        Span<byte> bytes = stackalloc byte[4];
        bytes[0] = (byte)(packed >> 24);
        bytes[1] = (byte)(packed >> 16);
        bytes[2] = (byte)(packed >> 8);
        bytes[3] = (byte)packed;
        address = new IPAddress(bytes);

        return true;
    }

    private static bool TryParsePart(string part, out uint value)
    {
        value = 0;
        if (part.Length == 0)
        {
            return false;
        }

        if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return part.Length > 2 && uint.TryParse(part.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        if (part.Length > 1 && part[0] == '0')
        {
            foreach (var digit in part)
            {
                if (digit is < '0' or > '7')
                {
                    return false;
                }
            }

            return uint.TryParse(part.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        return uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
