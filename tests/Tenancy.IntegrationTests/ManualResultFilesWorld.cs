using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The calls of the manual evidence upload routes (<c>POST /v1/manual-runs/{r}/cases/{c}/files/upload-url</c> and
/// <c>.../files/{a}/complete</c>) and of the append route with files, over the manual run world's real host.
/// </summary>
internal static class ManualResultFilesApi
{
    internal const string Screenshot = "screenshot";
    internal const string PngType = "image/png";

    internal static string UploadUrlPath(Guid runId, Guid runCaseId) =>
        $"{ManualRunWorld.RunPath(runId)}/cases/{runCaseId:D}/files/upload-url";

    internal static string CompletePath(Guid runId, Guid runCaseId, Guid artifactId) =>
        $"{ManualRunWorld.RunPath(runId)}/cases/{runCaseId:D}/files/{artifactId:D}/complete";

    internal static string ResultsPath(Guid runId) => ManualRunWorld.RunPath(runId) + "/results";

    /// <summary>Creates an open run pinning <paramref name="count"/> fresh cases; returns its run cases in run order.</summary>
    internal static async Task<(Guid RunId, Guid[] RunCases)> CreateRunAsync(ManualRunWorld world, int count)
    {
        var caseIds = new List<Guid>();
        for (var index = 0; index < count; index++)
        {
            caseIds.Add(await world.CreateCaseAsync(world.Item, "File case " + index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var created = await world.CreateRunAsync(new { name = "File run", build_label = "build-files", selection = new { case_ids = caseIds } });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runCases = created.Body.GetProperty("cases").EnumerateArray()
            .Select(c => c.GetProperty("run_case_id").GetGuid())
            .ToArray();
        return (created.Body.GetProperty("run_id").GetGuid(), runCases);
    }

    internal static Task<ApiAnswer> MintAsync(
        ManualRunWorld world,
        Guid runId,
        Guid runCaseId,
        string kind,
        string mediaType,
        byte[] body,
        Action<HttpRequestHeaders>? caller = null,
        string? fileName = null,
        long? declaredBytes = null,
        string? checksum = null,
        string? key = null)
    {
        var request = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["media_type"] = mediaType,
            ["bytes"] = declaredBytes ?? body.LongLength,
            ["sha256"] = checksum ?? AuthoringInputUploadWorld.Sha(body),
        };
        if (fileName is not null)
        {
            request["file_name"] = fileName;
        }

        return world.Client.SendAsync(
            HttpMethod.Post,
            UploadUrlPath(runId, runCaseId),
            caller ?? world.As(world.Admin),
            request,
            key ?? NewKey());
    }

    internal static Task<ApiAnswer> CompleteAsync(
        ManualRunWorld world,
        Guid runId,
        Guid runCaseId,
        Guid artifactId,
        Action<HttpRequestHeaders>? caller = null,
        string? key = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            CompletePath(runId, runCaseId, artifactId),
            caller ?? world.As(world.Admin),
            null,
            key ?? NewKey());

    /// <summary>Mints, PUTs the exact bytes to the presigned URL and completes; the three answers must succeed.</summary>
    internal static async Task<(Guid Artifact, ApiAnswer Completed)> UploadAsync(
        ManualRunWorld world,
        Guid runId,
        Guid runCaseId,
        byte[]? body = null,
        string? fileName = null,
        string kind = Screenshot,
        string mediaType = PngType)
    {
        var bytes = body ?? AuthoringInputUploadWorld.Png();
        var minted = await MintAsync(world, runId, runCaseId, kind, mediaType, bytes, fileName: fileName);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        (await AuthoringInputUploadWorld.PutAsync(minted, bytes)).IsSuccessStatusCode()
            .ShouldBeTrue("the signed PUT must reach the store");
        var artifact = minted.Id("artifact_id");
        var completed = await CompleteAsync(world, runId, runCaseId, artifact);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        return (artifact, completed);
    }

    /// <summary>A minted upload that never receives its bytes: the row stays <c>pending_upload</c>.</summary>
    internal static async Task<Guid> PendingUploadAsync(ManualRunWorld world, Guid runId, Guid runCaseId)
    {
        var minted = await MintAsync(world, runId, runCaseId, Screenshot, PngType, AuthoringInputUploadWorld.Png());
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        return minted.Id("artifact_id");
    }

    /// <summary>An upload completed over bytes other than the declared digest: the row ends <c>rejected</c>.</summary>
    internal static async Task<Guid> RejectedAsync(ManualRunWorld world, SeaweedFsStore store, Guid runId, Guid runCaseId)
    {
        var declared = AuthoringInputUploadWorld.Png();
        var other = (byte[])declared.Clone();
        other[^1] ^= 1;
        var minted = await MintAsync(world, runId, runCaseId, Screenshot, PngType, declared);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        await store.PutAsync($"pending/{world.Org:D}/{artifact:D}", other);
        var completed = await CompleteAsync(world, runId, runCaseId, artifact);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("rejected");
        return artifact;
    }

    internal static Task<ApiAnswer> AppendAsync(
        ManualRunWorld world,
        Guid runId,
        Guid runCaseId,
        Guid[]? artifactIds = null,
        string status = "passed",
        string? key = null)
    {
        object body = artifactIds is null
            ? new { run_case_id = runCaseId, status }
            : new { run_case_id = runCaseId, status, artifact_ids = artifactIds };
        return world.Client.SendAsync(
            HttpMethod.Post,
            ResultsPath(runId),
            world.As(world.Admin),
            body,
            key ?? NewKey());
    }
}
