using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

public sealed partial class RerunRunTests
{
    [Fact]
    public async Task CaptureDocument_CarriesRulesAndDisabledKindsAddedAfterTheParent_AlsoForARerunOfARerun()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var parentStored = await StoredCaptureConfigAsync(world, parent);
        await PutKindAsync(world, "trace", enabled: true, RunCreationTests.RulesJson(1, "added_rule"));
        await PutKindAsync(world, "video", enabled: false);
        var key = NewKey();

        var first = await RerunAsync(world, parent, key: key);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        ShouldCapture(first, "header|added_rule1");

        await PutKindAsync(world, "trace", enabled: true, RunCreationTests.RulesJson(1, "later_rule"));
        var second = await RerunAsync(world, first.Id("run_id"));

        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        ShouldCapture(second, "header|later_rule1");

        var replay = await RerunAsync(world, parent, key: key);

        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        RunCreationTests.ConfigRaw(replay).ShouldBe(RunCreationTests.ConfigRaw(first));
        (await StoredCaptureConfigAsync(world, parent)).ShouldBe(parentStored);
        (await StoredCaptureConfigAsync(world, first.Id("run_id"))).ShouldBe(RunCreationTests.ConfigRaw(first));
    }

    [Fact]
    public async Task CurrentOptionsOverTheSchemaCap_Are409CaptureConfigInvalidAndPersistNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await PutKindAsync(world, "trace", enabled: true, RunCreationTests.RulesJson(64, "x"));
        // A 65th rule written around the API: the database stores it, the schema refuses the document.
        await ExecuteAsync(
            world,
            "insert into public.redaction_rule (id, org_id, project_id, kind, rule_type, name_pattern) "
            + "values (@id, @org, @project, 'trace', 'header', 'x65')",
            ("id", Guid.CreateVersion7()),
            ("org", world.Org),
            ("project", world.Project));
        var before = await SnapshotAsync(world);

        var refused = await RerunAsync(world, parent);

        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("capture_config_invalid");
        (await SnapshotAsync(world)).ShouldBe(before);
    }

    private static async Task PutKindAsync(World world, string kind, bool enabled, string rulesJson = "[]") =>
        (await RunCreationTests.PutPolicyAsync(world, kind, enabled, rulesJson)).Status.ShouldBe(HttpStatusCode.OK);

    private Task<string> StoredCaptureConfigAsync(World world, Guid runId) =>
        ScalarAsync<string>(
            world,
            "select capture_config::text from public.run where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", runId));

    private static void ShouldCapture(ApiAnswer answer, string traceRule)
    {
        using var config = JsonDocument.Parse(RunCreationTests.ConfigRaw(answer));
        config.RootElement.GetProperty("run_id").GetGuid().ShouldBe(answer.Id("run_id"));
        RunCreationTests.Rules(config, "trace").ShouldBe([traceRule]);
        config.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled")
            .GetBoolean().ShouldBeFalse();
    }
}
