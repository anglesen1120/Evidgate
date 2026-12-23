using System.Net;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Fx = Tenancy.IntegrationTests.AuthoringExtractionFixtures;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The run-less requirement input keeps its own gates on the generic artifact routes and the producer upload route:
/// only the member upload routes mint it, a reader without <c>artifact:read_sensitive</c> gets no download URL, a
/// member without <c>authoring:read</c> cannot read the metadata, and the stored file name is cleaned.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadAccessTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    [Theory]
    [InlineData("requirement_document", AuthoringInputUploadWorld.DocxType)]
    [InlineData("requirement_image", AuthoringInputUploadWorld.PngType)]
    public async Task ProducerUploadUrl_RefusesRequirementKinds(string kind, string mediaType)
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var host = TenancyApiFactory.WithPrincipal(
            fixture.AppConnectionString(world.Database),
            world.Org,
            world.Project,
            RequestPrincipal.Service(projectScope: null, [Permissions.Artifact.Write], credentialId: "input-gate"),
            store.Configuration());
        using var client = host.CreateClient();
        var before = await world.RowsAsync();

        var answer = await client.SendAsync(
            HttpMethod.Post,
            "/v1/artifacts/upload-url",
            _ => { },
            new
            {
                run_id = Guid.CreateVersion7(),
                producer_id = Guid.CreateVersion7(),
                execution_key = new string('a', 64),
                attempt_no = 1,
                kind,
                media_type = mediaType,
                bytes = 10,
                sha256 = "sha256:" + new string('a', 64),
            },
            NewKey());

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("kind_unknown");
        (await world.RowsAsync()).ShouldBe(before);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task AnotherGeneratingMember_CannotCompleteSomeoneElsesUpload_OwnerCan()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var body = Fx.Docx("The checkout total is shown in the header.");
        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        var other = await AddMemberAsync(fixture, world.Database, world.Org, "qa_engineer");

        var refused = await world.CompleteAsync(artifact, world.As(other));

        refused.Status.ShouldBe(HttpStatusCode.NotFound, "another member's upload is invisible to a generating member");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse();
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);

        var owner = await world.CompleteAsync(artifact);

        owner.Status.ShouldBe(HttpStatusCode.OK, owner.ErrorMessage);
        owner.Text("state").ShouldBe("ready");
    }

    [Fact]
    public async Task ViewerWithoutReadSensitive_CannotGetDownloadUrlForRunLessInput()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var (artifact, _) = await world.UploadAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType,
            Fx.Docx("The checkout total is shown in the header."));
        var viewer = await AddMemberAsync(fixture, world.Database, world.Org, "viewer");

        var download = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/artifacts/{artifact}/download-url", world.As(viewer));

        download.Status.ShouldBe(HttpStatusCode.Forbidden);
        download.ErrorCode.ShouldBe("sensitivity_forbidden");

        var founder = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/artifacts/{artifact}/download-url", world.Founder);
        founder.Status.ShouldBe(HttpStatusCode.OK, founder.ErrorMessage);
    }

    [Fact]
    public async Task MemberWithoutAuthoringRead_CannotReadRunLessInputMetadata()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var (artifact, _) = await world.UploadAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType,
            Fx.Docx("The checkout total is shown in the header."));
        var reader = await SeedArtifactReadOnlyMemberAsync(world);

        var answer = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/artifacts/{artifact}", world.As(reader));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("forbidden");

        var founder = await world.Client.SendAsync(HttpMethod.Get, $"/v1/artifacts/{artifact}", world.Founder);
        founder.Status.ShouldBe(HttpStatusCode.OK, founder.ErrorMessage);
    }

    [Fact]
    public async Task FileNameWithPathAndBidiCharacters_IsStoredCleaned()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var body = Fx.Docx("The checkout total is shown in the header.");
        var raw = "C:\\Users\\ana\\docs/../spec\u202Egnp.docx";

        var (artifact, _) = await world.UploadWithNameAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body, raw);

        (await world.ColumnAsync(artifact, "file_name")).ShouldBe("specgnp.docx");
        var view = await world.GetAsync(artifact);
        view.Status.ShouldBe(HttpStatusCode.OK, view.ErrorMessage);
        view.Text("file_name").ShouldBe("specgnp.docx");
    }

    /// <summary>A member of the org holding a custom role whose only permission is <c>artifact:read</c>.</summary>
    private async Task<Guid> SeedArtifactReadOnlyMemberAsync(AuthoringInputUploadWorld world)
    {
        var user = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        var email = $"artifact-reader-{user:N}@example.test";
        await fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public."user" (id, email) values ('{user}', '{email}');
             insert into public.membership (id, org_id, user_id, invited_email, status)
             values (gen_random_uuid(), '{world.Org}', '{user}', '{email}', 'active');
             insert into public.role (id, org_id, code, name, is_builtin, kind)
             values ('{role}', '{world.Org}', 'artifact_reader_{role:N}', 'Artifact reader', false, 'member');
             insert into public.role_permission (id, org_id, role_id, permission_code)
             values (gen_random_uuid(), '{world.Org}', '{role}', 'artifact:read');
             insert into public.membership_role (id, org_id, membership_id, role_id)
             select gen_random_uuid(), '{world.Org}', m.id, '{role}'
               from public.membership m
              where m.org_id = '{world.Org}' and m.user_id = '{user}';
             """);
        (await fixture.ScalarAsync<int>(
                world.Database,
                $"select count(*)::int from public.membership_role where org_id = '{world.Org}' and role_id = '{role}'"))
            .ShouldBe(1);
        return user;
    }
}
