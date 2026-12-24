using System.Net;
using System.Text.Json.Nodes;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private const string ScriptPinsFixture = "fixtures/script-pins/run-create.json";

    [Fact]
    public async Task RunPins_BodyTheCliSends_PinsApprovedScriptAndThreeGreenRunsActivateIt()
    {
        var reader = new StabilityFactsReader();
        var runWorld = await RunCreationTests.StartAsync(
            _fixture,
            hosts: _hosts,
            services: services =>
            {
                services.RemoveAll<IScriptRunFactsReader>();
                services.AddSingleton<IScriptRunFactsReader>(reader);
            });
        await using var world = new World(
            runWorld.Api, runWorld.Client, runWorld.Database, runWorld.User, runWorld.Org, runWorld.Project);
        var env = await SeedStabilityEnvAsync(world);
        var envRevisionHash = await _fixture.ScalarAsync<string>(
            world.Database, $"select revision_hash from public.environment_revision where id = '{env.EnvironmentRevisionId:D}'");
        var script = await ApproveStabilityScriptAsync(world, env, "run-pins", environmentRevision: envRevisionHash);
        var body = await CliRunCreateBodyAsync(runWorld, script);

        var runIds = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var created = await RunCreationTests.CreateRunAsync(runWorld, body);
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            runIds.Add(created.Id("run_id"));
        }

        var revisionIds = new List<Guid>();
        for (var i = 0; i < runIds.Count; i++)
        {
            var runId = runIds[i];
            (await _fixture.ScalarAsync<string>(
                world.Database, $"select origin from public.run where id = '{runId:D}'")).ShouldBe("ci");
            var stored = await _fixture.ScalarAsync<string>(
                world.Database,
                $"select script_id::text || '|' || content_hash from public.script_run_pin where run_id = '{runId:D}'");
            stored.ShouldBe($"{script.ScriptId:D}|{script.ContentHash}");
            (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBeGreaterThanOrEqualTo(i + 1);

            var revisionId = await SeedEvidenceRevisionAsync(world, runId, 1);
            revisionIds.Add(revisionId);
            reader.Facts[runId] = FactsFor(
                runId, revisionId, 1, script, finishedAt: script.ApprovedAt.AddMinutes(5 + i));
        }

        revisionIds.Count.ShouldBe(3);

        var activated = await ActivateScriptAsync(world, script.ScriptId);
        activated.Status.ShouldBe(HttpStatusCode.OK, activated.ErrorMessage);
        activated.Text("state").ShouldBe("active");
        activated.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("active");
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(3);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
    }

    private static async Task<string> CliRunCreateBodyAsync(RunCreationTests.World runWorld, StabilityScript script)
    {
        var path = Path.Combine(RepositoryPaths.RepoRoot, "fixtures", "script-pins", "run-create.json");
        File.Exists(path).ShouldBeTrue($"{ScriptPinsFixture} is the body the CLI sends and must exist");
        var raw = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        var body = JsonNode.Parse(raw).ShouldNotBeNull().AsObject();
        body.Select(member => member.Key).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["manifest_id", "origin", "script_revisions"]);
        body["origin"].ShouldNotBeNull().GetValue<string>().ShouldBe("ci");
        var pins = body["script_revisions"].ShouldNotBeNull().AsArray();
        pins.Count.ShouldBe(1);
        var pin = pins[0].ShouldNotBeNull().AsObject();
        pin.Select(member => member.Key).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["content_hash", "script_id"]);

        body["manifest_id"] = runWorld.ManifestId.ToString("D");
        pin["script_id"] = script.ScriptId.ToString("D");
        pin["content_hash"] = script.ContentHash;
        return body.ToJsonString();
    }
}
