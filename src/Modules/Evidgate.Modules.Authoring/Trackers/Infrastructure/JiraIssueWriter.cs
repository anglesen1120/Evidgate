using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.AspNetCore.WebUtilities;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Jira Cloud issue writes (REST v3). The marker is a label: it travels with the create and is searchable with JQL,
/// which entity properties are not for an OAuth app. The project's create screen must offer the Labels field.
/// </summary>
internal sealed class JiraIssueWriter(HttpClient http, TimeProvider clock) : ITrackerIssueWriter
{
    private const string LinkTitle = "Evidgate evidence";
    private const int MaxGlobalId = 255;

    public TrackerProvider Provider => TrackerProvider.JiraCloud;

    public string Describe(IReadOnlyList<TrackerTextBlock> blocks)
    {
        var content = new List<object>();
        foreach (var block in blocks)
        {
            content.Add(new { type = "heading", attrs = new { level = 3 }, content = TextNode(block.Heading) });
            content.AddRange(block.Lines.Select(line => (object)new { type = "paragraph", content = TextNode(line) }));
        }

        return JsonSerializer.Serialize(new { type = "doc", version = 1, content });
    }

    public async Task<TrackerCreateAnswer> CreateAsync(
        string accessToken, TrackerIssueRequest request, CancellationToken cancellationToken)
    {
        if (Api(request.Target) is not { } api)
        {
            return new TrackerCreateAnswer.Refused(Unauthorized: false);
        }

        using var description = JsonDocument.Parse(request.Draft.Description);
        var body = new
        {
            fields = new
            {
                project = new { key = request.Target.ProjectKey },
                issuetype = new { name = "Bug" },
                summary = request.Draft.Title,
                description = description.RootElement,
                labels = new[] { Marker(request.OperationId) },
            },
        };
        using var reply = await SendAsync(HttpMethod.Post, new Uri($"{api}/issue"), accessToken, body, cancellationToken)
            .ConfigureAwait(false);
        if (reply.IsSuccess && reply.Body is { } created && Issue(created.RootElement, request.Draft.Title) is { } issue)
        {
            return new TrackerCreateAnswer.Created(issue);
        }

        return TrackerWriteHttp.ProvesRefusal(reply.Status)
            ? new TrackerCreateAnswer.Refused(reply.Status == HttpStatusCode.Unauthorized)
            : new TrackerCreateAnswer.Unknown();
    }

    public async Task<TrackerIssueRef?> FindByMarkerAsync(
        string accessToken, TrackerIssueTarget target, Guid operationId, Guid clientIssueId, CancellationToken cancellationToken)
    {
        if (Api(target) is not { } api)
        {
            return null;
        }

        // The key matched the project key shape and the marker is hexadecimal: neither can leave its quotes.
        var uri = new Uri(QueryHelpers.AddQueryString($"{api}/search/jql", new Dictionary<string, string?>
        {
            ["jql"] = $"project = \"{target.ProjectKey}\" AND labels = \"{Marker(operationId)}\"",
            ["fields"] = "summary",
            ["maxResults"] = "1",
        }));
        using var reply = await SendAsync(HttpMethod.Get, uri, accessToken, body: null, cancellationToken).ConfigureAwait(false);
        if (!reply.IsSuccess
            || reply.Body is null
            || TrackerWriteHttp.Member(reply.Body.RootElement, "issues") is not { ValueKind: JsonValueKind.Array } issues
            || issues.GetArrayLength() == 0)
        {
            return null;
        }

        var found = issues[0];
        var title = TrackerWriteHttp.Member(found, "fields") is { } fields ? TrackerWriteHttp.Text(fields, "summary") : null;
        return Issue(found, title ?? string.Empty);
    }

    public async Task<bool> EnsureLinkAsync(
        string accessToken, TrackerIssueTarget target, string providerIssueId, Uri evidenceUrl, CancellationToken cancellationToken)
    {
        if (Api(target) is not { } api || !JiraShapes.IsIssueId(providerIssueId))
        {
            return false;
        }

        var url = evidenceUrl.AbsoluteUri;
        var globalId = url.Length <= MaxGlobalId ? url : url[^MaxGlobalId..];
        var links = $"{api}/issue/{providerIssueId}/remotelink";
        var lookup = new Uri(QueryHelpers.AddQueryString(links, "globalId", globalId));
        using var existing = await SendAsync(HttpMethod.Get, lookup, accessToken, body: null, cancellationToken)
            .ConfigureAwait(false);
        if (existing.IsSuccess)
        {
            return true;
        }

        if (existing.Status != HttpStatusCode.NotFound)
        {
            return false;
        }

        var body = new { globalId, @object = new { url, title = LinkTitle } };
        using var added = await SendAsync(HttpMethod.Post, new Uri(links), accessToken, body, cancellationToken)
            .ConfigureAwait(false);
        return added.IsSuccess;
    }

    private static string Marker(Guid operationId) => $"evidgate-{operationId:N}";

    private static object[] TextNode(string text) => [new { type = "text", text }];

    private static string? Api(TrackerIssueTarget target) =>
        JiraShapes.IsCloudId(target.ResourceId) && JiraShapes.IsProjectKey(target.ProjectKey)
            ? $"https://api.atlassian.com/ex/jira/{target.ResourceId}/rest/api/3"
            : null;

    private static TrackerIssueRef? Issue(JsonElement node, string title)
    {
        var id = TrackerWriteHttp.Text(node, "id");
        var key = TrackerWriteHttp.Text(node, "key");
        return JiraShapes.IsIssueId(id) && JiraShapes.IsIssueKey(key)
            ? new TrackerIssueRef(id!, key!, title, Url: null)
            : null;
    }

    private Task<TrackerReply> SendAsync(
        HttpMethod method, Uri uri, string accessToken, object? body, CancellationToken cancellationToken) =>
        TrackerWriteHttp.SendAsync(http, clock, method, uri, accessToken, body, cancellationToken);
}
