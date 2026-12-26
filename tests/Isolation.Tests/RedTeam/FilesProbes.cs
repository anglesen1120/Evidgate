using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Amazon.S3.Model;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>Everything a caller can tell two refusals apart by, bar the id of the request itself.</summary>
internal sealed record Refusal(HttpStatusCode Status, string Headers, string Body);

/// <summary>What the file, viewer and share link probes share.</summary>
internal static class FilesProbes
{
    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>One request; a write carries a fresh <c>Idempotency-Key</c>.</summary>
    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        return await client.SendAsync(request, Token).ConfigureAwait(false);
    }

    /// <summary>
    /// The answer to one request as the attacker sees it, after checking that it names nothing of the victim.
    /// <paramref name="sent"/> are the ids the request itself carried.
    /// </summary>
    internal static async Task<Refusal> RefusalAsync(
        Victim victim, HttpClient client, HttpMethod method, string url, object? body = null, params Guid[] sent)
    {
        using var response = await SendAsync(client, method, url, body).ConfigureAwait(false);
        return await RefusalOfAsync(victim, response, $"{method} {url}", sent).ConfigureAwait(false);
    }

    internal static async Task<Refusal> RefusalOfAsync(
        Victim victim, HttpResponseMessage response, string context, params Guid[] sent)
    {
        var text = await victim.AssertNoForeignAsync(response, context, sent).ConfigureAwait(false);
        var body = text.Length == 0 ? null : JsonNode.Parse(text);
        (body?["error"] as JsonObject)?.Remove("request_id");

        return new Refusal(
            response.StatusCode,
            $"{response.Headers.CacheControl} {response.Content.Headers.ContentType}",
            body?.ToJsonString() ?? string.Empty);
    }

    /// <summary>Every stored object under the org's two key prefixes.</summary>
    internal static async Task<string[]> StoredKeysAsync(RedTeamFixture red, Guid org)
    {
        using var client = red.Store.CreateClient();
        var keys = new List<string>();
        foreach (var prefix in (string[])[$"pending/{org:D}/", $"org/{org:D}/"])
        {
            var page = await client
                .ListObjectsV2Async(new ListObjectsV2Request { BucketName = red.Store.BucketName, Prefix = prefix }, Token)
                .ConfigureAwait(false);
            keys.AddRange(page.S3Objects?.Select(stored => stored.Key) ?? []);
        }

        return [.. keys.Order(StringComparer.Ordinal)];
    }
}
