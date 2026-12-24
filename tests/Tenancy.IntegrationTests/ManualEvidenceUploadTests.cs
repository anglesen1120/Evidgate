using System.Net;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The manual result file chain over HTTP: upload-url, the presigned PUT and complete produce a ready file owned by
/// the run case and the member, the member-only and kind rules hold, and the authoring-input routes stay unable to
/// touch a manual file while their own upload is unchanged.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualEvidenceUploadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task MemberUploadsScreenshot_ThroughMintPutComplete_GivesReadyFileOfTheRunCase()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();

        var (artifact, completed) = await world.UploadAsync(body);

        completed.Text("state").ShouldBe("ready");
        completed.Text("scan_state").ShouldBe("pending");
        completed.Body.GetProperty("bytes").GetInt64().ShouldBe(body.LongLength);
        (await world.ColumnAsync(artifact, "project_id")).ShouldBe(world.Project.ToString("D"));
        (await world.ColumnAsync(artifact, "manual_run_id")).ShouldBe(world.RunId.ToString("D"));
        (await world.ColumnAsync(artifact, "manual_run_case_id")).ShouldBe(world.RunCaseId.ToString("D"));
        (await world.ColumnAsync(artifact, "run_id")).ShouldBeNull();
        (await world.ColumnAsync(artifact, "execution_key")).ShouldBeNull();
        (await world.ColumnAsync(artifact, "attempt_no")).ShouldBeNull();
        (await world.ColumnAsync(artifact, "kind")).ShouldBe("screenshot");
        (await world.ColumnAsync(artifact, "owner_credential_id")).ShouldBe($"user:{world.Admin:D}");
        (await world.ColumnAsync(artifact, "file_name")).ShouldBe("capture.png");
        (await world.ColumnAsync(artifact, "object_key")).ShouldBe(ManualEvidenceUploadWorld.InputKey(world.Org, world.Project, artifact));
        (await world.AuditAsync("artifact.mint", artifact)).ShouldBe(1);
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(1);
        (await world.Store.ExistsAsync(ArtifactKey(world, artifact))).ShouldBeTrue("the promoted final object exists");
    }

    [Fact]
    public async Task NonManualKind_IsRefusedByMint()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();

        foreach (var kind in new[] { "requirement_document", "raw_report", "dom_snapshot", "not_a_kind" })
        {
            var refused = await world.MintAsync(world.RunId, world.RunCaseId, kind, ManualEvidenceUploadWorld.PngType, body);

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, kind);
            refused.ErrorCode.ShouldBe("kind_unknown", kind);
        }

        (await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task CiAndApiTokenPrincipals_AreRefusedByMintAndComplete()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var (artifact, _) = await world.UploadAsync(body);

        var service = hosts.WithPrincipalConfigured(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.Service(world.Project, [Permissions.ManualRun.Write], credentialId: "ci-runner"),
            world.Store.Configuration());
        using var serviceClient = service.CreateClient();
        var serviceMint = await serviceClient.SendAsync(
            HttpMethod.Post,
            ManualEvidenceUploadWorld.MintPath(world.RunId, world.RunCaseId),
            _ => { },
            new { kind = "screenshot", media_type = "image/png", bytes = body.LongLength, sha256 = AuthoringInputUploadWorld.Sha(body) },
            NewKey());
        serviceMint.Status.ShouldBe(HttpStatusCode.Forbidden);
        var serviceComplete = await serviceClient.SendAsync(
            HttpMethod.Post,
            ManualEvidenceUploadWorld.CompletePath(world.RunId, world.RunCaseId, artifact),
            _ => { },
            idempotencyKey: NewKey());
        serviceComplete.Status.ShouldBe(HttpStatusCode.Forbidden);

        var token = hosts.WithPrincipalConfigured(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.ApiToken(Guid.CreateVersion7(), world.Project, [Permissions.ManualRun.Write]),
            world.Store.Configuration());
        using var tokenClient = token.CreateClient();
        var tokenMint = await tokenClient.SendAsync(
            HttpMethod.Post,
            ManualEvidenceUploadWorld.MintPath(world.RunId, world.RunCaseId),
            _ => { },
            new { kind = "screenshot", media_type = "image/png", bytes = body.LongLength, sha256 = AuthoringInputUploadWorld.Sha(body) },
            NewKey());
        tokenMint.Status.ShouldBe(HttpStatusCode.Forbidden);

        await service.DisposeAsync();
        await token.DisposeAsync();
    }

    [Fact]
    public async Task AnotherMember_CannotCompleteSomeoneElsesManualFile_OwnerCan()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var minted = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        var other = await world.AddMemberAsync("qa_engineer");

        var refused = await world.CompleteAsync(world.RunId, world.RunCaseId, artifact, world.As(other));

        refused.Status.ShouldBe(HttpStatusCode.NotFound);
        refused.ErrorCode.ShouldBe("artifact_not_found");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
        (await world.Store.ExistsAsync(ManualEvidenceUploadWorld.InputKey(world.Org, world.Project, artifact))).ShouldBeFalse();

        var owner = await world.CompleteAsync(world.RunId, world.RunCaseId, artifact);

        owner.Status.ShouldBe(HttpStatusCode.OK, owner.ErrorMessage);
        owner.Text("state").ShouldBe("ready");
    }

    [Fact]
    public async Task ManualFile_CannotBeCompletedThroughAuthoringInputOrProducerRoute()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var minted = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();

        var inputRoute = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/inputs/{artifact:D}/complete",
            world.Founder,
            idempotencyKey: NewKey());
        inputRoute.Status.ShouldBe(HttpStatusCode.NotFound);
        inputRoute.ErrorCode.ShouldBe("artifact_not_found");

        var producer = hosts.WithPrincipalConfigured(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.Service(world.Project, [Permissions.Artifact.Write], credentialId: "producer-1"),
            world.Store.Configuration());
        using var producerClient = producer.CreateClient();
        var producerRoute = await producerClient.SendAsync(
            HttpMethod.Post,
            $"/v1/artifacts/{artifact:D}/complete",
            _ => { },
            idempotencyKey: NewKey());
        producerRoute.Status.ShouldBe(HttpStatusCode.NotFound);
        producerRoute.ErrorCode.ShouldBe("artifact_not_found");
        await producer.DisposeAsync();

        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);

        // And an authoring input cannot be completed through the manual evidence route.
        var document = AuthoringExtractionFixtures.Docx("The checkout total is shown in the header.");
        var input = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/inputs/upload-url",
            world.Founder,
            new
            {
                kind = AuthoringInputUploadWorld.Document,
                media_type = ManualEvidenceUploadWorld.DocxType,
                bytes = document.LongLength,
                sha256 = AuthoringInputUploadWorld.Sha(document),
            },
            NewKey());
        ((int)input.Status).ShouldBeInRange(200, 299, input.ErrorMessage);
        var inputArtifact = input.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(input, document)).IsSuccessStatusCode().ShouldBeTrue();
        var viaManual = await world.CompleteAsync(world.RunId, world.RunCaseId, inputArtifact);
        viaManual.Status.ShouldBe(HttpStatusCode.NotFound);
        viaManual.ErrorCode.ShouldBe("artifact_not_found");
        (await world.ColumnAsync(inputArtifact, "state")).ShouldBe("pending_upload");
    }

    [Fact]
    public async Task AuthoringInputUploadAndCompletion_RemainUnchanged()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        await using var authoring = await AuthoringInputUploadWorld.StartAsync(fixture, world.Store);
        var body = AuthoringExtractionFixtures.Docx("The checkout total is shown in the header.");

        var minted = await authoring.MintAsync(
            AuthoringInputUploadWorld.Document, ManualEvidenceUploadWorld.DocxType, body, fileName: "spec.docx");
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        var completed = await authoring.CompleteAsync(artifact);

        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("ready");
        (await authoring.ColumnAsync(artifact, "manual_run_id")).ShouldBeNull();
        (await authoring.ColumnAsync(artifact, "manual_run_case_id")).ShouldBeNull();
        (await authoring.ColumnAsync(artifact, "run_id")).ShouldBeNull();
        (await authoring.ColumnAsync(artifact, "file_name")).ShouldBe("spec.docx");
    }

    private static string ArtifactKey(ManualEvidenceUploadWorld world, Guid artifact) =>
        ManualEvidenceUploadWorld.InputKey(world.Org, world.Project, artifact);
}
