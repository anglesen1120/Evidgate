using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The refusals of the manual result file routes: a member without <c>manual_run:write</c>, a closed run (409
/// <c>manual_run_closed</c>), a run case of another run or project, a sibling-project run case passed to the wrong
/// run, and another organization's run case. Nothing is written on any refusal.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualEvidenceUploadRefusalTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    /// <summary>Only the server writes a <c>patch</c>: a project row enabling it opens no manual-run upload.</summary>
    [Fact]
    public async Task Patch_IsNotAManualKind_EvenWithAnEnablingProjectRow()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        await world.ExecuteAsync(
            "insert into public.artifact_kind_policy "
            + "(id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled) "
            + $"values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', 'patch', 65536, "
            + "array['application/json'], 'normal', true)");

        var mint = await world.MintAsync(world.RunId, world.RunCaseId, "patch", "application/json", "{}"u8.ToArray());

        mint.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, mint.ErrorMessage);
        mint.ErrorCode.ShouldBe("kind_unknown");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}' and kind = 'patch'")).ShouldBe(0);
    }

    [Fact]
    public async Task MemberWithoutManualRunWrite_CannotMintOrComplete()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var (artifact, _) = await world.UploadAsync(body);
        var viewer = await world.AddMemberAsync("viewer");
        var before = await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}'");

        var mint = await world.MintAsync(
            world.RunId,
            world.RunCaseId,
            ManualEvidenceUploadWorld.Screenshot,
            ManualEvidenceUploadWorld.PngType,
            body,
            world.As(viewer));
        mint.Status.ShouldBe(HttpStatusCode.Forbidden);
        mint.ErrorCode.ShouldBe("forbidden");

        var complete = await world.CompleteAsync(world.RunId, world.RunCaseId, artifact, world.As(viewer));
        complete.Status.ShouldBe(HttpStatusCode.Forbidden);
        complete.ErrorCode.ShouldBe("forbidden");

        (await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}'")).ShouldBe(before);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("ready");
    }

    [Fact]
    public async Task ClosedRun_RefusesMintAndComplete_WithManualRunClosed()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var minted = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        var closed = await world.CloseRunAsync(world.RunId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);

        var mint = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        mint.Status.ShouldBe(HttpStatusCode.Conflict);
        mint.ErrorCode.ShouldBe("manual_run_closed");

        var complete = await world.CompleteAsync(world.RunId, world.RunCaseId, artifact);
        complete.Status.ShouldBe(HttpStatusCode.Conflict);
        complete.ErrorCode.ShouldBe("manual_run_closed");

        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await world.AuditAsync("artifact.mint", artifact)).ShouldBe(1);
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}' and manual_run_id = '{world.RunId:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task SiblingOrOtherOrgRunCase_IsNotFound()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();

        // A sibling project's run case addressed under this project's run.
        var siblingCase = await world.MintAsync(
            world.RunId, world.SiblingRunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        siblingCase.Status.ShouldBe(HttpStatusCode.NotFound);
        siblingCase.ErrorCode.ShouldBe("not_found");

        // An unknown case of this run.
        var unknownCase = await world.MintAsync(
            world.RunId, Guid.CreateVersion7(), ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        unknownCase.Status.ShouldBe(HttpStatusCode.NotFound);
        unknownCase.ErrorCode.ShouldBe("not_found");

        // Another organization's run and case.
        var foreign = await world.MintAsync(
            world.ForeignRunId, world.ForeignRunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe("not_found");

        (await world.ScalarAsync<long>(
            $"select count(*) from public.artifact where org_id = '{world.Org:D}'")).ShouldBe(0);

        // A real file of this run case named under a sibling-project path is the artifact 404.
        var minted = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        var wrongCase = await world.CompleteAsync(world.RunId, world.SiblingRunCaseId, artifact);
        wrongCase.Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
    }
}
