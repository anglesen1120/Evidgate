using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Identity.Tokens;
using Evidgate.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests;

/// <summary>
/// A project API token cannot mutate a tenant route, leave the tenant filter, or act on token management.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ApiTokenClosedRouteTests
{
    private const string OperatorOrigin = "https://operator.evidgate.test";
    private const string PositiveRouteTemplate = "/v1/projects/{p}/runs";

    private readonly DatabaseFixture _fixture;

    public ApiTokenClosedRouteTests(DatabaseFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_Tenant_Mutating_Route_Refuses_A_Valid_Token_WithOnlyItsAuditRows()
    {
        await using var world = await StartWorldAsync();
        var served = ServedRouteTable.From(world.Host.Services);
        var mutating = served.Where(route => !HttpMethods.IsGet(route.Method) && !HttpMethods.IsHead(route.Method)).ToList();
        var nonTenant = mutating.Where(route => IsOutsideTenantFilter(route.Template)).ToList();
        var tenantRoutes = mutating.Where(route => !IsOutsideTenantFilter(route.Template)).ToList();

        mutating.Count.ShouldBe(157);
        nonTenant.Count.ShouldBe(14);
        tenantRoutes.Count.ShouldBe(143);

        var beforeRoutes = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        var beforeAudit = await AuditTotalAsync(world.Org);
        var beforeDenied = await DeniedAuditAsync(world.Org, world.TokenId);

        var violations = new List<string>();
        var context = RouteRequestContext.Fresh(world.Org, world.Project);
        foreach (var route in tenantRoutes)
        {
            using var response = await RouteProbe.SendAsync(
                world.Client,
                RouteRequests.Build(route, context) with { Bearer = world.Token },
                Token);
            if (await RouteProbe.DeniedViolationAsync(route, response, ApiErrorCode.PermissionDenied, Token) is { } violation)
            {
                violations.Add(violation);
            }
        }

        violations.ShouldBeEmpty(string.Join('\n', violations));

        var afterRoutes = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        var afterAudit = await AuditTotalAsync(world.Org);
        var afterDenied = await DeniedAuditAsync(world.Org, world.TokenId);
        (afterDenied - beforeDenied).ShouldBe(tenantRoutes.Count, "every refusal appends one api_token.use_denied row");
        (afterAudit - beforeAudit).ShouldBe(tenantRoutes.Count, "no other audit action was written");
        (afterRoutes - beforeRoutes).ShouldBe(tenantRoutes.Count, "a refused mutation must change no row besides its audit row");

        using var positive = await SendAsync(world.Client, HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs", world.Token);
        positive.StatusCode.ShouldBe(HttpStatusCode.OK, "positive control: the same token reads its own project");
    }

    [Fact]
    public async Task WriteMarked_GeneratedScriptRoute_Admits_A_Token_With_ScriptGenerate_And_Carries_Creator_Membership()
    {
        await using var world = await StartWorldAsync();
        var (token, tokenId) = await CreateTokenAsync(world.Client, world.Org, world.Project, Permissions.Script.Generate);

        var verifier = world.Host.Services.GetRequiredService<ApiTokenVerifier>();
        var route = new ApiTokenRoute(
            IsRead: false,
            Mark: null,
            OrgSegment: world.Org.ToString("D"),
            ProjectSegment: world.Project.ToString("D"),
            WriteMarked: true);
        var verdict = await verifier.VerifyAsync(token, route, Token);

        verdict.Refusal.ShouldBeNull("POST generated-scripts is write-marked and names the token's own project");
        verdict.Caller!.Principal.TokenCreatorMembershipId
            .ShouldBe(await MembershipIdAsync(world.Org, world.User));

        using var response = await SendAsync(
            world.Client,
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/generated-scripts/context",
            token,
            body: new { });
        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, "the token holds script:generate");
        response.StatusCode.ShouldNotBe(HttpStatusCode.NotFound, "the route must exist and be write-marked");
        (await DeniedAuditAsync(world.Org, tokenId)).ShouldBe(0, "the token was not refused at the route or permission gate");
    }

    [Fact]
    public async Task Routes_Outside_The_Tenant_Filter_NeverAccept_A_Token()
    {
        await using var world = await StartWorldAsync();
        var before = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        var beforeAudit = await AuditTotalAsync(world.Org);

        using (var positive = await SendAsync(world.Client, HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs", world.Token))
        {
            positive.StatusCode.ShouldBe(HttpStatusCode.OK, "positive control: the same token reads its own project");
        }

        using (var exchange = await SendAsync(world.Client, HttpMethod.Post, "/v1/ci/token", world.Token))
        {
            exchange.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await RouteProbe.CodeAsync(exchange, Token)).ShouldBe(ApiErrorCode.TokenInvalid);
        }

        using (var session = await SendAsync(
                   world.Client,
                   HttpMethod.Delete,
                   $"/v1/auth/sessions/{Guid.CreateVersion7():D}",
                   world.Token))
        {
            session.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await RouteProbe.CodeAsync(session, Token)).ShouldBe(ApiErrorCode.Unauthenticated);
        }

        using (var staff = await SendAsync(
                   world.Client,
                   HttpMethod.Get,
                   "/internal/operator/session",
                   world.Token,
                   host: "operator.evidgate.test"))
        {
            staff.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await RouteProbe.CodeAsync(staff, Token)).ShouldBe(ApiErrorCode.Unauthenticated);
        }

        var after = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        var afterAudit = await AuditTotalAsync(world.Org);
        after.ShouldBe(before, "a token presented on a non-tenant route must change no row of the organization");
        afterAudit.ShouldBe(beforeAudit, "a non-tenant refusal is not an api_token audit event");
    }

    [Fact]
    public async Task TokenManagementRoutes_Refuse_A_Valid_Token_AndLeaveTheTokenIntact()
    {
        await using var world = await StartWorldAsync();
        var beforeRoutes = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        var beforeAudit = await AuditTotalAsync(world.Org);
        var beforeDenied = await DeniedAuditAsync(world.Org, world.TokenId);
        var beforeTokens = await TokenRowsAsync(world.Org);
        var beforeActiveTokens = await ActiveTokenRowsAsync(world.Org);

        using (var memberList = await SendAsync(
                   world.Client,
                   HttpMethod.Get,
                   $"/v1/projects/{world.Project:D}/api-tokens",
                   bearer: null,
                   orgHeader: world.Org))
        {
            memberList.StatusCode.ShouldBe(HttpStatusCode.OK, "positive control: a member lists the project's tokens");
        }

        (HttpMethod Method, string Path, object? Body)[] attempts =
        [
            (HttpMethod.Get, $"/v1/projects/{world.Project:D}/api-tokens", null),
            (HttpMethod.Post, $"/v1/projects/{world.Project:D}/api-tokens",
                new { name = "refused", permissions = new[] { world.Permission }, expires_at = DateTimeOffset.UtcNow.AddDays(1) }),
            (HttpMethod.Delete, $"/v1/api-tokens/{world.TokenId:D}", null),
        ];
        foreach (var attempt in attempts)
        {
            using var response = await SendAsync(world.Client, attempt.Method, attempt.Path, world.Token, body: attempt.Body);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{attempt.Method} {attempt.Path}");
            (await RouteProbe.CodeAsync(response, Token)).ShouldBe(ApiErrorCode.PermissionDenied, $"{attempt.Method} {attempt.Path}");
        }

        (await TokenRowsAsync(world.Org)).ShouldBe(beforeTokens, "a refused create or revoke must not change the token table");
        (await ActiveTokenRowsAsync(world.Org)).ShouldBe(beforeActiveTokens, "the presented token stays active");
        var afterDenied = await DeniedAuditAsync(world.Org, world.TokenId);
        var afterAudit = await AuditTotalAsync(world.Org);
        var afterRoutes = await OrgRowCounter.CountAsync(_fixture, world.Org, Token);
        (afterDenied - beforeDenied).ShouldBe(3, "each token-management refusal writes one audit row naming the token");
        (afterAudit - beforeAudit).ShouldBe(3, "no other audit action was written");
        (afterRoutes - beforeRoutes).ShouldBe(3, "only the three audit rows were appended");

        using var still = await SendAsync(world.Client, HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs", world.Token);
        still.StatusCode.ShouldBe(HttpStatusCode.OK, "positive control: the token still reads its own project");
    }

    [Fact]
    public async Task AgentPoolRoutes_Refuse_A_Valid_Token()
    {
        await using var world = await StartWorldAsync();
        var pools = $"/v1/orgs/{world.Org:D}/agent-pools";
        var pool = $"{pools}/{Guid.CreateVersion7():D}";

        (HttpMethod Method, string Path, object? Body)[] attempts =
        [
            (HttpMethod.Get, pools, null),
            (HttpMethod.Get, pool, null),
            (HttpMethod.Post, pools, new { pool_key = "refused", concurrency_cap = 1 }),
            (HttpMethod.Patch, pool, new { state = "disabled" }),
        ];
        foreach (var attempt in attempts)
        {
            using var response = await SendAsync(world.Client, attempt.Method, attempt.Path, world.Token, body: attempt.Body);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{attempt.Method} {attempt.Path}");
            (await RouteProbe.CodeAsync(response, Token)).ShouldBe(ApiErrorCode.PermissionDenied, $"{attempt.Method} {attempt.Path}");
        }
    }

    private async Task<World> StartWorldAsync()
    {
        var (org, project) = await _fixture.SeedProjectAsync(cancellationToken: Token);
        var user = await IdentityTestData.SeedActiveMemberAsync(_fixture, org, "tenant_admin", cancellationToken: Token);
        var keys = CiKeyMaterial.Create();
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Ci:SigningKey"] = keys.SigningKey,
            ["EVIDGATE:Ci:Issuer"] = CiKeyMaterial.Issuer,
            ["EVIDGATE:Ci:Audience"] = CiKeyMaterial.Audience,
            ["EVIDGATE:Ci:Pepper"] = keys.Pepper,
            ["EVIDGATE:Ci:PepperVersion"] = "2",
            ["EVIDGATE:Operator:Origin"] = OperatorOrigin,
        };
        var host = IdentityApiFactory.Start(
            _fixture,
            new IdentityHostSetup(
                OrgId: org,
                Principal: RequestPrincipal.Member(user),
                ResolveTenant: true,
                Configuration: configuration));
        var client = host.CreateClient();

        try
        {
            var positive = ServedRouteTable.From(host.Services)
                .Single(route => route.Method == "GET" && route.Template == PositiveRouteTemplate);
            ServedRouteTable.IsUnpermissioned(positive).ShouldBeFalse("the positive control route must declare a permission");
            Permissions.TokenDenied.ShouldNotContain(positive.Permission);

            var (token, tokenId) = await CreateTokenAsync(client, org, project, positive.Permission);
            return new World(host, client, org, project, user, token, tokenId, positive.Permission);
        }
        catch
        {
            client.Dispose();
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<(string Token, Guid TokenId)> CreateTokenAsync(
        HttpClient client,
        Guid org,
        Guid project,
        string permission)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/projects/{project:D}/api-tokens")
        {
            Content = JsonContent.Create(new
            {
                name = "closed routes probe",
                permissions = new[] { permission },
                expires_at = DateTimeOffset.UtcNow.AddDays(7),
            }),
        };
        request.Headers.Add("X-Evidgate-Org", org.ToString("D"));

        using var response = await client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"creating the API token failed: {body}");

        using var document = JsonDocument.Parse(body);
        var token = document.RootElement.GetProperty("token").GetString();
        token.ShouldNotBeNullOrWhiteSpace();
        return (token!, document.RootElement.GetProperty("id").GetGuid());
    }

    private static bool IsOutsideTenantFilter(string template) =>
        template == "/v1/ci/token"
        || template == "/v1/agents/token"
        || template == "/v1/hosted-workers/token"
        || template == "/v1/webhooks/email-provider"
        || template.StartsWith("/v1/auth/", StringComparison.Ordinal);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string? bearer,
        object? body = null,
        Guid? orgHeader = null,
        string? host = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (orgHeader is { } org)
        {
            request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
        }

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        return await client.SendAsync(request, Token);
    }

    private async Task<long> ScalarLongAsync(string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(Token), System.Globalization.CultureInfo.InvariantCulture);
    }

    private Task<long> AuditTotalAsync(Guid org) => ScalarLongAsync(
        "select count(*) from public.audit_log where org_id = @org",
        ("org", org));

    private Task<long> DeniedAuditAsync(Guid org, Guid tokenId) => ScalarLongAsync(
        """
        select count(*)
          from public.audit_log
         where org_id = @org
           and action = 'api_token.use_denied'
           and actor_type = 'api_token'
           and actor_id = @token_id
           and metadata ->> 'reason' = 'permission_denied'
        """,
        ("org", org),
        ("token_id", tokenId.ToString("D")));

    private async Task<Guid> MembershipIdAsync(Guid org, Guid userId)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select id from public.membership where org_id = @org and user_id = @user";
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("user", userId);
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }

    private Task<long> TokenRowsAsync(Guid org) => ScalarLongAsync(
        "select count(*) from public.api_token where org_id = @org",
        ("org", org));

    private Task<long> ActiveTokenRowsAsync(Guid org) => ScalarLongAsync(
        "select count(*) from public.api_token where org_id = @org and revoked_at is null",
        ("org", org));

    private sealed record World(
        IdentityApiFactory Host,
        HttpClient Client,
        Guid Org,
        Guid Project,
        Guid User,
        string Token,
        Guid TokenId,
        string Permission) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
        }
    }
}
