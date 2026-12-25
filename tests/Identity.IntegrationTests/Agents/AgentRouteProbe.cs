using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// Calls every route that carries <c>.AllowAgent()</c> once with one bearer token. A cut-off identity must be refused
/// on all of them, so a test names the whole set here instead of picking the routes it remembers.
/// <see cref="AgentRouteDenialTests"/> pins the agent-open set against the served route table.
/// </summary>
internal static class AgentRouteProbe
{
    /// <summary>The method and template of each agent route, with the body its call carries.</summary>
    private static readonly (HttpMethod Method, string Template, bool Body)[] Routes =
    [
        (HttpMethod.Post, "/v1/agents/jobs/claim", false),
        (HttpMethod.Post, "/v1/jobs/{j}/heartbeat", true),
        (HttpMethod.Post, "/v1/runs/{r}/events", true),
        (HttpMethod.Post, "/v1/runs/{r}/finalize", true),
        (HttpMethod.Post, "/v1/artifacts/upload-url", true),
        (HttpMethod.Post, "/v1/artifacts/{a}/complete", false),
    ];

    /// <summary>Number of routes the probe calls; equals the agent routes the host serves.</summary>
    internal static int RouteCount => Routes.Length;

    /// <summary>Calls each agent route once with <paramref name="bearerToken"/> and well-formed dummy ids and bodies.</summary>
    internal static async Task<IReadOnlyList<(string Route, HttpStatusCode Status, string? Code)>> CallEveryAgentRouteAsync(
        HttpClient client,
        string bearerToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        var answers = new List<(string Route, HttpStatusCode Status, string? Code)>(Routes.Length);
        foreach (var (method, template, hasBody) in Routes)
        {
            var path = template
                .Replace("{j}", Guid.CreateVersion7().ToString("D"), StringComparison.Ordinal)
                .Replace("{r}", Guid.CreateVersion7().ToString("D"), StringComparison.Ordinal)
                .Replace("{a}", Guid.CreateVersion7().ToString("D"), StringComparison.Ordinal);
            var body = hasBody ? BodyFor(template) : null;

            using var response = await AgentTestHarness.SendAsync(
                client,
                method,
                path,
                body,
                bearerToken,
                cancellationToken: cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            answers.Add(($"{method.Method} {template}", response.StatusCode, ErrorCode(text)));
        }

        return answers;
    }

    /// <summary>The smallest body each of the four body-carrying routes accepts as well formed.</summary>
    private static JsonObject BodyFor(string template) => template switch
    {
        "/v1/jobs/{j}/heartbeat" => new JsonObject
        {
            ["lease_id"] = Guid.CreateVersion7().ToString("D"),
            ["epoch"] = 1,
            ["status"] = "running",
        },
        "/v1/runs/{r}/events" => new JsonObject
        {
            ["schema_version"] = 1,
            ["events"] = new JsonArray(new JsonObject
            {
                ["schema_version"] = 1,
                ["event_id"] = Guid.CreateVersion7().ToString("D"),
                ["producer_id"] = "probe",
                ["sequence"] = 0,
                ["job_id"] = Guid.CreateVersion7().ToString("D"),
                ["epoch"] = 1,
                ["execution_key"] = new string('a', 64),
                ["attempt_no"] = 1,
                ["type"] = "test.started",
                ["occurred_at"] = "2026-12-25T12:00:00Z",
            }),
        },
        "/v1/runs/{r}/finalize" => new JsonObject
        {
            ["producer_id"] = "probe",
            ["shard"] = 1,
            ["last_sequence"] = 0,
            ["count"] = 0,
            ["manifest_hash"] = "sha256:" + new string('0', 64),
        },
        "/v1/artifacts/upload-url" => new JsonObject
        {
            ["run_id"] = Guid.CreateVersion7().ToString("D"),
            ["producer_id"] = "probe",
            ["execution_key"] = new string('a', 64),
            ["attempt_no"] = 1,
            ["kind"] = "junit",
            ["media_type"] = "application/json",
            ["bytes"] = 2,
            ["sha256"] = "sha256:" + new string('0', 64),
        },
        _ => new JsonObject(),
    };

    private static string? ErrorCode(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.ValueKind is JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind is JsonValueKind.Object
                && error.TryGetProperty("code", out var code)
                    ? code.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
