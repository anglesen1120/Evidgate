using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Boundary coverage for manual result files through the real host, store and PostgreSQL: file-id caps and
/// foreign owners, append permission and expiry, and download gating while a clean attached file still downloads.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesBoundaryTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task Attach_TenReadyFiles_Is201_AndElevenIsOutOfRange()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var runCaseId = runCases[0];
        var files = new List<Guid>();
        for (var index = 0; index < 10; index++)
        {
            files.Add(await SeedManualFileAsync(world, runId, runCaseId, $"ten-{index.ToString(CultureInfo.InvariantCulture)}.png"));
        }

        var ten = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, files.ToArray());
        ten.Status.ShouldBe(HttpStatusCode.Created, ten.ErrorMessage);
        ten.Body.TryGetProperty("files", out var listed).ShouldBeTrue();
        listed.EnumerateArray().Select(f => f.GetProperty("artifact_id").GetGuid()).ToHashSet().SetEquals(files).ShouldBeTrue();
        (await ResultCountAsync(world, runId)).ShouldBe(1);
        (await LinkCountAsync(world, runId)).ShouldBe(10);

        var eleven = files.Append(Guid.CreateVersion7()).ToArray();
        var tooMany = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, eleven);
        AssertInvalid(tooMany, "/artifact_ids", "out_of_range");
        (await ResultCountAsync(world, runId)).ShouldBe(1, "eleven ids write no second result");
        (await LinkCountAsync(world, runId)).ShouldBe(10, "eleven ids write no links");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"ten={(int)ten.Status} eleven={(int)tooMany.Status} links=10"));
    }

    [Fact]
    public async Task Attach_AuthoringInputOrProducerArtifact_Is422_NoResultNoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var runCaseId = runCases[0];
        var input = await SeedAuthoringInputAsync(world);
        var producerRun = await RunRowSeeder.SeedRunAsync(fixture, world.Database, world.Org, projectId: world.Project);
        var producer = await SeedProducerArtifactAsync(world, producerRun);

        foreach (var (cause, artifact) in new[] { ("authoring input", input), ("producer run artifact", producer) })
        {
            var refused = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [artifact]);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{cause}: {refused.ErrorMessage}");
            refused.ErrorCode.ShouldBe("request_invalid", cause);
            refused.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
                detail.GetProperty("path").GetString() == "/artifact_ids"
                && detail.GetProperty("reason").GetString() == "artifact_unavailable", cause);
            (await ResultCountAsync(world, runId)).ShouldBe(0, $"{cause} writes no result");
            (await LinkCountAsync(world, runId)).ShouldBe(0, $"{cause} writes no link");
        }

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"input={input} producer={producer} run={runId} results=0 links=0"));
    }

    [Fact]
    public async Task Attach_ExpiredPendingDeleteOrDeletedArtifact_Is422_NoResultNoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var runCaseId = runCases[0];
        var (artifact, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCaseId);
        await world.ExecuteAsync($"""
            update public.artifact
               set state = 'pending_delete', expires_at = now() - interval '1 day', failure_code = 'upload_expired'
             where id = '{artifact:D}';
            """);

        var pendingDelete = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [artifact]);
        AssertUnavailable(pendingDelete, "expired pending_delete");
        (await ResultCountAsync(world, runId)).ShouldBe(0);
        (await LinkCountAsync(world, runId)).ShouldBe(0);

        await world.ExecuteAsync($"update public.artifact set state = 'deleted' where id = '{artifact:D}'");
        var deleted = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [artifact]);
        AssertUnavailable(deleted, "deleted");
        (await ResultCountAsync(world, runId)).ShouldBe(0);
        (await LinkCountAsync(world, runId)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"pending_delete={(int)pendingDelete.Status} deleted={(int)deleted.Status} results=0 links=0"));
    }

    [Fact]
    public async Task Attach_MemberWithoutManualRunWrite_Is403_ThenAdminAttaches()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var runCaseId = runCases[0];
        var (artifact, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCaseId);
        var viewer = await world.AddMemberAsync("viewer");

        var denied = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualResultFilesApi.ResultsPath(runId),
            world.As(viewer),
            new { run_case_id = runCaseId, status = "passed", artifact_ids = new[] { artifact } },
            NewKey());
        denied.Status.ShouldBe(HttpStatusCode.Forbidden, denied.ErrorMessage);
        (await ResultCountAsync(world, runId)).ShouldBe(0);
        (await LinkCountAsync(world, runId)).ShouldBe(0);

        var allowed = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [artifact]);
        allowed.Status.ShouldBe(HttpStatusCode.Created, allowed.ErrorMessage);
        (await ResultCountAsync(world, runId)).ShouldBe(1);
        (await LinkCountAsync(world, runId)).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"viewer={(int)denied.Status} admin={(int)allowed.Status} links=1"));
    }

    [Fact]
    public async Task Append_EmptyArtifactList_Is201_WithNoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);

        var appended = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], []);

        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        (await ResultCountAsync(world, runId)).ShouldBe(1);
        (await LinkCountAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task PendingFlaggedRejectedExpiredAndForeignFiles_GiveNoLink_CleanAttachedFileDownloads()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var runCaseId = runCases[0];
        var (artifact, completed) = await ManualResultFilesApi.UploadAsync(world, runId, runCaseId, fileName: "evidence.png");
        completed.Text("state").ShouldBe("ready");

        // A ready file whose scan has not answered may be linked; no answer exposes a link, key or URL.
        var appended = await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [artifact]);
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        appended.Body.GetRawText().ShouldNotContain("object_key");
        appended.Body.GetRawText().ShouldNotContain("\"link\"");
        appended.Body.GetRawText().ShouldNotContain("download_url");
        appended.Body.GetRawText().ShouldNotContain("upload_url");
        await AssertDeniedDownloadAsync(world, artifact);

        // Once the scan answers clean on a normal file, the attached file downloads.
        await SetArtifactAsync(world, artifact, "scan_state = 'clean'");
        var clean = await world.Client.SendAsync(HttpMethod.Get, DownloadUrlPath(artifact), world.As(world.Admin), null, NewKey());
        clean.Status.ShouldBe(HttpStatusCode.OK, clean.ErrorMessage);
        clean.Text("download_url").ShouldNotBeNullOrWhiteSpace();

        // An expired retention state and a deleted one both refuse, the same as the pending-delete sweep.
        await SetArtifactAsync(world, artifact, "state = 'pending_delete', expires_at = now() - interval '1 day'");
        await AssertDeniedDownloadAsync(world, artifact);
        await SetArtifactAsync(world, artifact, "state = 'deleted'");
        await AssertDeniedDownloadAsync(world, artifact);

        // A flagged file raises its sensitivity and refuses the download; it is a separate row because a decided scan keeps its verdict.
        var (flagged, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCaseId, fileName: "flagged.png");
        (await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [flagged], status: "failed")).Status
            .ShouldBe(HttpStatusCode.Created);
        await SetArtifactAsync(world, flagged, "scan_state = 'flagged', sensitivity = 'sensitive'");
        await AssertDeniedDownloadAsync(world, flagged);

        // A rejected upload cannot be attached and downloads no bytes.
        var rejected = await ManualResultFilesApi.RejectedAsync(world, store, runId, runCaseId);
        AssertUnavailable(await ManualResultFilesApi.AppendAsync(world, runId, runCaseId, [rejected]), "rejected upload");
        await AssertDeniedDownloadAsync(world, rejected);
        (await ResultCountAsync(world, runId)).ShouldBe(2, "only the two accepted appends wrote results");

        // A ready clean file of another tenant is not resolved at all.
        var foreign = await SeedForeignFileAsync(world);
        var foreignAnswer = await world.Client.SendAsync(HttpMethod.Get, DownloadUrlPath(foreign), world.As(world.Admin), null, NewKey());
        foreignAnswer.Status.ShouldBe(HttpStatusCode.NotFound, foreignAnswer.ErrorMessage);
        foreignAnswer.Body.TryGetProperty("download_url", out _).ShouldBeFalse();
        foreignAnswer.Body.GetRawText().ShouldNotContain("download_url");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"artifact={artifact} clean=200 foreign={(int)foreignAnswer.Status} results=2"));
    }

    private static string DownloadUrlPath(Guid artifactId) => $"/v1/artifacts/{artifactId:D}/download-url";

    private static async Task AssertDeniedDownloadAsync(ManualRunWorld world, Guid artifactId)
    {
        var answer = await world.Client.SendAsync(HttpMethod.Get, DownloadUrlPath(artifactId), world.As(world.Admin), null, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("artifact_state_conflict");
        answer.Body.TryGetProperty("download_url", out _).ShouldBeFalse();
        answer.Body.GetRawText().ShouldNotContain("download_url");
        answer.Body.GetRawText().ShouldNotContain("object_key");
    }

    private static Task SetArtifactAsync(ManualRunWorld world, Guid artifactId, string assignments) =>
        world.ExecuteAsync($"update public.artifact set {assignments} where id = '{artifactId:D}'");

    private static async Task<Guid> SeedManualFileAsync(ManualRunWorld world, Guid runId, Guid runCaseId, string fileName)
    {
        var artifact = Guid.CreateVersion7();
        var body = AuthoringInputUploadWorld.Png();
        var sha = AuthoringInputUploadWorld.Sha(body);
        var key = ManualEvidenceUploadWorld.InputKey(world.Org, world.Project, artifact);
        await world.ExecuteAsync($"""
            insert into public.artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type,
               checksum, sensitivity, scan_state, state, bytes, file_name)
            values ('{artifact:D}', '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCaseId:D}', 'screenshot',
                    '{key}', 'image/png', '{sha}', 'normal', 'pending', 'ready', {body.LongLength}, '{fileName}');
            """);
        return artifact;
    }

    private static async Task<Guid> SeedAuthoringInputAsync(ManualRunWorld world)
    {
        var artifact = Guid.CreateVersion7();
        var key = $"org/{world.Org:D}/project/{world.Project:D}/input/{artifact:D}";
        await world.ExecuteAsync($"""
            insert into public.artifact
              (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity, scan_state, state, bytes)
            values ('{artifact:D}', '{world.Org:D}', '{world.Project:D}', 'requirement_document', '{key}',
                    'application/pdf', 'sha256:{new string('d', 64)}', 'normal', 'pending', 'ready', 128);
            """);
        return artifact;
    }

    private static async Task<Guid> SeedProducerArtifactAsync(ManualRunWorld world, Guid runId)
    {
        var artifact = Guid.CreateVersion7();
        var executionKey = new string('a', 64);
        var key = $"org/{world.Org:D}/project/{world.Project:D}/run/{runId:D}/attempt/{executionKey}/1/{artifact:D}";
        await world.ExecuteAsync($"""
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type,
               checksum, sensitivity, scan_state, state, bytes)
            values ('{artifact:D}', '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{executionKey}', 1, 'trace',
                    '{key}', 'application/zip', 'sha256:{new string('e', 64)}', 'normal', 'pending', 'ready', 256);
            """);
        return artifact;
    }

    private static async Task<Guid> SeedForeignFileAsync(ManualRunWorld world)
    {
        var (foreignRun, foreignRunCase) = await world.SeedRunAsync(world.ForeignOrg, world.ForeignProject, world.ForeignCase);
        var artifact = Guid.CreateVersion7();
        var body = AuthoringInputUploadWorld.Png();
        var sha = AuthoringInputUploadWorld.Sha(body);
        var key = ManualEvidenceUploadWorld.InputKey(world.ForeignOrg, world.ForeignProject, artifact);
        await world.ExecuteAsync($"""
            insert into public.artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type,
               checksum, sensitivity, scan_state, state, bytes, file_name)
            values ('{artifact:D}', '{world.ForeignOrg:D}', '{world.ForeignProject:D}', '{foreignRun:D}',
                    '{foreignRunCase:D}', 'screenshot', '{key}', 'image/png', '{sha}', 'normal', 'clean', 'ready',
                    {body.LongLength}, 'foreign-evidence.png');
            """);
        return artifact;
    }

    private static void AssertUnavailable(ApiAnswer answer, string cause)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{cause}: {answer.ErrorMessage}");
        answer.ErrorCode.ShouldBe("request_invalid", cause);
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/artifact_ids"
            && detail.GetProperty("reason").GetString() == "artifact_unavailable", cause);
    }

    private static void AssertInvalid(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path
            && detail.GetProperty("reason").GetString() == reason);
    }

    private static Task<long> ResultCountAsync(ManualRunWorld world, Guid runId) =>
        world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_id = '{runId:D}'");

    private static Task<long> LinkCountAsync(ManualRunWorld world, Guid runId) =>
        world.ScalarAsync<long>($"select count(*) from public.manual_result_artifact where manual_run_id = '{runId:D}'");
}
