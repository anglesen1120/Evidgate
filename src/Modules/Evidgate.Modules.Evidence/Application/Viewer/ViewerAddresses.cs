using Evidgate.Modules.Evidence.Application.Artifacts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>
/// Builds the viewer address of one artifact. The stored bytes are at <c>{content origin}/{artifact id}?t={token}</c>:
/// that is the address of a report, and the trace viewer of a trace gets it as its <c>trace</c> parameter.
/// </summary>
internal sealed class ViewerAddresses(IOptions<ViewerOptions> options, ViewerTokens tokens)
{
    /// <summary>The query parameter that carries the token.</summary>
    internal const string TokenParameter = "t";

    /// <summary>
    /// The address for a row the caller was already allowed to download, or null when the origin it needs is not
    /// configured or the artifact may not open in the browser.
    /// </summary>
    internal Uri? For(ArtifactReadRow row)
    {
        if (options.Value is not { Enabled: true, ContentUri: { } origin } configured
            || ViewableArtifact.Of(row) is not { } view)
        {
            return null;
        }

        var viewer = view == ArtifactView.Trace ? configured.TraceOriginOf(row.Id) : null;
        if (view == ArtifactView.Trace && viewer is null)
        {
            return null;
        }

        var token = tokens.Issue(row.OrgId, row.ProjectId, row.Id, row.Kind);
        var content = new Uri(origin, $"/{row.Id:D}?{TokenParameter}={token}");

        return viewer is null
            ? content
            : new Uri($"{viewer}/index.html?trace={Uri.EscapeDataString(content.AbsoluteUri)}");
    }
}
