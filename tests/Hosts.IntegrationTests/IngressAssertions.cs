using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>Shared checks of the 00 §9.2 error envelope on a refusal from the edge.</summary>
internal static class IngressAssertions
{
    /// <summary>The code of the standard 413 refusal.</summary>
    public const string PayloadTooLarge = "payload_too_large";

    /// <summary>The code of every 429 refusal.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>Checks a raw-socket response: status, X-Request-Id, the envelope fields, and that no address leaks.</summary>
    public static void AssertEnvelope(RawResponse response, int status, string code, params string[] forbiddenText)
    {
        Assert.Equal(status, response.Status);
        AssertEnvelopeFields(response.Header("X-Request-Id"), response.Body, code, forbiddenText);
    }

    /// <summary>Checks an HttpClient response: status, X-Request-Id, the envelope fields, and that no address leaks.</summary>
    public static async Task AssertEnvelopeAsync(
        HttpResponseMessage response, int status, string code, params string[] forbiddenText)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var headers = HeaderValues(response, "X-Request-Id");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        AssertEnvelopeFields(headers, body, code, forbiddenText);
    }

    /// <summary>The single Retry-After of a response, as the integer seconds the contract promises.</summary>
    public static int RetryAfter(RawResponse response) => ParseRetryAfter(response.Header("Retry-After"));

    /// <summary>The single Retry-After of a response, as the integer seconds the contract promises.</summary>
    public static int RetryAfter(HttpResponseMessage response) => ParseRetryAfter(HeaderValues(response, "Retry-After"));

    private static string[] HeaderValues(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? [.. values] : [];

    private static int ParseRetryAfter(IReadOnlyList<string> values)
    {
        var text = Assert.Single(values);
        Assert.True(
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds),
            $"Retry-After must be an integer count of seconds, was '{text}'");
        Assert.InRange(seconds, 1, 86_400);
        return seconds;
    }

    private static void AssertEnvelopeFields(
        IReadOnlyList<string> requestIdHeaders, string body, string code, string[] forbiddenText)
    {
        var header = Assert.Single(requestIdHeaders);
        Assert.False(string.IsNullOrWhiteSpace(header));

        using var document = JsonDocument.Parse(body);
        var error = document.RootElement.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
        Assert.Equal(header, error.GetProperty("request_id").GetString());
        // A budget refusal must say it can be retried, or clients drop the request despite Retry-After.
        Assert.Equal(code is RateLimited or "unavailable", error.GetProperty("retryable").GetBoolean());
        Assert.Equal(JsonValueKind.Array, error.GetProperty("details").ValueKind);

        foreach (var text in forbiddenText.Where(value => !string.IsNullOrEmpty(value)))
        {
            Assert.DoesNotContain(text, body, StringComparison.Ordinal);
        }
    }
}
