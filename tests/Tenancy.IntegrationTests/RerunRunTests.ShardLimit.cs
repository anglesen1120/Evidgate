using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class RerunRunTests
{
    [Fact]
    public async Task FullRerun_KeepsManifestShardMaxDuration()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifest = RunCreationTests.Manifest(world.SuiteRevision, world.Cases, variants: 1, shards: 2);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        manifest["shard_plan"]!["shard_max_duration"] = 600;
        var manifestId = await RunCreationTests.UploadAsync(world.Client, world.Admin, world.Project, manifest);
        var parent = await CreateParentAsync(world, manifestId);

        var answer = await RerunAsync(world, parent);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        (await ScalarAsync<Guid>(
            world,
            "select manifest_id from public.run where org_id = @org and id = @run",
            ("org", world.Org), ("run", child))).ShouldBe(manifestId);
        const string limitSql =
            """
            select (m.shard_plan->>'shard_max_duration')::int
              from public.run r join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
             where r.org_id = @org and r.id = @run
            """;
        (await ScalarAsync<int>(world, limitSql, ("org", world.Org), ("run", parent))).ShouldBe(600);
        (await ScalarAsync<int>(world, limitSql, ("org", world.Org), ("run", child))).ShouldBe(600);
    }
}
