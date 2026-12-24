using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests;

/// <summary>
/// An ingest token may only opt in to <c>case:write</c> and <c>suite:write</c> when the
/// caller issuing or rotating it holds those codes itself; the refusal is a 403
/// <c>permission_escalation</c> before anything is written.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngestTokenScopeTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    [Fact]
    public async Task Create_CatalogWriteScopes_WithoutHoldingThem_Is403AndWritesNothing()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var limited = await SeedLimitedMemberAsync(org, Permissions.IngestToken.Write);
        await using var factory = Host(org, project, limited);
        using var client = factory.CreateClient();
        var before = await TokenCountAsync(org);

        var requests = new[]
        {
            new { name = "ci", scopes = new[] { Permissions.Case.Write } },
            new { name = "ci", scopes = new[] { Permissions.Suite.Write } },
            new { name = "ci", scopes = new[] { Permissions.Case.Write, Permissions.Suite.Write } },
        };

        foreach (var body in requests)
        {
            using var response = await PostAsync(client, $"/v1/projects/{project}/ingest-tokens", body);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body.ToString());
            (await ErrorCodeAsync(response)).ShouldBe("permission_escalation");
        }

        (await TokenCountAsync(org)).ShouldBe(before, "a refused escalation must not leave a token row");

        // Control: the same caller can still issue a default token.
        using var allowed = await PostAsync(client, $"/v1/projects/{project}/ingest-tokens", new { name = "default" });
        allowed.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await TokenCountAsync(org)).ShouldBe(before + 1);
    }

    [Fact]
    public async Task Create_WithOnlyCaseWrite_MayGrantCaseWriteButNotSuiteWrite()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var limited = await SeedLimitedMemberAsync(org, Permissions.IngestToken.Write, Permissions.Case.Write);
        await using var factory = Host(org, project, limited);
        using var client = factory.CreateClient();

        using var caseToken = await PostAsync(
            client,
            $"/v1/projects/{project}/ingest-tokens",
            new { name = "cases", scopes = new[] { Permissions.Case.Write } });
        caseToken.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var suiteRefused = await PostAsync(
            client,
            $"/v1/projects/{project}/ingest-tokens",
            new { name = "suites", scopes = new[] { Permissions.Suite.Write } });
        suiteRefused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(suiteRefused)).ShouldBe("permission_escalation");
    }

    [Fact]
    public async Task Rotate_OfACatalogWriteToken_Is403WithoutTheScope_AndAllowedWithIt()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var admin = await IdentityTestData.SeedActiveMemberAsync(Fixture, org, "tenant_admin", cancellationToken: Token);

        Guid tokenId;
        await using (var adminFactory = Host(org, project, admin))
        {
            using var adminClient = adminFactory.CreateClient();
            using var created = await PostAsync(
                adminClient,
                $"/v1/projects/{project}/ingest-tokens",
                new { name = "ci", scopes = new[] { Permissions.Suite.Write } });
            created.StatusCode.ShouldBe(HttpStatusCode.Created);
            tokenId = (await JsonDocument.ParseAsync(
                await created.Content.ReadAsStreamAsync(Token),
                cancellationToken: Token)).RootElement.GetProperty("token").GetProperty("id").GetGuid();
        }

        var limited = await SeedLimitedMemberAsync(org, Permissions.IngestToken.Write);
        var before = await TokenCountAsync(org);
        await using (var limitedFactory = Host(org, project, limited))
        {
            using var limitedClient = limitedFactory.CreateClient();
            using var refused = await limitedClient.PostAsync(
                $"/v1/ingest-tokens/{tokenId}/rotate", content: null, Token);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(refused)).ShouldBe("permission_escalation");
        }

        (await TokenCountAsync(org)).ShouldBe(before, "a refused rotation must not mint a successor");

        // The caller that holds suite:write rotates it, and the successor keeps the stored scope.
        await using var ownerFactory = Host(org, project, admin);
        using var ownerClient = ownerFactory.CreateClient();
        using var rotated = await ownerClient.PostAsync($"/v1/ingest-tokens/{tokenId}/rotate", content: null, Token);
        rotated.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var rotatedBody = JsonDocument.Parse(await rotated.Content.ReadAsStringAsync(Token));
        rotatedBody.RootElement.GetProperty("token").GetProperty("scopes").EnumerateArray()
            .Select(scope => scope.GetString()).Order(StringComparer.Ordinal)
            .ShouldBe([Permissions.Suite.Write]);
        (await TokenCountAsync(org)).ShouldBe(before + 1);
    }

    // Minting a token needs the CI pepper; without it every create is 503 before the scope check.
    private static readonly IReadOnlyDictionary<string, string?> CiPepper = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["EVIDGATE:Ci:Pepper"] = CiKeyMaterial.Create().Pepper,
        ["EVIDGATE:Ci:PepperVersion"] = "2",
    };

    private IdentityApiFactory Host(Guid org, Guid project, Guid userId) =>
        IdentityApiFactory.Start(
            Fixture,
            new IdentityHostSetup(org, ProjectId: project, Principal: RequestPrincipal.Member(userId), Configuration: CiPepper));

    /// <summary>
    /// An active member holding <c>viewer</c> plus an org-scoped custom role with
    /// <paramref name="permissions"/>; the viewer role never carries the catalog-write codes.
    /// </summary>
    private async Task<Guid> SeedLimitedMemberAsync(Guid org, params string[] permissions)
    {
        var userId = await IdentityTestData.SeedActiveMemberAsync(Fixture, org, "viewer", cancellationToken: Token);
        var roleId = Guid.CreateVersion7();
        await Fixture.SeedAsync(
            """
            insert into public.role (id, org_id, code, name, is_builtin, kind)
            values (@id, @org_id, @code, 'Ingest admin', false, 'member')
            """,
            [
                ("id", roleId),
                ("org_id", org),
                ("code", "ingest_admin_" + roleId.ToString("N")),
            ],
            Token);

        foreach (var permission in permissions)
        {
            await IdentityTestData.GrantAsync(Fixture, org, roleId, permission, Token);
        }

        await IdentityTestData.GrantRoleToMemberAsync(Fixture, org, userId, roleId, Token);
        return userId;
    }

    private static Task<HttpResponseMessage> PostAsync<TBody>(HttpClient client, string path, TBody body) =>
        client.PostAsync(path, JsonContent.Create(body), TestContext.Current.CancellationToken);

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.GetProperty("error").GetProperty("code").GetString();
    }

    private async Task<long> TokenCountAsync(Guid org)
    {
        await using var scope = await Fixture.BeginTenantScopeAsync(org, cancellationToken: Token);
        return await scope.Db.ScalarAsync<long>(
            "select count(*) from public.ingest_token where org_id = @org_id",
            new { org_id = org },
            Token);
    }
}
