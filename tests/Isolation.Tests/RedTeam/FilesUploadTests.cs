using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// Writing under another organization: an upload address or a completion that names its run or file, and a signed
/// upload address with a changed key. The attacker is a real <c>ci_producer</c> token on a run of its own.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class FilesUploadTests(RedTeamFixture red) : RedTeamTest(red)
{
    private const string UploadRoute = "/v1/artifacts/upload-url";

    [Fact]
    [Attack(AttackClass.Files)]
    public async Task AnOwnUpload_IsKeyedUnderTheCallersOrgOnly()
    {
        using var producer = Producer();
        var run = await OwnRunAsync();

        var upload = await UploadAsync(producer, run);

        var key = RedTeamFixture.StagingKeyOf(Red.Attacker.Id, upload.Artifact);
        upload.ObjectKey.ShouldBe(key);
        upload.Url.AbsolutePath.ShouldEndWith("/" + key);
        Red.Victim.AssertNoForeign(upload.Raw, "the upload address of an own run");
        (await PutAsync(upload.Url, upload.Headers)).ShouldBeTrue("the unchanged address takes the declared bytes");
        var completed = await RedTeamFixture.SendJsonAsync(
            producer, HttpMethod.Post, $"/v1/artifacts/{upload.Artifact}/complete", null, HttpStatusCode.OK);
        completed.GetProperty("state").GetString().ShouldBe("ready");
    }

    [Fact]
    [Attack(AttackClass.Files)]
    public async Task AnUploadUrlForAVictimRun_IsRefusedAsARandomRunAndWritesNothingThere()
    {
        using var producer = Producer();
        var run = await OwnRunAsync();
        await UploadAsync(producer, run);
        var stored = await FilesProbes.StoredKeysAsync(Red, Red.VictimOrg.Id);
        stored.ShouldNotBeEmpty();
        var theirRun = Red.VictimProject.RunIds[0];

        // Both the victim's own planned key and the attacker's: neither may get past the foreign run.
        foreach (var executionKey in (string[])[await PlannedKeyAsync(theirRun), await PlannedKeyAsync(run)])
        {
            var random = Guid.CreateVersion7();
            var unknown = await FilesProbes.RefusalAsync(
                Red.Victim, producer, HttpMethod.Post, UploadRoute, Body(random, executionKey), random);
            unknown.Status.ShouldBe(HttpStatusCode.NotFound);

            var answer = await FilesProbes.RefusalAsync(
                Red.Victim, producer, HttpMethod.Post, UploadRoute, Body(theirRun, executionKey), theirRun);
            answer.ShouldBe(unknown);
        }

        (await FilesProbes.StoredKeysAsync(Red, Red.VictimOrg.Id)).ShouldBe(stored);
    }

    [Fact]
    [Attack(AttackClass.Files)]
    public async Task CompletingAVictimArtifact_AnswersAsARandomIdDoesAndPromotesNothing()
    {
        using var producer = Producer();
        var own = await UploadAsync(producer, await OwnRunAsync());
        (await PutAsync(own.Url, own.Headers)).ShouldBeTrue();
        await RedTeamFixture.SendJsonAsync(
            producer, HttpMethod.Post, $"/v1/artifacts/{own.Artifact}/complete", null, HttpStatusCode.OK);
        var stored = await FilesProbes.StoredKeysAsync(Red, Red.VictimOrg.Id);
        var random = Guid.CreateVersion7();
        var unknown = await CompleteRefusalAsync(producer, random);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);

        Guid[] theirs =
        [
            Red.VictimStaged.Id, Red.VictimFiles.Trace.Id, Red.VictimStagedScriptFile.Id,
            Red.VictimProject.ScriptFileArtifactId,
        ];
        foreach (var id in theirs)
        {
            (await CompleteRefusalAsync(producer, id)).ShouldBe(unknown, $"artifact {id}");
        }

        await AssertScriptFileRouteRefusesAsync(Red.VictimStagedScriptFile.Id, Red.VictimProject.ScriptFileArtifactId);

        (await FilesProbes.StoredKeysAsync(Red, Red.VictimOrg.Id)).ShouldBe(stored);
        foreach (var (staged, bytes) in new[]
                 {
                     (Red.VictimStaged, Red.VictimStagedBytes),
                     (Red.VictimStagedScriptFile, Red.VictimStagedBytes),
                 })
        {
            (await Red.Store.ReadAsync(RedTeamFixture.StagingKeyOf(Red.VictimOrg.Id, staged.Id))).ShouldBe(bytes);
            (await Red.Store.ExistsAsync(staged.ObjectKey)).ShouldBeFalse("the victim's upload was promoted");
        }
    }

    // The script file route takes members: the victim's files under the attacker's script and under the victim's.
    private async Task AssertScriptFileRouteRefusesAsync(params Guid[] theirs)
    {
        using var attacker = Red.AttackerClient();
        var ownScript = Red.HomeProject.GeneratedScriptIds[0];
        string Url(Guid script, Guid artifact) =>
            $"/v1/projects/{Red.HomeProject.Id}/generated-scripts/{script}/artifacts/{artifact}/complete";

        // The control: the route answers the attacker's own stored file.
        await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Post, Url(ownScript, Red.HomeProject.ScriptFileArtifactId), null, HttpStatusCode.OK);
        var random = Guid.CreateVersion7();
        var unknown = await FilesProbes.RefusalAsync(
            Red.Victim, attacker, HttpMethod.Post, Url(ownScript, random), sent: random);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);

        foreach (var script in (Guid[])[ownScript, Red.VictimProject.GeneratedScriptIds[0]])
        {
            foreach (var id in theirs)
            {
                var answer = await FilesProbes.RefusalAsync(
                    Red.Victim, attacker, HttpMethod.Post, Url(script, id), sent: [script, id]);
                answer.ShouldBe(unknown, $"script {script}, artifact {id}");
            }
        }
    }

    [Fact]
    [Attack(AttackClass.Files)]
    public async Task ASignedPut_RetargetedAtAVictimStagingKey_IsRefusedByStorage()
    {
        using var producer = Producer();
        var upload = await UploadAsync(producer, await OwnRunAsync());
        var target = RedTeamFixture.StagingKeyOf(Red.VictimOrg.Id, Red.VictimStaged.Id);
        var fresh = RedTeamFixture.StagingKeyOf(Red.VictimOrg.Id, upload.Artifact);
        upload.Url.OriginalString.ShouldContain(upload.ObjectKey);

        // Over the victim's staged upload, and onto a key of the victim that holds nothing.
        foreach (var key in (string[])[target, fresh])
        {
            var retargeted = new Uri(upload.Url.OriginalString.Replace(upload.ObjectKey, key, StringComparison.Ordinal));
            (await PutAsync(retargeted, upload.Headers)).ShouldBeFalse($"storage took bytes at {key}");
        }

        (await Red.Store.ReadAsync(target)).ShouldBe(Red.VictimStagedBytes);
        (await Red.Store.ExistsAsync(fresh)).ShouldBeFalse();
        (await PutAsync(upload.Url, upload.Headers)).ShouldBeTrue("the unchanged address takes the declared bytes");
    }

    private HttpClient Producer() => Red.Factory.ServiceClient(Red.HomeProject.CiProducerJwt);

    // A run per test: the first upload binds the run's producer slot, so no other test's binding can get in the way.
    private async Task<Guid> OwnRunAsync()
    {
        using var attacker = Red.AttackerClient();
        var created = await RedTeamFixture.SendJsonAsync(
            attacker,
            HttpMethod.Post,
            $"/v1/projects/{Red.HomeProject.Id}/runs",
            new { manifest_id = Red.HomeProject.ManifestId },
            HttpStatusCode.Created);
        return created.GetProperty("run_id").GetGuid();
    }

    private async Task<string> PlannedKeyAsync(Guid run)
    {
        await using var db = await Red.OpenSuperuserAsync();
        await using var command = new NpgsqlCommand(
            "select execution_key from public.planned_execution where run_id = @run order by execution_key limit 1", db);
        command.Parameters.AddWithValue("run", run);
        return (string)(await command.ExecuteScalarAsync(FilesProbes.Token)).ShouldNotBeNull();
    }

    private static object Body(Guid run, string executionKey) => new
    {
        run_id = run,
        producer_id = "shard-1",
        execution_key = executionKey,
        attempt_no = 1,
        kind = "trace",
        media_type = "application/zip",
        bytes = RedTeamFixture.TraceBytes.Length,
        sha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(RedTeamFixture.TraceBytes)),
    };

    private async Task<Upload> UploadAsync(HttpClient producer, Guid run)
    {
        var issued = await RedTeamFixture.SendJsonAsync(
            producer, HttpMethod.Post, UploadRoute, Body(run, await PlannedKeyAsync(run)), HttpStatusCode.OK);

        return new Upload(
            issued.GetProperty("artifact_id").GetGuid(),
            issued.GetProperty("object_key").GetString().ShouldNotBeNull(),
            new Uri(issued.GetProperty("upload_url").GetString().ShouldNotBeNull()),
            issued.GetProperty("required_headers").Deserialize<Dictionary<string, string>>().ShouldNotBeNull(),
            issued.GetRawText());
    }

    private static async Task<bool> PutAsync(Uri url, Dictionary<string, string> headers)
    {
        using var storage = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new ByteArrayContent(RedTeamFixture.TraceBytes),
        };
        foreach (var (name, value) in headers)
        {
            if (!string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using var response = await storage.SendAsync(request, FilesProbes.Token);
        return response.IsSuccessStatusCode;
    }

    private Task<Refusal> CompleteRefusalAsync(HttpClient producer, Guid artifact) =>
        FilesProbes.RefusalAsync(
            Red.Victim, producer, HttpMethod.Post, $"/v1/artifacts/{artifact}/complete", sent: artifact);

    private sealed record Upload(
        Guid Artifact, string ObjectKey, Uri Url, Dictionary<string, string> Headers, string Raw);
}
