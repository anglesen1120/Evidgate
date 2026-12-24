using System.Net;
using Evidgate.BuildingBlocks.Canonicalization;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ManifestTests
{
    [Fact]
    public async Task UploadManifest_ShardMaxDuration_AcceptsBounds_AndRefusesOutside()
    {
        await using var world = await StartAsync(_fixture);
        var accepted = new[] { 60, 86400 };
        foreach (var seconds in accepted)
        {
            var manifest = Manifest(world);
            manifest["shard_plan"]!["shard_max_duration"] = seconds;
            var body = manifest.ToJsonString();

            var answer = await UploadAsync(world, body);

            answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
            answer.Text("manifest_hash").ShouldBe(CanonicalHash.Compute(body));
        }

        var before = await _fixture.ScalarAsync<long>(world.Database, "select count(*) from public.manifest");
        foreach (var seconds in new[] { 59, 86401 })
        {
            var manifest = Manifest(world);
            manifest["shard_plan"]!["shard_max_duration"] = seconds;

            var answer = await UploadAsync(world, manifest.ToJsonString());

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("manifest_invalid");
            Details(answer).ShouldContain(detail =>
                detail.GetProperty("path").GetString() == "/shard_plan/shard_max_duration");
        }

        (await _fixture.ScalarAsync<long>(world.Database, "select count(*) from public.manifest")).ShouldBe(before);
    }

    [Fact]
    public async Task UploadManifest_WithoutShardMaxDuration_StoresNoMemberAndHashesTheDocument()
    {
        await using var world = await StartAsync(_fixture);
        var body = Manifest(world).ToJsonString();

        var answer = await UploadAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        answer.Text("manifest_hash").ShouldBe(CanonicalHash.Compute(body));
        (await _fixture.ScalarAsync<string?>(
            world.Database,
            "select shard_plan->>'shard_max_duration' from public.manifest where org_id = '" + world.Org + "'"))
            .ShouldBeNull();
    }
}
