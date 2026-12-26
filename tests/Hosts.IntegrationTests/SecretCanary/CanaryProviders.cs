using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>One request a fake provider received. The body is kept so a test can prove the provider got the value.</summary>
internal sealed record ProviderRequest(string Method, string Path, string? Bearer, string Body);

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
        _requests.Any(request => request.Bearer == value || request.Body.Contains(value, StringComparison.Ordinal));

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var seen = new ProviderRequest(
            request.Method.Method,
            request.RequestUri?.PathAndQuery ?? string.Empty,
            request.Headers.Authorization?.Parameter,
            body);
        _requests.Enqueue(seen);

        return respond(seen);
    }
}
