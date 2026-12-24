using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Refusals of the CI case-registration push: credential and scope refusals, conflicts, empty and incomplete trees,
/// and a suite member from another project or org, all writing nothing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseRegistrationRefusalTests(PostgresTenancyFixture fixture)
{
    private const string IdA = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f";
    private const string IdB = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e60";
    private const string IdC = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e61";
    private const string Commit1 = "aaaaaaa1111111";
    private const string Commit2 = "bbbbbbb2222222";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private static string[] Scopes => ["case:write", "suite:write"];

    private static readonly string[] ProjectApiTokenPermissions = ["run:read"];
    private static readonly string[] CaseWriteOnly = ["case:write"];

    private static string[] CaseIds(int count) =>
        [.. Enumerable.Range(0, count).Select(i => $"018f2f0e-8a52-7c4b-9d3e-{i:D12}")];

    private static (string Path, string Content)[] Files(IEnumerable<string> ids) =>
        [.. ids.Select((id, index) => ($"t/{index}.spec.ts", CaseRegistrationWorld.Annotated(id)))];

    private static async Task<ApiAnswer> RefusedAsync(CaseRegistrationWorld world, HttpClient client, string body,
        HttpStatusCode status, string code, Action<HttpRequestHeaders>? caller = null)
    {
        var before = await world.SnapshotAsync();
        var answer = await world.PushAsync(client, caller, body);
        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(code);
        (await world.SnapshotAsync()).ShouldBe(before);
        return answer;
    }

    [Fact]
    public async Task Push_WithoutTheCaseWriteScope_Is403_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project)).Client;

        await RefusedAsync(world, bearer,
            CaseRegistrationWorld.Body(Commit1, Files([IdA])), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task Push_DeclaringASuite_NeedsSuiteWrite_AndCaseWriteOnlyWithoutManifestCreatesNoSuite()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var caseOnly = (await world.BearerAsync(world.Project, "case:write")).Client;

        await RefusedAsync(world, caseOnly,
            CaseRegistrationWorld.Body(Commit1, Files([IdA]), CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA]))),
            HttpStatusCode.Forbidden, "forbidden");

        var pushed = await world.PushAsync(caseOnly, null, CaseRegistrationWorld.Body(Commit2, Files([IdA])));
        pushed.Status.ShouldBe(HttpStatusCode.OK, pushed.ErrorMessage);
        (await world.CountAsync("test_case")).ShouldBe(1);
        (await world.CountAsync("suite")).ShouldBe(0);
        (await world.CountAsync("suite_revision")).ShouldBe(0);
    }

    [Fact]
    public async Task Push_AnotherProjectsToken_Is403_ProjectScopeMismatch_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var sibling = (await world.BearerAsync(world.Sibling, Scopes)).Client;

        var answer = await RefusedAsync(world, sibling,
            CaseRegistrationWorld.Body(Commit1, Files([IdA])), HttpStatusCode.Forbidden, "project_scope_mismatch");
        answer.ErrorCode.ShouldBe("project_scope_mismatch");
    }

    // The new suite:write grant reaches the authored create route too, which names the project in its path.
    [Fact]
    public async Task SiblingProjectsToken_CannotCreateASuiteInThisProject()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var sibling = (await world.BearerAsync(world.Sibling, Scopes)).Client;
        var before = await world.SnapshotAsync();

        var answer = await sibling.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/suites", _ => { },
            new { name = "Planted", slug = "planted" }, RegistryApi.NewKey());

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("project_scope_mismatch");
        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_SessionUser_AndProjectApiToken_Are403_AndWriteNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        var body = CaseRegistrationWorld.Body(Commit1, Files([IdA]));

        await RefusedAsync(world, world.Client, body, HttpStatusCode.Forbidden, "forbidden", world.Admin);

        var created = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/api-tokens", world.Admin,
            new { name = "probe", permissions = ProjectApiTokenPermissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) });
        created.Status.ShouldBe(HttpStatusCode.OK, created.ErrorMessage);
        var token = created.Text("token")!;
        var expected = await world.SnapshotAsync();

        var answer = await world.PushAsync(world.Client, CaseRegistrationWorld.WithBearer(token), body);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("permission_denied");
        // A refused API token leaves its own denial row and nothing else.
        expected["audit_log"]++;
        (await world.SnapshotAsync()).ShouldBe(expected);
        (await world.AuditAsync())[^1].ShouldStartWith("api_token.use_denied|");
    }

    [Fact]
    public async Task Push_RevokedAndExpiredTokens_AreRefused_AndWriteNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        var body = CaseRegistrationWorld.Body(Commit1, Files([IdA]));

        var (secret, tokenId) = await world.MintAsync(world.Project, Scopes);
        var revoked = await world.Client.SendAsync(
            HttpMethod.Delete, $"/v1/ingest-tokens/{tokenId:D}", world.Admin, null, RegistryApi.NewKey());
        revoked.Status.ShouldBe(HttpStatusCode.NoContent);
        var revokedExchange = await IngestBearer.ExchangeAsync(world.Client, secret);
        revokedExchange.Status.ShouldBe(HttpStatusCode.Unauthorized);
        revokedExchange.ErrorCode.ShouldBe("token_revoked");

        var (expiringSecret, expiringId) = await world.MintAsync(world.Project, Scopes);
        await _fixture.ExecuteAsync(
            world.Database, $"update public.ingest_token set expires_at = now() - interval '1 minute' where id = '{expiringId:D}'");
        var expiredExchange = await IngestBearer.ExchangeAsync(world.Client, expiringSecret);
        expiredExchange.Status.ShouldBe(HttpStatusCode.Unauthorized);
        expiredExchange.ErrorCode.ShouldBe("token_expired");

        // An already-expired signed bearer is refused on the route itself.
        var issued = DateTime.UtcNow.AddMinutes(-10);
        var expiredBearer = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = CiTestKeys.Issuer,
            Audience = CiTestKeys.Audience,
            IssuedAt = issued,
            NotBefore = issued,
            Expires = issued.AddMinutes(1),
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["sub"] = $"ci:{world.Project:D}",
                ["jti"] = Guid.CreateVersion7().ToString("D"),
                ["token_use"] = "ci_producer",
                ["org_id"] = world.Org.ToString("D"),
                ["project_id"] = world.Project.ToString("D"),
                ["ingest_token_id"] = Guid.CreateVersion7().ToString("D"),
                ["perm"] = CaseWriteOnly,
            },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(TenancyApiFactory.Keys.SigningKey), SecurityAlgorithms.HmacSha256),
        });
        // Minting, revoking and exchanging write audit rows of their own, so the snapshot follows them.
        var before = await world.SnapshotAsync();
        var refused = await world.PushAsync(world.Client, CaseRegistrationWorld.WithBearer(expiredBearer), body);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("unauthenticated");

        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_DuplicateId_ReportsConflict_OthersProcessed()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;

        var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1,
            [
                ("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)),
                ("copy.spec.ts", CaseRegistrationWorld.Annotated(IdA)),
                ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB)),
            ]));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var cases = answer.Body.GetProperty("cases");
        cases.GetProperty("conflicts").GetInt32().ShouldBe(2);
        cases.GetProperty("registered").GetInt32().ShouldBe(1);
        var entries = cases.GetProperty("entries").EnumerateArray().ToList();
        entries.Count(entry => entry.GetProperty("code").GetString() == "duplicate_case_id").ShouldBe(2);
        entries.Where(entry => entry.GetProperty("result").GetString() == "registered")
            .Select(entry => entry.GetProperty("path").GetString()).ShouldBe(["b.spec.ts"]);
        (await world.CountAsync("test_case")).ShouldBe(1);
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select annotation_id::text from public.test_case where org_id = '{world.Org:D}'"))
            .ShouldBe(IdB);
    }

    [Fact]
    public async Task Push_AnnotationSidecarDisagree_ReportsConflict_OthersProcessed()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var sidecar = $"version: 1\ncases:\n  - file: a.spec.ts\n    evidgate.id: {IdB}\n    name: A\n";

        var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1,
            [
                ("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)),
                ("evidgate.cases.yaml", sidecar),
                ("b.spec.ts", CaseRegistrationWorld.Annotated(IdC)),
            ]));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var cases = answer.Body.GetProperty("cases");
        cases.GetProperty("conflicts").GetInt32().ShouldBe(1);
        cases.GetProperty("registered").GetInt32().ShouldBe(1);
        cases.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("code").GetString() is not null)
            .GetProperty("code").GetString().ShouldBe("id_source_conflict");
        (await world.CountAsync("test_case")).ShouldBe(1);
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select annotation_id::text from public.test_case where org_id = '{world.Org:D}'"))
            .ShouldBe(IdC);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Push_EmptyTree_Is422_EmptyTree_AndWritesNothing(bool nonEmptyProject)
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        if (nonEmptyProject)
        {
            (await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1, Files([IdA, IdB]))))
                .Status.ShouldBe(HttpStatusCode.OK);
        }

        await RefusedAsync(world, bearer,
            CaseRegistrationWorld.Body(Commit2, []), HttpStatusCode.UnprocessableEntity, "empty_tree");
    }

    [Fact]
    public async Task Push_MostCasesVanished_Is422_IncompleteTree_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var ids = CaseIds(20);
        (await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1, Files(ids)))).Status.ShouldBe(HttpStatusCode.OK);

        // Eleven of twenty vanish: more than half and at least the ten-missing floor.
        await RefusedAsync(world, bearer,
            CaseRegistrationWorld.Body(Commit2, Files(ids.Take(9))),
            HttpStatusCode.UnprocessableEntity, "incomplete_tree");
    }

    [Fact]
    public async Task Push_HalfMissing_AtTheFloorAndUnderIt_AreAccepted()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var ids = CaseIds(20);
        (await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1, Files(ids)))).Status.ShouldBe(HttpStatusCode.OK);
        var half = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit2, Files(ids.Take(10))));

        half.Status.ShouldBe(HttpStatusCode.OK, half.ErrorMessage);
        half.Body.GetProperty("cases").GetProperty("missing").GetInt32().ShouldBe(10);

        await using var small = await CaseRegistrationWorld.StartAsync(_fixture);
        using var smallBearer = (await small.BearerAsync(small.Project, Scopes)).Client;
        var three = CaseIds(3);
        (await small.PushAsync(smallBearer, null, CaseRegistrationWorld.Body(Commit1, Files(three)))).Status.ShouldBe(HttpStatusCode.OK);
        var underFloor = await small.PushAsync(smallBearer, null, CaseRegistrationWorld.Body(Commit2, Files(three.Take(1))));

        underFloor.Status.ShouldBe(HttpStatusCode.OK, underFloor.ErrorMessage);
        underFloor.Body.GetProperty("cases").GetProperty("missing").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Push_SuiteNamingForeignProjectOrForeignOrgCase_Is422_UnknownCase_LikeRandomUuid()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var main = (await world.BearerAsync(world.Project, Scopes)).Client;

        const string siblingId = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e70";
        using var siblingBearer = (await world.BearerAsync(world.Sibling, Scopes)).Client;
        (await world.PushAsync(siblingBearer, null, CaseRegistrationWorld.Body(Commit1, Files([siblingId])), world.Sibling))
            .Status.ShouldBe(HttpStatusCode.OK);

        var (otherUser, otherOrg, otherProject) = await world.NewTenantAsync();
        var (otherSecret, _) = await world.MintAsync(
            otherProject, Scopes, caller: TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg));
        var otherExchange = await IngestBearer.ExchangeAsync(world.Client, otherSecret);
        otherExchange.Status.ShouldBe(HttpStatusCode.OK, otherExchange.ErrorMessage);
        var foreignId = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e71";
        var seeded = await world.Client.SendRawAsync(
            HttpMethod.Post, $"/v1/projects/{otherProject:D}/case-registrations",
            CaseRegistrationWorld.WithBearer(otherExchange.Text("token")!),
            CaseRegistrationWorld.Body(Commit1, Files([foreignId])));
        seeded.Status.ShouldBe(HttpStatusCode.OK, seeded.ErrorMessage);

        async Task<ApiAnswer> SuiteRefusalAsync(string memberId)
        {
            var before = await world.SnapshotAsync();
            var answer = await world.PushAsync(main, null, CaseRegistrationWorld.Body(Commit1, Files([IdA]),
                CaseRegistrationWorld.Manifest(("smoke", "Smoke", [memberId]))));
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("cross_project_member");
            CaseRegistrationWorld.Details(answer).ShouldBe([("/suites/0/members/0", "unknown_case")]);
            (await world.SnapshotAsync()).ShouldBe(before);
            return answer;
        }

        var siblingRefusal = await SuiteRefusalAsync(siblingId);
        var foreignRefusal = await SuiteRefusalAsync(foreignId);
        var randomRefusal = await SuiteRefusalAsync(Guid.CreateVersion7().ToString("D"));
        CaseRegistrationWorld.Details(foreignRefusal).ShouldBe(CaseRegistrationWorld.Details(randomRefusal));
        CaseRegistrationWorld.Details(siblingRefusal).ShouldBe(CaseRegistrationWorld.Details(randomRefusal));
        foreignRefusal.ErrorMessage.ShouldBe(randomRefusal.ErrorMessage);
    }
}
