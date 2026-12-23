using System.Net;
using System.Security.Cryptography;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ApiTokenBearerTests
{
    /// <summary>A token holding <c>run:read</c> lists its project's runs and reads one run by id.</summary>
    [Fact]
    public async Task RunReads_WithRunRead_ListAndGetRun()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world, world.Project);
        var token = await CreateTokenAsync(world, [RunRead]);

        var list = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        list.Body.GetRawText().ShouldContain(runId.ToString("D"));

        var get = await GetAsTokenAsync(world, $"/v1/runs/{runId:D}", token.Value);
        get.Status.ShouldBe(HttpStatusCode.OK, get.ErrorMessage);
        get.Text("run_id").ShouldBe(runId.ToString("D"));
    }

    /// <summary>A token without the route's permission is 403, while the same token reads the route it holds.</summary>
    [Fact]
    public async Task PermissionDenied_WhenTokenLacksTheRoutePermission()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world, world.Project);
        var token = await CreateTokenAsync(world, [DecisionRead]);

        var refused = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("permission_denied");

        var allowed = await GetAsTokenAsync(world, $"/v1/runs/{runId:D}/decision", token.Value);
        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.ErrorMessage);
    }

    /// <summary>Same org, another project is 403 <c>token_scope_mismatch</c>; another org is a 404.</summary>
    [Fact]
    public async Task ScopeMismatch_OtherProject403_OtherOrg404()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);

        var own = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);

        var sibling = await GetAsTokenAsync(world, $"/v1/projects/{world.OtherProject:D}/runs", token.Value);
        sibling.Status.ShouldBe(HttpStatusCode.Forbidden);
        sibling.ErrorCode.ShouldBe("token_scope_mismatch");

        var foreignUser = Guid.CreateVersion7();
        var foreignOrg = await CreateOrgAsync(world.Client, foreignUser, Unique.Slug("foreign"));
        var foreignProject = await CreateProjectAsync(world.Client, foreignUser, foreignOrg, "foreign-project");
        var foreign = await GetAsTokenAsync(world, $"/v1/projects/{foreignProject:D}/runs", token.Value);
        var unknown = await GetAsTokenAsync(world, $"/v1/projects/{Guid.CreateVersion7():D}/runs", token.Value);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreign, unknown);
    }

    /// <summary>The token list is 200 empty for an own project with no token and 404 for unknown or foreign projects.</summary>
    [Fact]
    public async Task TokenList_OwnEmpty200_UnknownAndForeign404()
    {
        await using var world = await StartAsync();

        var own = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.OtherProject:D}/api-tokens", world.Admin);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        own.Body.GetProperty("items").GetArrayLength().ShouldBe(0);

        var unknown = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{Guid.CreateVersion7():D}/api-tokens", world.Admin);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);

        var foreignUser = Guid.CreateVersion7();
        var foreignOrg = await CreateOrgAsync(world.Client, foreignUser, Unique.Slug("foreign-list"));
        var foreignProject = await CreateProjectAsync(world.Client, foreignUser, foreignOrg, "foreign-project");
        var foreign = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{foreignProject:D}/api-tokens", world.Admin);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>Non-GET, unmarked-without-project and excluded routes are 403 <c>permission_denied</c>.</summary>
    [Fact]
    public async Task NonGet_UnmarkedAndExcludedRoutes_Are403PermissionDenied()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);

        var positive = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        positive.Status.ShouldBe(HttpStatusCode.OK, positive.ErrorMessage);

        var delete = await world.Client.SendAsync(
            HttpMethod.Delete, $"/v1/api-tokens/{Guid.CreateVersion7():D}", Bearer(token.Value));
        delete.Status.ShouldBe(HttpStatusCode.Forbidden);
        delete.ErrorCode.ShouldBe("permission_denied");

        var unmarked = await GetAsTokenAsync(world, $"/v1/orgs/{world.Org:D}/memberships", token.Value);
        unmarked.Status.ShouldBe(HttpStatusCode.Forbidden);
        unmarked.ErrorCode.ShouldBe("permission_denied");

        var intake = await GetAsTokenAsync(
            world, $"/v1/projects/{world.Project:D}/authoring/intakes/{Guid.CreateVersion7():D}", token.Value);
        intake.Status.ShouldBe(HttpStatusCode.Forbidden);
        intake.ErrorCode.ShouldBe("permission_denied");

        var generation = await GetAsTokenAsync(
            world, $"/v1/projects/{world.Project:D}/authoring/generations/{Guid.CreateVersion7():D}", token.Value);
        generation.Status.ShouldBe(HttpStatusCode.Forbidden);
        generation.ErrorCode.ShouldBe("permission_denied");
    }

    /// <summary>The tenantless CI token exchange refuses a bearer token and never authenticates it.</summary>
    [Fact]
    public async Task TenantlessCiToken_DoesNotAcceptOrStampTheToken()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);

        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            "/v1/ci/token",
            Bearer(token.Value),
            new { ingest_token = string.Empty });

        answer.Status.ShouldBe(HttpStatusCode.Unauthorized);
        answer.ErrorCode.ShouldBe("token_invalid");
        (await _fixture.ScalarAsync<DateTime?>(_database, $"select last_used_at from public.api_token where id = '{token.Id:D}'"))
            .ShouldBeNull();

        var positive = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        positive.Status.ShouldBe(HttpStatusCode.OK, positive.ErrorMessage);
    }

    /// <summary>Wrong secret, unknown prefix, malformed <c>evg_</c> and expired-with-wrong-secret share one body.</summary>
    [Fact]
    public async Task UnknownToken_BodiesAreIdenticalAcrossAllFourCases()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        var wrongSecret = await GetAsTokenAsync(world, path, $"evg_{token.Prefix}_{new string('x', 43)}");
        var unknownPrefix = await GetAsTokenAsync(
            world, path, $"evg_{Guid.NewGuid().ToString("N")[..12]}_{new string('B', 43)}");
        var malformed = await GetAsTokenAsync(world, path, "evg_malformed");

        await ExpireTokenAsync(token.Id);
        var expiredWrong = await GetAsTokenAsync(world, path, $"evg_{token.Prefix}_{new string('y', 43)}");

        foreach (var answer in new[] { wrongSecret, unknownPrefix, malformed, expiredWrong })
        {
            answer.Status.ShouldBe(HttpStatusCode.Unauthorized);
            answer.ErrorCode.ShouldBe("token_unknown");
            ShouldBeSameRefusal(answer, wrongSecret);
        }
    }

    /// <summary>Right secret: expired is <c>token_expired</c>; revoked is <c>token_revoked</c> on the next request.</summary>
    [Fact]
    public async Task ExpiredAndRevoked_RightSecret_AreDistinct401Codes()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var expiring = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, path, expiring.Value)).Status.ShouldBe(HttpStatusCode.OK);
        await ExpireTokenAsync(expiring.Id);
        var expired = await GetAsTokenAsync(world, path, expiring.Value);
        expired.Status.ShouldBe(HttpStatusCode.Unauthorized);
        expired.ErrorCode.ShouldBe("token_expired");

        var revocable = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, path, revocable.Value)).Status.ShouldBe(HttpStatusCode.OK);
        var revoke = await world.Client.SendAsync(
            HttpMethod.Delete, $"/v1/api-tokens/{revocable.Id:D}", world.Admin);
        revoke.Status.ShouldBe(HttpStatusCode.NoContent);
        var revoked = await GetAsTokenAsync(world, path, revocable.Value);
        revoked.Status.ShouldBe(HttpStatusCode.Unauthorized);
        revoked.ErrorCode.ShouldBe("token_revoked");

        var revokedWrong = await GetAsTokenAsync(world, path, $"evg_{revocable.Prefix}_{new string('z', 43)}");
        revokedWrong.Status.ShouldBe(HttpStatusCode.Unauthorized);
        revokedWrong.ErrorCode.ShouldBe("token_unknown");
    }

    /// <summary>The previous pepper still verifies a stored token; a retired pepper answers <c>token_unknown</c>.</summary>
    [Fact]
    public async Task PepperRotation_PreviousVerifies_RetiredIsUnknown()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        var rotated = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Ci:Pepper"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["EVIDGATE:Ci:PepperVersion"] = "3",
            ["EVIDGATE:Ci:PreviousPepper"] = Convert.ToBase64String(TenancyApiFactory.Keys.Pepper),
            ["EVIDGATE:Ci:PreviousPepperVersion"] = "2",
        };
        await using (var previousHost = TenancyApiFactory.Ci(
            _fixture.AppConnectionString(_database), HostConfiguration(rotated)))
        using (var previousClient = previousHost.CreateClient())
        {
            var accepted = await previousClient.SendAsync(HttpMethod.Get, path, Bearer(token.Value));
            accepted.Status.ShouldBe(HttpStatusCode.OK, $"previous pepper must verify: {accepted.ErrorMessage}");
        }

        var retired = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Ci:Pepper"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["EVIDGATE:Ci:PepperVersion"] = "3",
        };
        await using var retiredHost = TenancyApiFactory.Ci(
            _fixture.AppConnectionString(_database), HostConfiguration(retired));
        using var retiredClient = retiredHost.CreateClient();
        var refused = await retiredClient.SendAsync(HttpMethod.Get, path, Bearer(token.Value));
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_unknown");
    }
}
