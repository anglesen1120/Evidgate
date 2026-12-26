using System.Net;
using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Fx = Tenancy.IntegrationTests.AuthoringExtractionFixtures;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The member upload routes refuse a caller who may not use them, and a refused call stores nothing: no artifact row
/// appears, the object is not at its final key, and a pending row stays pending with no completion audit.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadRefusalTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string[] CiScopes = ["artifact:write"];

    // One array: a second build stamps new zip entry times, which the signed checksum then refuses.
    private static readonly byte[] Docx = Fx.Docx("The checkout total is shown in the header.");

    [Fact]
    public async Task ForeignOrg_IsRefused_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var (otherUser, otherOrg, otherProject) = await world.OtherOrgAsync();
        var otherCaller = world.As(otherUser, otherOrg);
        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        var foreignArtifact = (await world.MintAsync(
            AuthoringInputUploadWorld.Document,
            AuthoringInputUploadWorld.DocxType,
            Docx,
            otherCaller,
            forProject: otherProject)).Id("artifact_id");
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx, otherCaller);
        ((int)mint.Status).ShouldBeOneOf(403, 404);

        var complete = await world.CompleteAsync(artifact, otherCaller);
        ((int)complete.Status).ShouldBeOneOf(403, 404);
        (await world.GetAsync(artifact, otherCaller)).Status.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await world.CompleteAsync(foreignArtifact)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.GetAsync(foreignArtifact)).Status.ShouldBe(HttpStatusCode.NotFound);

        (await world.RowsAsync()).ShouldBe(before, "a refused caller must leave no artifact row behind");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
    }

    [Fact]
    public async Task SiblingProject_RefusesSiblingScopedCaller_AndRefusesItsArtifactIdOnCompleteAndGet()
    {
        await using var world = await StartAsync();
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sibling"));
        var before = await world.RowsAsync();

        var siblingCaller = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: sibling,
            servicePermissions: ["artifact:write", "authoring:generate"]);
        var scopedMint = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx, siblingCaller);
        scopedMint.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.RowsAsync()).ShouldBe(before);

        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, Docx)).IsSuccessStatusCode().ShouldBeTrue();

        var wrongProjectComplete = await world.CompleteAsync(artifact, forProject: sibling);
        wrongProjectComplete.Status.ShouldBe(HttpStatusCode.NotFound, "the complete route must filter on the route's project");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();

        var wrongProjectGet = await world.GetAsync(artifact, forProject: sibling);
        wrongProjectGet.Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
    }

    [Fact]
    public async Task ViewerRole_IsRefusedOnMintAndComplete_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var viewer = await AddMemberAsync(fixture, world.Database, world.Org, "viewer");
        var viewerCaller = world.As(viewer);
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx, viewerCaller);
        mint.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.RowsAsync()).ShouldBe(before);

        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, Docx)).IsSuccessStatusCode().ShouldBeTrue();

        var complete = await world.CompleteAsync(artifact, viewerCaller);
        complete.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
    }

    [Fact]
    public async Task CiToken_IsRefusedOnMintAndComplete_AndStoresNothing()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store, ci: true);
        var token = await MintCiTokenAsync(world);
        var bearer = Bearer(token);
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx, bearer);
        mint.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.RowsAsync()).ShouldBe(before);

        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, Docx)).IsSuccessStatusCode().ShouldBeTrue();

        var complete = await world.CompleteAsync(artifact, bearer);
        complete.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
    }

    [Fact]
    public async Task OperatorWithoutASupportRead_IsRefused_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var host = TenancyApiFactory.WithPrincipal(
            fixture.AppConnectionString(world.Database),
            world.Org,
            world.Project,
            RequestPrincipal.Operator(),
            store.Configuration());
        using var operatorClient = host.CreateClient();
        var before = await world.RowsAsync();

        var mint = await operatorClient.SendAsync(
            HttpMethod.Post,
            world.InputsPath() + "/upload-url",
            _ => { },
            new
            {
                kind = AuthoringInputUploadWorld.Document,
                media_type = AuthoringInputUploadWorld.DocxType,
                bytes = Docx.LongLength,
                sha256 = AuthoringInputUploadWorld.Sha(Docx),
            },
            NewKey());
        mint.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.RowsAsync()).ShouldBe(before);

        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, Docx)).IsSuccessStatusCode().ShouldBeTrue();

        var complete = await operatorClient.SendAsync(
            HttpMethod.Post, $"{world.InputsPath()}/{artifact}/complete", _ => { }, null, NewKey());
        complete.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
        await host.DisposeAsync();
    }

    [Fact]
    public async Task CompleteAfterPresignedUrlExpired_IsRejected_AndNoObjectIsStored()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(
            fixture,
            store,
            extraConfiguration: new Dictionary<string, string?>
            {
                ["EVIDGATE:Object:PresignExpirySeconds"] = "1",
            });
        var body = Docx;
        var minted = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");

        await Task.Delay(TimeSpan.FromMilliseconds(1600), Token);

        var put = await AuthoringInputUploadWorld.PutAsync(minted, body);
        put.IsSuccessStatusCode().ShouldBeFalse("the store must refuse a PUT after the URL expired");

        var complete = await world.CompleteAsync(artifact);
        complete.Status.ShouldBe(HttpStatusCode.OK, complete.ErrorMessage);
        complete.Text("state").ShouldBe("rejected");
        complete.Text("failure_code").ShouldBe("object_missing");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("rejected");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
        (await store.ExistsAsync(world.StagingKey(artifact))).ShouldBeFalse();
    }

    /// <summary>Only the server writes a <c>patch</c>: a project row enabling it opens no member upload.</summary>
    [Fact]
    public async Task Patch_IsNotAnInputKind_EvenWithAnEnablingProjectRow()
    {
        await using var world = await StartAsync();
        await fixture.ExecuteAsync(
            world.Database,
            "insert into public.artifact_kind_policy "
            + "(id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled) "
            + $"values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', 'patch', 65536, "
            + "array['application/json'], 'normal', true)");
        var before = await world.RowsAsync();

        var mint = await world.MintAsync("patch", "application/json", "{}"u8.ToArray());

        mint.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, mint.ErrorMessage);
        mint.ErrorCode.ShouldBe("kind_unknown");
        (await world.RowsAsync()).ShouldBe(before);
    }

    private Task<AuthoringInputUploadWorld> StartAsync() => AuthoringInputUploadWorld.StartAsync(fixture, store);

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.TryAddWithoutValidation("Authorization", "Bearer " + token);

    private static async Task<string> MintCiTokenAsync(AuthoringInputUploadWorld world)
    {
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/ingest-tokens",
            world.Founder,
            new { name = "input-gate", scopes = CiScopes });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        var exchanged = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = created.Text("secret") });
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);
        return exchanged.Text("token")!;
    }
}
