using System.Globalization;
using System.Net;
using System.Text;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A deleted project takes no new page file of a generated script and completes none it had started, as for every
/// other upload; a file completed before the deletion stays as it was.
/// </summary>
[Trait("Category", "Docker")]
public sealed class GeneratedScriptFileProjectDeletionTests(
    PostgresTenancyFixture fixture,
    TenancyHostPool hosts,
    SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    private static readonly int[] FirstStep = [1];

    [Fact]
    public async Task ProjectDeleted_ScriptFileUploadAndCompletion_AreRefusedAndTheStoredFileStays()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var script = await ScriptFileSeed.SeedScriptAsync(fixture, world.Database, world.Org, world.Project);
        var files = string.Create(
            CultureInfo.InvariantCulture,
            $"/v1/projects/{world.Project:D}/generated-scripts/{script:D}/artifacts");
        var storedBody = Outline("Stored");
        var pendingBody = Outline("Pending");

        var storedMint = await MintAsync(world, files, storedBody);
        storedMint.Status.ShouldBe(HttpStatusCode.OK, storedMint.ErrorMessage);
        var stored = storedMint.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(storedMint, storedBody)).IsSuccessStatusCode().ShouldBeTrue();
        var completed = await CompleteAsync(world, files, stored);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("ready");

        var pendingMint = await MintAsync(world, files, pendingBody);
        pendingMint.Status.ShouldBe(HttpStatusCode.OK, pendingMint.ErrorMessage);
        var pending = pendingMint.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(pendingMint, pendingBody)).IsSuccessStatusCode().ShouldBeTrue();

        await world.ExecuteAsync($"update public.project set status = 'deleted' where id = '{world.Project:D}'");

        var refusedMint = await MintAsync(world, files, Outline("After"));
        refusedMint.Status.ShouldBe(HttpStatusCode.Conflict);
        refusedMint.ErrorCode.ShouldBe("project_deleting");
        var refusedComplete = await CompleteAsync(world, files, pending);
        refusedComplete.Status.ShouldBe(HttpStatusCode.Conflict);
        refusedComplete.ErrorCode.ShouldBe("project_deleting");
        (await world.ColumnAsync(pending, "state")).ShouldBe("pending_upload");
        (await world.ScalarAsync<int>(
            $"select count(*)::int from public.artifact where generated_script_id = '{script:D}'")).ShouldBe(2);

        // The stored outcome still replays, and the deletion leaves the completed row alone.
        var replay = await CompleteAsync(world, files, stored);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Text("state").ShouldBe("ready");
        (await world.ColumnAsync(stored, "state")).ShouldBe("ready");
    }

    private static byte[] Outline(string name) =>
        Encoding.UTF8.GetBytes($"{{\"role\":\"main\",\"name\":\"{name}\"}}");

    private static Task<ApiAnswer> MintAsync(ManualEvidenceUploadWorld world, string files, byte[] body) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            files + "/upload-url",
            world.Founder,
            new Dictionary<string, object?>
            {
                ["kind"] = "a11y_snapshot",
                ["media_type"] = ScriptFileSeed.JsonType,
                ["bytes"] = body.LongLength,
                ["sha256"] = AuthoringInputUploadWorld.Sha(body),
                ["step_nos"] = FirstStep,
            },
            Unique.Slug("mint"));

    private static Task<ApiAnswer> CompleteAsync(ManualEvidenceUploadWorld world, string files, Guid artifact) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"{files}/{artifact:D}/complete"),
            world.Founder,
            null,
            Unique.Slug("complete"));
}
