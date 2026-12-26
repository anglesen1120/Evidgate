using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>
/// <c>EVIDGATE:Viewer</c>: the separate origins stored files open on. No content origin means the feature is off:
/// no address is issued and no host answers. Traces need the trace origin as well.
/// </summary>
internal sealed class ViewerOptions
{
    public const string SectionName = "EVIDGATE:Viewer";

    /// <summary>Scheme, host and port the report is served from.</summary>
    public string? ContentOrigin { get; init; }

    /// <summary>
    /// Scheme, host and port the trace viewer is served under. Every trace opens on its own name below that host, so
    /// that the storage and Service Worker of one trace are out of reach of another.
    /// </summary>
    public string? TraceOrigin { get; init; }

    /// <summary>The application's origin, the only one allowed to frame a report; defaults to the login base URL.</summary>
    public string? AppOrigin { get; set; }

    /// <summary>Base64 current signing key.</summary>
    public string? Key { get; internal set; }

    public int KeyVersion { get; init; } = 1;

    /// <summary>Base64 previous signing key, during a rotation.</summary>
    public string? PreviousKey { get; internal set; }

    public int? PreviousKeyVersion { get; init; }

    /// <summary>Reports this process streams at once.</summary>
    public int MaxStreams { get; init; } = 16;

    /// <summary>Reports of one organization this process streams at once.</summary>
    public int MaxStreamsPerOrg { get; init; } = 4;

    /// <summary>Longest a single report may take to stream.</summary>
    public int StreamTimeoutSeconds { get; init; } = 300;

    public bool Enabled => !string.IsNullOrWhiteSpace(ContentOrigin);

    /// <summary>The content origin, or null when the feature is off or the value is not an absolute URL.</summary>
    public Uri? ContentUri => Parse(ContentOrigin);

    /// <summary>The trace viewer's base origin, or null when traces do not open here.</summary>
    public Uri? TraceUri => Enabled ? Parse(TraceOrigin) : null;

    /// <summary>The application origin as a policy source.</summary>
    public string? AppSource => Parse(AppOrigin) is { } uri ? Serialize(uri, uri.IdnHost) : null;

    /// <summary>The content origin as a policy source.</summary>
    public string? ContentSource => ContentUri is { } uri ? Serialize(uri, uri.IdnHost) : null;

    /// <summary>
    /// The one origin the viewer of this artifact's trace runs on, as a browser writes it in <c>Origin</c>; null when
    /// traces do not open here.
    /// </summary>
    public string? TraceOriginOf(Guid artifactId) =>
        TraceUri is { } uri ? Serialize(uri, $"{artifactId:N}.{uri.IdnHost}") : null;

    // An origin in a header is ASCII, so the host is punycode; an IPv6 literal keeps its brackets.
    private static string Serialize(Uri uri, string idnHost)
    {
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : idnHost;

        return uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}";
    }

    private static Uri? Parse(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri : null;
}

/// <summary>Resolves the viewer keys through the secret seam after binding, like the other key groups.</summary>
internal sealed class ViewerOptionsSecretPostConfigure(ISecretProvider secrets) : IPostConfigureOptions<ViewerOptions>
{
    public void PostConfigure(string? name, ViewerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Key = secrets.GetSecret(SecretNames.ViewerKey);
        options.PreviousKey = secrets.GetSecret(SecretNames.ViewerPreviousKey);
    }
}

/// <summary>Fills an absent application origin from the login base URL.</summary>
internal sealed class ViewerAppOriginDefault(IConfiguration configuration) : IPostConfigureOptions<ViewerOptions>
{
    public void PostConfigure(string? name, ViewerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.AppOrigin)
            && Uri.TryCreate(configuration[ViewerOptionsValidator.LoginBaseUrlKey], UriKind.Absolute, out var login))
        {
            // A path on the base URL is not part of an origin.
            options.AppOrigin = login.GetLeftPart(UriPartial.Authority);
        }
    }
}
