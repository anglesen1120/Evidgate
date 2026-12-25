using Evidgate.Modules.Evidence.Application.Artifacts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>Builds the viewer address of one artifact: <c>{content origin}/{artifact id}?t={token}</c>.</summary>
internal sealed class ViewerAddresses(IOptions<ViewerOptions> options, ViewerTokens tokens)
{
    /// <summary>The query parameter that carries the token.</summary>
    internal const string TokenParameter = "t";

    /// <summary>
    /// The address for a row the caller was already allowed to download, or null when no viewer origin is configured
    /// or the artifact is not a report that may open as a page.
    /// </summary>
    internal Uri? For(ArtifactReadRow row) =>
        options.Value is { Enabled: true, ContentUri: { } origin } && ViewableReport.Allows(row)
            ? new Uri(origin, $"/{row.Id:D}?{TokenParameter}={tokens.Issue(row.OrgId, row.ProjectId, row.Id, row.Kind)}")
            : null;
}
