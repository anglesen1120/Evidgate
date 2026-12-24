using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private sealed record CreatedToken(Guid Id, string Value);

    [Fact]
    public async Task Register_WithApiToken_StoresTokenCreatorMembershipAndAuditsTheToken()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        var token = await CreateTokenAsync(world, ["script:generate"]);
        var membership = await MembershipIdAsync(world, world.User);

        var context = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", Bearer(token.Value),
            new { manual_test_case_id = approved, environment_key = "staging" }, NewKey());
        context.Status.ShouldBe(HttpStatusCode.OK, context.ErrorMessage);

        var body = RegisterBody(world, approved, EnvironmentRevision, null, null);
        var created = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, Bearer(token.Value), body, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var scriptId = created.Id("script_id");

        (await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select created_by from public.generated_script where id = '{scriptId:D}'")).ShouldBe(membership);
        (await AuditActorAsync(world, "authoring.script.created", scriptId)).ShouldBe($"api_token|{token.Id:D}");
        (await AuditActorAsync(world, "authoring.script.context_read", approved)).ShouldBe($"api_token|{token.Id:D}");
    }

    [Fact]
    public async Task ApiToken_WithoutPermissionOrScopedElsewhere_IsForbidden()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        var body = RegisterBody(world, approved, EnvironmentRevision, null, null);
        var contextBody = new { manual_test_case_id = approved, environment_key = "staging" };

        var limited = await CreateTokenAsync(world, ["run:read"]);
        var contextRefused = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", Bearer(limited.Value), contextBody, NewKey());
        contextRefused.Status.ShouldBe(HttpStatusCode.Forbidden);
        contextRefused.ErrorCode.ShouldBe("permission_denied");
        var registerRefused = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, Bearer(limited.Value), body, NewKey());
        registerRefused.Status.ShouldBe(HttpStatusCode.Forbidden);
        registerRefused.ErrorCode.ShouldBe("permission_denied");

        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("scripts-other"));
        var scopedElsewhere = await CreateTokenAsync(world, ["script:generate"], projectId: otherProject);
        var mismatch = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", Bearer(scopedElsewhere.Value), contextBody, NewKey());
        mismatch.Status.ShouldBe(HttpStatusCode.Forbidden);
        mismatch.ErrorCode.ShouldBe("token_scope_mismatch");
        var registerMismatch = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, Bearer(scopedElsewhere.Value), body, NewKey());
        registerMismatch.Status.ShouldBe(HttpStatusCode.Forbidden);
        registerMismatch.ErrorCode.ShouldBe("token_scope_mismatch");
    }

    private static async Task<CreatedToken> CreateTokenAsync(
        World world,
        string[] permissions,
        Guid? user = null,
        Guid? projectId = null)
    {
        var caller = TenancyApiFactory.Resolved(user: user ?? world.User, orgHeader: world.Org);
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{projectId ?? world.Project:D}/api-tokens",
            caller,
            new { name = "script-gen", permissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) },
            NewKey());
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return new CreatedToken(answer.Id(), answer.Text("token")!);
    }

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private Task<Guid> MembershipIdAsync(World world, Guid user) =>
        _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{user:D}'");

    internal Task<string> AuditActorAsync(World world, string action, Guid objectId) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select actor_type || '|' || actor_id from public.audit_log where org_id = '{world.Org:D}' and action = '{action}' and object_id = '{objectId:D}'");
}
