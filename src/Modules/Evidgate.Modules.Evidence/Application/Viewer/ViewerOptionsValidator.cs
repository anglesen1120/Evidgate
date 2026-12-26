using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Viewer;

/// <summary>
/// Refuses a start that would serve stored files where they could reach the application: an origin that is not https
/// outside Development, that shares a site with the application or the operator ingress, or that has no key.
/// Messages name settings, never values.
/// </summary>
internal sealed class ViewerOptionsValidator(IConfiguration configuration, IHostEnvironment environment)
    : IValidateOptions<ViewerOptions>
{
    internal const string LoginBaseUrlKey = "EVIDGATE:Login:PublicBaseUrl";

    internal const string OperatorOriginKey = "EVIDGATE:Operator:Origin";

    private const string ContentKey = ViewerOptions.SectionName + ":ContentOrigin";

    private const string TraceKey = ViewerOptions.SectionName + ":TraceOrigin";

    // Public two-label suffixes a deployment plausibly registers under. A suffix missing here only makes the
    // comparison stricter: two names under it then count as one site and the start is refused.
    private static readonly HashSet<string> TwoLabelSuffixes = new(StringComparer.Ordinal)
    {
        "co.uk", "org.uk", "com.vn", "net.vn", "org.vn", "com.au", "net.au", "co.jp", "co.nz", "com.sg",
        "com.br", "co.in", "co.kr", "com.cn", "com.hk", "com.tw",
    };

    public ValidateOptionsResult Validate(string? name, ViewerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        HmacKeyRing.Validate(
            failures, ViewerOptions.SectionName, options.Key, options.KeyVersion, options.PreviousKey,
            options.PreviousKeyVersion);
        CheckLimits(failures, options);

        if (options.Enabled)
        {
            CheckOrigins(failures, options);
            if (string.IsNullOrWhiteSpace(options.Key))
            {
                failures.Add($"{ViewerOptions.SectionName}:Key is required when {ContentKey} is set");
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.TraceOrigin))
        {
            // The viewer reads the trace from the content origin; alone it would open nothing.
            failures.Add($"{ContentKey} is required when {TraceKey} is set");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>The part of a host name one registrant controls; an address or a single label stands for itself.</summary>
    internal static string SiteOf(string host)
    {
        var name = host.TrimEnd('.').ToLowerInvariant();
        var labels = name.Split('.');
        if (labels.Length < 3 || IPAddress.TryParse(name, out _))
        {
            return name;
        }

        var take = TwoLabelSuffixes.Contains($"{labels[^2]}.{labels[^1]}") ? 3 : 2;

        return string.Join('.', labels[^take..]);
    }

    private static void CheckLimits(List<string> failures, ViewerOptions options)
    {
        if (options.MaxStreams < 1 || options.MaxStreamsPerOrg < 1 || options.MaxStreamsPerOrg > options.MaxStreams)
        {
            failures.Add(
                $"{ViewerOptions.SectionName}:MaxStreamsPerOrg must be between 1 and {ViewerOptions.SectionName}:MaxStreams");
        }

        if (options.StreamTimeoutSeconds is < 1 or > 3600)
        {
            failures.Add($"{ViewerOptions.SectionName}:StreamTimeoutSeconds must be between 1 and 3600");
        }
    }

    private void CheckOrigins(List<string> failures, ViewerOptions options)
    {
        var content = Origin(failures, ContentKey, options.ContentOrigin);
        var app = Origin(failures, ViewerOptions.SectionName + ":AppOrigin", options.AppOrigin);
        var trace = string.IsNullOrWhiteSpace(options.TraceOrigin)
            ? null
            : Origin(failures, TraceKey, options.TraceOrigin);

        // An address has no names below it, so it could not give every trace its own.
        if (trace is not null && trace.HostNameType != UriHostNameType.Dns)
        {
            failures.Add($"{TraceKey} must name a domain, not an address");
        }

        if (app is null)
        {
            return;
        }

        if (content is not null)
        {
            CheckSite(failures, options, ContentKey, content);
        }

        // The two viewer origins may share a site: neither holds a credential.
        if (trace is not null)
        {
            CheckSite(failures, options, TraceKey, trace);
        }
    }

    private void CheckSite(List<string> failures, ViewerOptions options, string name, Uri origin)
    {
        var site = SiteOf(origin.IdnHost);
        foreach (var (key, value) in new[]
        {
            (ViewerOptions.SectionName + ":AppOrigin", options.AppOrigin),
            (LoginBaseUrlKey, configuration[LoginBaseUrlKey]),
            (OperatorOriginKey, configuration[OperatorOriginKey]),
        })
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var other)
                && string.Equals(SiteOf(other.IdnHost), site, StringComparison.Ordinal))
            {
                failures.Add($"{name} must not share a host name or registrable domain with {key}");
            }
        }
    }

    private Uri? Origin(List<string> failures, string key, string? value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var origin)
            && (origin.Scheme == Uri.UriSchemeHttps || (origin.Scheme == Uri.UriSchemeHttp && environment.IsDevelopment()))
            && origin.Host.Length > 0
            // A request's trailing dot is ignored, so a configured one would never match.
            && !origin.Host.EndsWith('.')
            && origin.UserInfo.Length == 0
            && origin.PathAndQuery == "/"
            && origin.Fragment.Length == 0)
        {
            return origin;
        }

        failures.Add(
            $"{key} must be an https origin (http only in Development) with no trailing dot, path, query or fragment");

        return null;
    }
}
