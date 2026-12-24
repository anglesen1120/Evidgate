using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.ManualRuns;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Attaching uploaded manual files to a result (<c>POST /v1/manual-runs/{r}/results</c> with <c>artifact_ids</c>)
/// through the real host, the real store and a real PostgreSQL: a ready file still pending scan attaches, both the
/// append answer and the run detail list its metadata and never a link, a correction lists only its own files, and
/// the close freezes ids and digests and nothing that expiry can change.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    private static readonly string[] FileMembers = ["artifact_id", "bytes", "file_name", "kind", "scan_state", "state"];

    [Fact]
    public async Task Attach_ReadyPendingScanFile_AppendAndDetailListMetadata_NoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (artifact, completed) = await ManualResultFilesApi.UploadAsync(
            world, runId, runCases[0], fileName: "checkout-step.png");
        completed.Text("state").ShouldBe("ready");
        completed.Text("scan_state").ShouldBe("pending", "the scan has not answered yet and the file still attaches");

        var appended = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [artifact]);
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        appended.Body.TryGetProperty("files", out var appendFiles).ShouldBeTrue("the append answer names files");
        AssertFile(appendFiles, artifact, expectedBytes: AuthoringInputUploadWorld.Png().LongLength, "checkout-step.png");

        var detail = await world.GetRunAsync(runId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        var cases = detail.Body.GetProperty("cases");
        var listed = cases[0].GetProperty("latest_result").GetProperty("files");
        AssertFile(listed, artifact, expectedBytes: AuthoringInputUploadWorld.Png().LongLength, "checkout-step.png");
        cases[1].GetProperty("latest_result").ValueKind.ShouldBe(JsonValueKind.Null);

        var body = appended.Body.GetRawText() + detail.Body.GetRawText();
        body.ShouldNotContain("object_key");
        body.ShouldNotContain("upload_url");
        body.ShouldNotContain("\"link\"");

        var links = await world.ScalarAsync<long>(
            $"select count(*) from public.manual_result_artifact where org_id = '{world.Org:D}' and artifact_id = '{artifact:D}'");
        links.ShouldBe(1);
        var resultId = appended.Body.GetProperty("result_id").GetGuid();
        (await world.ScalarAsync<string>(
            $"select result_id::text || ':' || manual_run_case_id::text || ':' || sha256 from public.manual_result_artifact where artifact_id = '{artifact:D}'"))
            .ShouldBe($"{resultId:D}:{runCases[0]:D}:{AuthoringInputUploadWorld.Sha(AuthoringInputUploadWorld.Png())}");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"attached={artifact} run={runId} links=1 scan=pending"));
    }

    [Fact]
    public async Task Attach_Correction_ListsOwnFilesOnly_AndEarlierFileStaysLinked()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var (first, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0], fileName: "first.png");
        var (second, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0], fileName: "second.png");

        (await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [first])).Status.ShouldBe(HttpStatusCode.Created);
        var correction = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [second], status: "failed");
        correction.Status.ShouldBe(HttpStatusCode.Created, correction.ErrorMessage);

        var detail = await world.GetRunAsync(runId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        var files = detail.Body.GetProperty("cases")[0].GetProperty("latest_result").GetProperty("files");
        files.GetArrayLength().ShouldBe(1, "a reader sees the latest result's files");
        files[0].GetProperty("artifact_id").GetGuid().ShouldBe(second);

        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_result_artifact where manual_run_id = '{runId:D}'")).ShouldBe(2);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"first={first} second={second} detail-files=1 links=2"));
    }

    [Fact]
    public async Task Close_FreezesFileIdsAndDigests_Version2_AndExpiryLeavesItUnchanged()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (fileA, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0], fileName: "a.png");
        var (fileB, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0], fileName: "b.png");
        var appended = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [fileA, fileB]);
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);

        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var hash = closed.Body.GetProperty("content_hash").GetString()!;

        (await world.ScalarAsync<int>(
            $"select canonical_version::int from public.manual_evidence_revision where id = '{revisionId:D}'"))
            .ShouldBe(2, "a version-2 revision names the result files");
        var stored = await world.ScalarAsync<string>(
            $"select results::text from public.manual_evidence_revision where id = '{revisionId:D}'");
        using var doc = JsonDocument.Parse(stored);
        var row = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("result_id").ValueKind != JsonValueKind.Null);
        var files = row.GetProperty("files");
        files.GetArrayLength().ShouldBe(2);
        var artifactIds = files.EnumerateArray().Select(f => f.GetProperty("artifact_id").GetGuid()).ToArray();
        artifactIds.ShouldBe(artifactIds.Order().ToArray(), "files freeze in artifact id order");
        foreach (var entry in files.EnumerateArray())
        {
            entry.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray()
                .ShouldBe(["artifact_id", "sha256"], "only the id and digest freeze, never state");
            entry.GetProperty("sha256").GetString()!.ShouldStartWith("sha256:");
        }

        var rows = StoredRows(stored);
        rows.ShouldContain(r => r.Files!.Count == 2);
        ManualEvidenceSnapshot.ContentHash(runId, null, null, rows).ShouldBe(hash, "the frozen hash covers both files");
        ManualEvidenceSnapshot.ContentHash(
                runId, null, null,
                rows.Select(r => r.Files is not { Count: 2 }
                    ? r
                    : r with { Files = [new(r.Files[0].ArtifactId, "sha256:" + new string('f', 64)), r.Files[1]] }).ToList())
            .ShouldNotBe(hash, "a different digest gives a different frozen hash");

        var digestBefore = await world.ScalarAsync<string>($"select checksum from public.artifact where id = '{fileA:D}'");
        await world.ExecuteAsync(
            $"update public.artifact set state = 'pending_delete', expires_at = now() - interval '1 day' where id in ('{fileA:D}', '{fileB:D}')");
        await world.ExecuteAsync($"update public.artifact set state = 'deleted' where id in ('{fileA:D}', '{fileB:D}')");
        (await world.ScalarAsync<string>($"select checksum from public.artifact where id = '{fileA:D}'")).ShouldBe(digestBefore);
        (await world.ScalarAsync<string>(
            $"select content_hash from public.manual_evidence_revision where id = '{revisionId:D}'")).ShouldBe(hash);
        var replayed = await world.CloseRunAsync(runId);
        replayed.Status.ShouldBe(HttpStatusCode.OK, replayed.ErrorMessage);
        replayed.Body.GetProperty("content_hash").GetString().ShouldBe(hash, "an expired file leaves the receipt and hash unchanged");
        ManualEvidenceSnapshot.ContentHash(runId, null, null, StoredRows(stored)).ShouldBe(hash);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"revision={revisionId} canonical=2 files=2 hash-stable-after-expiry=true"));
    }

    private static List<ManualSnapshotRow> StoredRows(string stored)
    {
        using var doc = JsonDocument.Parse(stored);
        return doc.RootElement.EnumerateArray().Select(e => new ManualSnapshotRow(
            e.GetProperty("manual_test_case_id").GetGuid(),
            e.GetProperty("authoring_version_id").GetGuid(),
            e.GetProperty("run_case_id").GetGuid(),
            e.GetProperty("result_id").ValueKind == JsonValueKind.Null ? null : e.GetProperty("result_id").GetGuid(),
            e.GetProperty("status").ValueKind == JsonValueKind.Null ? null : e.GetProperty("status").GetString(),
            e.GetProperty("executed_at").ValueKind == JsonValueKind.Null ? null : e.GetProperty("executed_at").GetString(),
            e.GetProperty("files").EnumerateArray().Select(f => new ManualSnapshotFile(
                f.GetProperty("artifact_id").GetGuid(),
                f.GetProperty("sha256").GetString()!)).ToList())).ToList();
    }

    private static void AssertFile(JsonElement files, Guid artifact, long expectedBytes, string fileName)
    {
        files.ValueKind.ShouldBe(JsonValueKind.Array);
        files.GetArrayLength().ShouldBe(1);
        var file = files[0];
        file.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray()
            .ShouldBe(FileMembers, "a reader sees only the metadata, never a link or an object key");
        file.GetProperty("artifact_id").GetGuid().ShouldBe(artifact);
        file.GetProperty("kind").GetString().ShouldBe(ManualResultFilesApi.Screenshot);
        file.GetProperty("bytes").GetInt64().ShouldBe(expectedBytes);
        file.GetProperty("state").GetString().ShouldBe("ready");
        file.GetProperty("scan_state").GetString().ShouldBe("pending");
        file.GetProperty("file_name").GetString().ShouldBe(fileName);
    }
}
