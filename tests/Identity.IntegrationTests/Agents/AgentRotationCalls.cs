using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Shouldly;

namespace Identity.IntegrationTests.Agents;

/// <summary>The rotate request calls both key-rotation suites share, so the body and headers cannot drift.</summary>
internal static class AgentRotationCalls
{
    internal static async Task<(RotatedServiceIdentityResponse Result, string Raw)> RotateOkAsync(
        HttpClient client,
        Guid identityId,
        int? overlapMinutes,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var (status, body, _) = await RotateRawAsync(client, identityId, overlapMinutes, idempotencyKey, bearer: null, cancellationToken);
        status.ShouldBe(HttpStatusCode.OK, body);
        return (JsonSerializer.Deserialize<RotatedServiceIdentityResponse>(body, AgentTestHarness.Json)!, body);
    }

    internal static async Task<(HttpStatusCode Status, string Body, bool NoStore)> RotateRawAsync(
        HttpClient client,
        Guid identityId,
        int? overlapMinutes,
        string idempotencyKey,
        string? bearer,
        CancellationToken cancellationToken)
    {
        var body = overlapMinutes is null ? new JsonObject() : new JsonObject { ["overlap_minutes"] = overlapMinutes };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/service-identities/{identityId:D}/rotate");
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return (response.StatusCode, text, response.Headers.CacheControl?.NoStore == true);
    }

    internal static async Task<(HttpStatusCode Status, string Code)> CodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var (status, code, _) = await AgentTestHarness.RefusalAsync(response, cancellationToken);
        return (status, code);
    }

    internal static string CodeOf(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
