using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>One provider answer: no status means no answer arrived, so what was sent may have been applied.</summary>
internal readonly record struct TrackerReply(HttpStatusCode? Status, JsonDocument? Body) : IDisposable
{
    internal bool IsSuccess => Status is >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices;

    public void Dispose() => Body?.Dispose();
}

internal static class TrackerWriteHttp
{
    private const int MaxResponseBytes = 256 * 1024;

    /// <summary>Sends one call, once. Redirects are not followed by the guarded handler chain.</summary>
    internal static async Task<TrackerReply> SendAsync(
        HttpClient http,
        TimeProvider clock,
        HttpMethod method,
        Uri uri,
        string accessToken,
        object? body,
        CancellationToken cancellationToken)
    {
        // Never sent: the framework's header error would quote the token.
        if (!TrackerImportHttp.IsUsableToken(accessToken))
        {
            return new TrackerReply(HttpStatusCode.Unauthorized, null);
        }

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        using var deadline = new CancellationTokenSource(TrackerImportHttp.PageDeadline, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        HttpStatusCode? status = null;
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            status = response.StatusCode;
            var read = await BoundedHttpBody.ReadJsonAsync(response.Content, MaxResponseBytes, requireObject: false, linked.Token)
                .ConfigureAwait(false);
            return new TrackerReply(status, read.Status == BoundedBodyStatus.Ok ? read.Document : null);
        }
        // A status that arrived is kept: a refusal stays a refusal when its body is cut.
        catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException)
        {
            return new TrackerReply(status, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new TrackerReply(status, null);
        }
    }

    /// <summary>Only a client error that cannot follow an applied write proves nothing was filed.</summary>
    internal static bool ProvesRefusal(HttpStatusCode? status) =>
        status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
        && status is not (HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests);

    internal static string? Text(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static JsonElement? Member(JsonElement node, params ReadOnlySpan<string> path)
    {
        foreach (var name in path)
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var next))
            {
                return null;
            }

            node = next;
        }

        return node;
    }
}
