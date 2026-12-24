using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Linear issue writes (GraphQL). The marker is the issue id the client chooses, so the lookup asks for that one issue.
/// </summary>
internal sealed class LinearIssueWriter(HttpClient http, TimeProvider clock) : ITrackerIssueWriter
{
    private const string LinkTitle = "Evidgate evidence";
    private const string IssueFields = "id identifier title url";

    private static readonly Uri GraphQlUri = new("https://api.linear.app/graphql");

    public TrackerProvider Provider => TrackerProvider.Linear;

    public string Describe(IReadOnlyList<TrackerTextBlock> blocks)
    {
        var text = new StringBuilder();
        foreach (var block in blocks)
        {
            text.Append(text.Length == 0 ? "### " : "\n\n### ").Append(block.Heading);
            foreach (var line in block.Lines)
            {
                AppendPlain(text.Append("\n\n"), line.AsSpan().TrimStart());
            }
        }

        return text.ToString();
    }

    public async Task<TrackerCreateAnswer> CreateAsync(
        string accessToken, TrackerIssueRequest request, CancellationToken cancellationToken)
    {
        var variables = new
        {
            input = new
            {
                id = request.ClientIssueId,
                teamId = request.Target.ResourceId,
                title = request.Draft.Title,
                description = request.Draft.Description,
            },
        };
        using var reply = await SendAsync(
            accessToken,
            $"mutation($input: IssueCreateInput!) {{ issueCreate(input: $input) {{ success issue {{ {IssueFields} }} }} }}",
            variables,
            cancellationToken).ConfigureAwait(false);
        if (Data(reply, "issueCreate", "issue") is { } node && Issue(node) is { } issue)
        {
            return new TrackerCreateAnswer.Created(issue);
        }

        // Linear answers a rate limit as a 400, which proves nothing about what was filed.
        return TrackerWriteHttp.ProvesRefusal(reply.Status) && !IsRateLimit(reply)
            ? new TrackerCreateAnswer.Refused(reply.Status == HttpStatusCode.Unauthorized)
            : new TrackerCreateAnswer.Unknown();
    }

    public async Task<TrackerIssueRef?> FindByMarkerAsync(
        string accessToken, TrackerIssueTarget target, Guid operationId, Guid clientIssueId, CancellationToken cancellationToken)
    {
        using var reply = await SendAsync(
            accessToken,
            $"query($id: String!) {{ issue(id: $id) {{ {IssueFields} }} }}",
            new { id = clientIssueId.ToString("D") },
            cancellationToken).ConfigureAwait(false);
        return Data(reply, "issue") is { } node ? Issue(node) : null;
    }

    public async Task<bool> EnsureLinkAsync(
        string accessToken, TrackerIssueTarget target, string providerIssueId, Uri evidenceUrl, CancellationToken cancellationToken)
    {
        var url = evidenceUrl.AbsoluteUri;
        using var existing = await SendAsync(
            accessToken,
            "query($url: String!) { attachmentsForURL(url: $url) { nodes { issue { id } } } }",
            new { url },
            cancellationToken).ConfigureAwait(false);
        if (Data(existing, "attachmentsForURL", "nodes") is not { ValueKind: JsonValueKind.Array } nodes)
        {
            return false;
        }

        foreach (var node in nodes.EnumerateArray())
        {
            if (TrackerWriteHttp.Member(node, "issue") is { } issue && TrackerWriteHttp.Text(issue, "id") == providerIssueId)
            {
                return true;
            }
        }

        using var added = await SendAsync(
            accessToken,
            "mutation($input: AttachmentCreateInput!) { attachmentCreate(input: $input) { success } }",
            new { input = new { issueId = providerIssueId, title = LinkTitle, url } },
            cancellationToken).ConfigureAwait(false);
        return Data(added, "attachmentCreate", "success") is { ValueKind: JsonValueKind.True };
    }

    // Every ASCII punctuation mark is escaped: a note cannot become a link, a mention, an image or HTML.
    private static void AppendPlain(StringBuilder text, ReadOnlySpan<char> line)
    {
        foreach (var character in line)
        {
            if (char.IsAscii(character) && (char.IsPunctuation(character) || char.IsSymbol(character)))
            {
                text.Append('\\');
            }

            text.Append(character);
        }
    }

    // A GraphQL answer with an errors array is not trusted, whatever data stands next to it.
    private static JsonElement? Data(TrackerReply reply, params ReadOnlySpan<string> path)
    {
        if (!reply.IsSuccess
            || reply.Body is null
            || TrackerWriteHttp.Member(reply.Body.RootElement, "errors") is { ValueKind: not JsonValueKind.Null }
            || TrackerWriteHttp.Member(reply.Body.RootElement, "data") is not { } data)
        {
            return null;
        }

        return TrackerWriteHttp.Member(data, path);
    }

    private static bool IsRateLimit(TrackerReply reply) =>
        reply.Body is not null
        && TrackerWriteHttp.Member(reply.Body.RootElement, "errors") is { ValueKind: JsonValueKind.Array } errors
        && errors.EnumerateArray().Any(error =>
            TrackerWriteHttp.Member(error, "extensions", "code") is { ValueKind: JsonValueKind.String } code
            && code.GetString() == "RATELIMITED");

    private static TrackerIssueRef? Issue(JsonElement node)
    {
        var id = TrackerWriteHttp.Text(node, "id");
        var key = TrackerWriteHttp.Text(node, "identifier");
        if (!Guid.TryParse(id, out _) || !JiraShapes.IsIssueKey(key))
        {
            return null;
        }

        var url = TrackerWriteHttp.Text(node, "url");
        var trusted = Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps
            && parsed.UserInfo.Length == 0
            && parsed.Host == "linear.app";
        return new TrackerIssueRef(id!, key!, TrackerWriteHttp.Text(node, "title") ?? string.Empty, trusted ? url : null);
    }

    private Task<TrackerReply> SendAsync(
        string accessToken, string query, object variables, CancellationToken cancellationToken) =>
        TrackerWriteHttp.SendAsync(
            http, clock, HttpMethod.Post, GraphQlUri, accessToken, new { query, variables }, cancellationToken);
}
