using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>One request a fake provider received. The body is kept so a test can prove the provider got the value.</summary>
internal sealed record ProviderRequest(string Method, string Path, string? Bearer, string? ApiKey, string Body);

/// <summary>
/// A stand-in for an outside provider: records every request (path, bearer token, body) and answers through a
/// delegate. It is the proof that a planted value really travelled to the provider, which the scan cannot show
/// by itself (a value that never left the host would also be "absent" everywhere).
/// </summary>
internal sealed class ProviderFake(Func<ProviderRequest, HttpResponseMessage> respond) : HttpMessageHandler
{
    private readonly ConcurrentQueue<ProviderRequest> _requests = new();

    internal IReadOnlyList<ProviderRequest> Requests => [.. _requests];

    /// <summary>Whether any request carried the value as its bearer token or inside its body.</summary>
    internal bool Received(string value) =>
        _requests.Any(request => request.Bearer == value || request.ApiKey == value || request.Body.Contains(value, StringComparison.Ordinal));

    /// <summary>An Anthropic-shaped event stream that ends normally with token usage, which is what a key check accepts.</summary>
    internal static HttpResponseMessage Stream() =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}}\n\n"
                + "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"ok\"}}\n\n"
                + "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}\n\n"
                + "data: {\"type\":\"message_stop\"}\n\n",
                Encoding.UTF8,
                "text/event-stream"),
        };

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var seen = new ProviderRequest(
            request.Method.Method,
            request.RequestUri?.PathAndQuery ?? string.Empty,
            request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("x-api-key", out var keys) ? keys.FirstOrDefault() : null,
            body);
        _requests.Enqueue(seen);

        return respond(seen);
    }
}
