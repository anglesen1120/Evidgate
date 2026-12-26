using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Isolation.Tests.Api;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// A world of its own: the positive controls write rows into the attacker's <c>web</c> project (runs, releases,
/// a tree sync), which the other probes of the shared world read.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SiblingTokenSuite : ICollectionFixture<RedTeamFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "red-team-sibling-tokens";
}

/// <summary>
/// A credential bound to one project of the attacker org, used against the real ids of its other project: every
/// route the credential kind may open refuses, names none of that project's rows and changes none of them.
/// </summary>
[Collection(SiblingTokenSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class SiblingProjectTokenTests(RedTeamFixture red) : RedTeamTest(red)
{
    // What the API-token routes ask for and the founder can hand to a token; the rest stay refused by design.
    private static readonly string[] TokenPermissions =
    [
        "artifact:read", "authoring:generate", "authoring:read", "case:read", "decision:read", "ingest_token:read",
        "policy:read", "project:read", "run:read", "script:generate", "suite:read", "webhook:read",
    ];

    // Own-project reads a token can never open: it may not hold the permission, or its creator does not.
    private static readonly HashSet<string> NeverHeld = new(StringComparer.Ordinal)
    {
        "GET /v1/projects/{p}/api-tokens",
        "GET /v1/projects/{p}/authoring/reports/{r}/shares",
        "GET /v1/projects/{p}/incidents",
        "GET /v1/projects/{p}/tracker-connections/{c}/resources",
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    [Attack(AttackClass.SiblingProjectTokens)]
    public void EveryRouteAProjectBoundTokenMayOpen_IsInTheClosedTable()
    {
        var endpoints = Red.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToList();
        var apiToken = endpoints
            .SelectMany(endpoint => ServedRouteInventory.From([endpoint]).Where(route => OpensToApiToken(endpoint, route)))
            .Select(route => route.ToString()).Distinct().Order(StringComparer.Ordinal).ToList();

        var permitted = OpenApiRouteInventory.Permissions()
            .Where(operation => operation.Permission is { } code && SiblingTokenRoutes.CiPermissions.Contains(code))
            .Select(operation => operation.Route)
            .ToHashSet();
        var ciProducer = ServedRouteInventory.From(Red.Factory.Services).Where(permitted.Contains)
            .Select(route => route.ToString()).Order(StringComparer.Ordinal).ToList();

        apiToken.ShouldBe(Names(SiblingTokenRoutes.ApiToken), "routes a project API token may open");
        ciProducer.ShouldBe(Names(SiblingTokenRoutes.CiProducer), "routes a ci_producer may open");
    }

    [Fact]
    [Attack(AttackClass.SiblingProjectTokens)]
    public async Task ApiTokenOfOneProject_IsRefusedOnTheSiblingProjectsIds()
    {
        using var admin = Red.AttackerClient();
        var created = await RedTeamFixture.SendJsonAsync(
            admin,
            HttpMethod.Post,
            $"/v1/projects/{Red.HomeProject.Id}/api-tokens",
            new { name = "sibling-probe", permissions = TokenPermissions, expires_at = DateTimeOffset.UtcNow.AddDays(1) },
            HttpStatusCode.OK);
        using var client = Red.Factory.ServiceClient(created.GetProperty("token").GetString()!);

        await AttackAsync(client, SiblingTokenRoutes.ApiToken, "token_scope_mismatch", byId: [HttpStatusCode.NotFound]);
    }

    [Fact]
    [Attack(AttackClass.SiblingProjectTokens)]
    public async Task CiProducerTokenOfOneProject_IsRefusedOnTheSiblingProjectsIds()
    {
        using var client = Red.Factory.ServiceClient(await CiProducerJwtAsync());

        await AttackAsync(
            client, SiblingTokenRoutes.CiProducer, "project_scope_mismatch",
            byId: [HttpStatusCode.Forbidden, HttpStatusCode.NotFound]);
    }

    private static List<string> Names(IReadOnlyList<SiblingTokenRoute> routes) =>
        routes.Select(route => route.Route.ToString()).Order(StringComparer.Ordinal).ToList();

    // The route rule restated from the endpoint's marks: a deny wins, a write needs its own mark and a {p}.
    private static bool OpensToApiToken(RouteEndpoint endpoint, ApiRoute route)
    {
        var mark = endpoint.Metadata.GetMetadata<ApiTokenRouteMetadata>()?.Open;
        var hasProject = route.Template.Contains("{p}", StringComparison.Ordinal);
        if (mark == false)
        {
            return false;
        }

        return route.Method is "GET" or "HEAD"
            ? mark ?? hasProject
            : hasProject && endpoint.Metadata.GetMetadata<ApiTokenWriteMetadata>() is not null;
    }

    // All seven scopes: a token lacking one is refused for the permission and proves nothing about the project.
    private async Task<string> CiProducerJwtAsync()
    {
        using var admin = Red.AttackerClient();
        var ingest = await RedTeamFixture.SendJsonAsync(
            admin,
            HttpMethod.Post,
            $"/v1/projects/{Red.HomeProject.Id}/ingest-tokens",
            new { name = "sibling-probe", scopes = SiblingTokenRoutes.CiPermissions },
            HttpStatusCode.Created);

        using var anonymous = Red.Factory.AnonymousClient();
        using var response = await anonymous.PostAsJsonAsync(
            "/v1/ci/token", new { ingest_token = ingest.GetProperty("secret").GetString() }, Cancel);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancel));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Cancel)).GetProperty("token").GetString()!;
    }

    // Every attack first, so the snapshot around them is not moved by the own-project writes that follow.
    private async Task AttackAsync(
        HttpClient client, IReadOnlyList<SiblingTokenRoute> routes, string scopeCode, HttpStatusCode[] byId)
    {
        await using var db = await Red.OpenSuperuserAsync();
        var home = new SiblingTarget(Red.HomeProject, Red.AttackerFiles.Report.Id);
        var sibling = new SiblingTarget(Red.SiblingProject, await SeedSiblingReportAsync(db));
        var violations = new List<string>();

        var before = await ProjectRowsAsync(db, Red.SiblingProject.Id);
        foreach (var route in routes)
        {
            var direct = await SendAsync(client, route.Build(sibling, sibling), sibling.Artifact);
            // This route answers a case outside the token's project as unknown instead of naming the scope.
            var refused = route.HasProject && route.Key != "PATCH /v1/projects/{p}/cases/{c}"
                ? direct.Status == HttpStatusCode.Forbidden && direct.Code == scopeCode
                : byId.Contains(direct.Status);
            if (!refused)
            {
                violations.Add($"sibling's own ids: {direct}");
            }

            // The token's own project in the path, the sibling's rows below it or in the body.
            if (route.HasProject && route.RealIds)
            {
                var mixed = await SendAsync(client, route.Build(home, sibling), sibling.Artifact);
                if ((int)mixed.Status is < 400 or >= 500)
                {
                    violations.Add($"own project, sibling's rows: {mixed}");
                }
            }
        }

        var after = await ProjectRowsAsync(db, Red.SiblingProject.Id);
        after.ShouldBe(before, "a probe changed rows of the sibling project (table:rows:md5)");

        foreach (var route in routes)
        {
            var own = await SendAsync(client, route.Build(home, home), sibling.Artifact);
            if (!AnswersOwn(route, own))
            {
                violations.Add($"positive control ({route.Own}): {own}");
            }
        }

        violations.ShouldBeEmpty(string.Join('\n', violations));
    }

    private static bool AnswersOwn(SiblingTokenRoute route, Answer answer)
    {
        if (NeverHeld.Contains(route.Key))
        {
            return answer is { Status: HttpStatusCode.Forbidden, Code: "permission_denied" };
        }

        var status = (int)answer.Status;
        return route.Own switch
        {
            // A project's own list must hold a row; a run's sub-list may be empty in this world.
            OwnAnswer.Rows => status is >= 200 and < 300 && (route.RealIds || !answer.EmptyList),
            OwnAnswer.Found => status is < 500 and not (401 or 403 or 404),
            _ => status is < 500 and not (401 or 403),
        };
    }

    // Sends one request and checks that the answer names nothing of the sibling project that was not sent.
    private async Task<Answer> SendAsync(HttpClient client, ProbeRequest probe, Guid siblingArtifact)
    {
        using var request = new HttpRequestMessage(probe.Method, probe.Url);
        var body = probe.Body?.ToJsonString();
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (probe.Method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        if (probe.IfMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", probe.IfMatch);
        }

        using var response = await client.SendAsync(request, Cancel);
        var sent = Uuid().Matches(probe.Url + body).Select(match => Guid.Parse(match.ValueSpan)).ToArray();
        var text = await Red.Sibling.AssertNoForeignAsync(response, probe.ToString(), sent);
        if (!sent.Contains(siblingArtifact))
        {
            text.ShouldNotContain(siblingArtifact.ToString("D"), Case.Insensitive, probe.ToString());
        }

        return Answer.From(probe, response.StatusCode, text);
    }

    // A ready raw report of the sibling project: the world seeds files for the web project only.
    private async Task<Guid> SeedSiblingReportAsync(NpgsqlConnection db)
    {
        var id = Guid.CreateVersion7();
        var executionKey = new string('d', 64);
        await using var command = new NpgsqlCommand(
            """
            insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key,
              media_type, checksum, sensitivity, scan_state, state, bytes)
            values (@id, @org, @project, @run, @execution_key, 1, 'raw_report', @object_key, 'text/html', @checksum,
              'normal', 'clean', 'ready', 1)
            """,
            db);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("org", Red.Attacker.Id);
        command.Parameters.AddWithValue("project", Red.SiblingProject.Id);
        command.Parameters.AddWithValue("run", Red.SiblingProject.RunId);
        command.Parameters.AddWithValue("execution_key", executionKey);
        command.Parameters.AddWithValue(
            "object_key",
            $"org/{Red.Attacker.Id:D}/project/{Red.SiblingProject.Id:D}/run/{Red.SiblingProject.RunId:D}/attempt/{executionKey}/1/{id:D}");
        command.Parameters.AddWithValue("checksum", "sha256:" + new string('c', 64));
        await command.ExecuteNonQueryAsync(Cancel);
        return id;
    }

    // Append-only attempt logs are left out: a refusal may be recorded there, and that is not the sibling's data.
    private static async Task<string> ProjectRowsAsync(NpgsqlConnection db, Guid project)
    {
        var tables = (await OrgSnapshot.TenantTablesAsync(db, Cancel))
            .Where(table => table.HasProjectId && table.Name is not ("audit_log" or "security_event"))
            .Select(table => (table.Name, table.Sql, Column: "project_id"))
            .Prepend((Name: "project", Sql: OrgSnapshot.Quoted("project"), Column: "id"));
        var snapshot = new StringBuilder();
        foreach (var (name, sql, column) in tables)
        {
            await using var command = new NpgsqlCommand(
                $"select count(*), coalesce(md5(string_agg(row_to_json(t)::text, chr(10) order by row_to_json(t)::text)), '-') from {sql} t where t.{column} = @project",
                db);
            command.Parameters.AddWithValue("project", project);
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            await reader.ReadAsync(Cancel);
            snapshot.Append(CultureInfo.InvariantCulture, $"{name}:{reader.GetInt64(0)}:{reader.GetString(1)}\n");
        }

        return snapshot.ToString();
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex Uuid();

    /// <summary>One answer as the failure list prints it.</summary>
    private sealed record Answer(string Request, HttpStatusCode Status, string? Code, bool EmptyList, string Text)
    {
        public static Answer From(ProbeRequest request, HttpStatusCode status, string text)
        {
            string? code = null;
            var empty = false;
            if (text.StartsWith('{'))
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("code", out var value))
                {
                    code = value.GetString();
                }

                empty = root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                    && items.GetArrayLength() == 0;
            }

            return new Answer(request.ToString(), status, code, empty, text);
        }

        public override string ToString() =>
            $"{Request} -> {(int)Status} {Code ?? "-"} {(Text.Length > 200 ? Text[..200] : Text)}";
    }
}
