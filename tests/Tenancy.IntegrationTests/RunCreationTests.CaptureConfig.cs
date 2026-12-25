using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Capture;
using Evidgate.Modules.Evidence.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The run-create capture configuration document (config.v1): built from the project's options, pinned once on the run,
// served in the create answer and the run read, and refused before any write when the stored options cannot form one.
public sealed partial class RunCreationTests
{
    internal static Task<ApiAnswer> PutPolicyAsync(World world, string kind, bool enabled, string rulesJson = "[]")
    {
        var mediaType = kind == "video" ? "video/mp4" : kind == "screenshot" ? "image/png" : "application/zip";

        return world.Client.SendRawAsync(
            HttpMethod.Put,
            $"/v1/projects/{world.Project:D}/artifact-kind-policy/{kind}",
            world.Admin,
            $$"""
            {"max_bytes":4096,"media_types":["{{mediaType}}"],"default_sensitivity":"normal","capture_enabled":{{(enabled ? "true" : "false")}},"reject_on_secret":false,"redaction_rules":{{rulesJson}}}
            """);
    }

    internal static string ConfigRaw(ApiAnswer answer) => answer.Body.GetProperty("config").GetRawText();

    private Task<string> StoredConfigAsync(World world, Guid runId) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select capture_config from public.run where org_id = '{world.Org:D}' and id = '{runId:D}'");

    internal static List<string> Rules(JsonDocument config, string kind) =>
        [.. config.RootElement.GetProperty("kinds").GetProperty(kind).GetProperty("redaction_rules").EnumerateArray()
            .Select(rule => rule.GetProperty("rule_type").GetString() + "|" + rule.GetProperty("name_pattern").GetString())];

    internal static string RulesJson(int count, string prefix) =>
        "[" + string.Join(',', Enumerable.Range(1, count).Select(i => $$"""{"rule_type":"header","name_pattern":"{{prefix}}{{i}}"}""")) + "]";

    [Fact]
    public async Task CreateRun_CaptureConfig_CarriesDisabledKindAndRules_AndValidates()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        (await PutPolicyAsync(world, "video", enabled: false)).Status.ShouldBe(HttpStatusCode.OK);
        (await PutPolicyAsync(
            world,
            "trace",
            enabled: true,
            rulesJson: """[{"rule_type":"query_param","name_pattern":"resume+token*"},{"rule_type":"header","name_pattern":"Authorization"}]"""))
            .Status.ShouldBe(HttpStatusCode.OK);

        var answer = await CreateRunAsync(world, RunBody(world.ManifestId));

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var runId = answer.Id("run_id");
        var configRaw = ConfigRaw(answer);
        configRaw.ShouldContain($"\"run_id\":\"{runId:D}\"");
        configRaw.ShouldContain($"\"project_id\":\"{world.Project:D}\"");
        configRaw.Contains("\"resume+token*\"", StringComparison.Ordinal)
            .ShouldBeTrue("relaxed escaping keeps a pattern's + as written");
        configRaw.ShouldNotContain("\\u002B");

        using var config = JsonDocument.Parse(configRaw);
        var kinds = config.RootElement.GetProperty("kinds");
        kinds.EnumerateObject().Select(property => property.Name).ShouldBe(ArtifactKinds.All);
        var trace = kinds.GetProperty("trace");
        trace.GetProperty("capture_enabled").GetBoolean().ShouldBeTrue();
        trace.GetProperty("max_bytes").GetInt64().ShouldBe(4096);
        Rules(config, "trace").ShouldBe(["header|Authorization", "query_param|resume+token*"]);
        var video = kinds.GetProperty("video");
        video.GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();
        kinds.GetProperty("dom_snapshot").GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();
        kinds.GetProperty("dom_snapshot").TryGetProperty("max_bytes", out _).ShouldBeFalse("a fail-closed kind resolves no cap");
        kinds.GetProperty("a11y_snapshot").GetProperty("capture_enabled").GetBoolean().ShouldBeTrue();
        kinds.GetProperty("patch").GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();

        (await StoredConfigAsync(world, runId)).ShouldBe(configRaw);

        var schemas = world.Api.Services.GetRequiredService<Evidgate.BuildingBlocks.Contracts.Validation.ContractSchemaSet>();
        var verdict = schemas.Validate(
            Evidgate.BuildingBlocks.Contracts.Validation.ContractSchemaKeys.AdapterConfig, Encoding.UTF8.GetBytes(configRaw));
        verdict.IsValid.ShouldBeTrue(string.Join("; ", verdict.Errors.Select(error => error.Path + ":" + error.Reason)));
    }

    [Fact]
    public async Task CreateRun_CaptureConfig_WithTracesOff_SwitchesTheOutlineOff()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        (await PutPolicyAsync(world, "trace", enabled: false)).Status.ShouldBe(HttpStatusCode.OK);

        var answer = await CreateRunAsync(world, RunBody(world.ManifestId));

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        using var config = JsonDocument.Parse(ConfigRaw(answer));
        config.RootElement.GetProperty("kinds").GetProperty("a11y_snapshot")
            .GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task CreateRun_Replay_ReturnsStoredConfigByteForByte_NextRunSeesChangedOptions()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(1, "Authorization")))
            .Status.ShouldBe(HttpStatusCode.OK);
        var key = NewKey();
        var body = RunBody(world.ManifestId);

        var first = await CreateRunAsync(world, body, idempotencyKey: key);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var firstRaw = ConfigRaw(first);
        var firstRunId = first.Id("run_id");
        (await StoredConfigAsync(world, firstRunId)).ShouldBe(firstRaw);

        // Options move after the create: neither the stored column nor the replay may follow them.
        (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(1, "session_cookie")))
            .Status.ShouldBe(HttpStatusCode.OK);
        (await PutPolicyAsync(world, "video", enabled: false)).Status.ShouldBe(HttpStatusCode.OK);

        var replay = await CreateRunAsync(world, body, idempotencyKey: key);

        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        ConfigRaw(replay).ShouldBe(firstRaw);
        replay.Id("run_id").ShouldBe(firstRunId);
        (await StoredConfigAsync(world, firstRunId)).ShouldBe(firstRaw);

        var next = await CreateRunAsync(world, body);

        next.Status.ShouldBe(HttpStatusCode.Created, next.ErrorMessage);
        next.Id("run_id").ShouldNotBe(firstRunId);
        using var firstConfig = JsonDocument.Parse(firstRaw);
        Rules(firstConfig, "trace").ShouldBe(["header|Authorization1"]);
        firstConfig.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled").GetBoolean().ShouldBeTrue();
        using var nextConfig = JsonDocument.Parse(ConfigRaw(next));
        Rules(nextConfig, "trace").ShouldBe(["header|session_cookie1"]);
        nextConfig.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();
        (await StoredConfigAsync(world, next.Id("run_id"))).ShouldBe(ConfigRaw(next));
    }

    [Fact]
    public async Task CreateRun_RacingOptionsChange_EachRunPinsOneConsistentSet()
    {
        var gate = new CaptureOptionsReadGate();
        await using var world = await StartAsync(_fixture, hosts: _hosts, services: services =>
        {
            services.RemoveAll<ICaptureOptionsReader>();
            services.AddScoped<ICaptureOptionsReader>(provider => new GatedCaptureOptionsReader(
                new CaptureOptionsReader(provider.GetRequiredService<ITenantDb>()), gate));
        });
        (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(1, "old_rule")))
            .Status.ShouldBe(HttpStatusCode.OK);
        (await PutPolicyAsync(world, "video", enabled: false)).Status.ShouldBe(HttpStatusCode.OK);

        Task<ApiAnswer>? firstTask = null;
        try
        {
            firstTask = CreateRunAsync(world, RunBody(world.ManifestId));
            await gate.FirstRead.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(1, "new_rule")))
                .Status.ShouldBe(HttpStatusCode.OK);
            (await PutPolicyAsync(world, "video", enabled: true)).Status.ShouldBe(HttpStatusCode.OK);

            var second = await CreateRunAsync(world, RunBody(world.ManifestId));
            gate.Release.TrySetResult();
            var first = await firstTask;
            firstTask = null;

            first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
            second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);

            using var firstConfig = JsonDocument.Parse(ConfigRaw(first));
            Rules(firstConfig, "trace").ShouldBe(["header|old_rule1"]);
            firstConfig.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled").GetBoolean().ShouldBeFalse();
            using var secondConfig = JsonDocument.Parse(ConfigRaw(second));
            Rules(secondConfig, "trace").ShouldBe(["header|new_rule1"]);
            secondConfig.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled").GetBoolean().ShouldBeTrue();
            (await StoredConfigAsync(world, first.Id("run_id"))).ShouldBe(ConfigRaw(first));
            (await StoredConfigAsync(world, second.Id("run_id"))).ShouldBe(ConfigRaw(second));
        }
        finally
        {
            gate.Release.TrySetResult();
            if (firstTask is not null)
            {
                await firstTask;
            }
        }
    }

    [Fact]
    public async Task CreateRun_CaptureConfig_NeverCarriesAnotherTenantsOptions()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var otherUser = Guid.CreateVersion7();
        Guid otherOrg;
        Guid otherProject;
        using (var setup = world.Api.CreateClient())
        {
            otherOrg = await CreateOrgAsync(setup, otherUser, Unique.Slug("rival"));
            otherProject = await CreateProjectAsync(setup, otherUser, otherOrg, Unique.Slug("rival-project"));
            var written = await setup.SendRawAsync(
                HttpMethod.Put,
                $"/v1/projects/{otherProject:D}/artifact-kind-policy/trace",
                TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg),
                """{"max_bytes":4096,"media_types":["application/zip"],"default_sensitivity":"normal","capture_enabled":true,"reject_on_secret":false,"redaction_rules":[{"rule_type":"header","name_pattern":"rival-secret"}]}""");
            written.Status.ShouldBe(HttpStatusCode.OK);
            var disabled = await setup.SendRawAsync(
                HttpMethod.Put,
                $"/v1/projects/{otherProject:D}/artifact-kind-policy/video",
                TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg),
                """{"max_bytes":4096,"media_types":["video/mp4"],"default_sensitivity":"normal","capture_enabled":false,"reject_on_secret":false,"redaction_rules":[]}""");
            disabled.Status.ShouldBe(HttpStatusCode.OK);
        }

        var own = await CreateRunAsync(world, RunBody(world.ManifestId));

        own.Status.ShouldBe(HttpStatusCode.Created, own.ErrorMessage);
        using (var ownConfig = JsonDocument.Parse(ConfigRaw(own)))
        {
            Rules(ownConfig, "trace").ShouldBeEmpty();
            ownConfig.RootElement.GetProperty("kinds").GetProperty("video").GetProperty("capture_enabled").GetBoolean().ShouldBeTrue();
        }

        ConfigRaw(own).ShouldNotContain("rival-secret");

        // Another tenant gets the same 404 it got before: the refusal says nothing about the options either.
        var foreign = await CreateRunAsync(
            world, RunBody(world.ManifestId), TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg));
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe("not_found");
        foreign.Body.TryGetProperty("config", out _).ShouldBeFalse();
        foreign.Body.GetRawText().ShouldNotContain("rival-secret");

        // A sibling-project-scoped caller keeps its 403 and never sees the document.
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "sibling");
        var scoped = await CreateRunAsync(
            world,
            RunBody(world.ManifestId),
            TenancyApiFactory.Resolved(serviceOrg: world.Org, serviceProject: sibling, servicePermissions: ["run:create"]));
        scoped.Status.ShouldBe(HttpStatusCode.Forbidden);
        scoped.ErrorCode.ShouldBe("project_scope_mismatch");
        scoped.Body.TryGetProperty("config", out _).ShouldBeFalse();
        (await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.run where org_id = '{world.Org:D}'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task CreateRun_StoredOptionsOverSixtyFourRules_409CaptureConfigInvalidAndNoRunRow()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(64, "x"))).Status.ShouldBe(HttpStatusCode.OK);
        var accepted = await CreateRunAsync(world, RunBody(world.ManifestId));

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        using (var doc = JsonDocument.Parse(ConfigRaw(accepted)))
        {
            Rules(doc, "trace").Count.ShouldBe(64);
        }

        var runsBefore = await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.run where org_id = '{world.Org:D}'");

        // A 65th rule written around the API: the database stores it, the schema refuses the document.
        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.redaction_rule (id, org_id, project_id, kind, rule_type, name_pattern) "
            + $"values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 'trace', 'header', 'x65')");

        var refused = await CreateRunAsync(world, RunBody(world.ManifestId));

        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("capture_config_invalid");
        (await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.run where org_id = '{world.Org:D}'")).ShouldBe(runsBefore);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' and task_type = 'orchestrator.run.created'")).ShouldBe(1);
    }

    [Fact]
    public async Task CreateRun_StatementCount_IndependentOfCaptureOptionsSize()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);

        async Task<int> CountCreateAsync()
        {
            world.Api.Statements.Clear();
            var created = await CreateRunAsync(world, RunBody(world.ManifestId));
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

            return world.Api.Statements.Snapshot().Count(statement => statement.Contains("public.", StringComparison.Ordinal));
        }

        var empty = await CountCreateAsync();
        (await PutPolicyAsync(world, "trace", enabled: true, RulesJson(64, "t"))).Status.ShouldBe(HttpStatusCode.OK);
        (await PutPolicyAsync(world, "video", enabled: false, RulesJson(64, "v"))).Status.ShouldBe(HttpStatusCode.OK);

        var many = await CountCreateAsync();

        many.ShouldBe(empty);
        (await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.run where org_id = '{world.Org:D}'")).ShouldBe(2);
    }

    [Fact]
    public async Task GetRun_ReportsCaptureConfigStoredAndCaptureControlFromSlots()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var created = await CreateRunAsync(world, RunBody(world.ManifestId));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var slots = await _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.producer_slot where org_id = '{world.Org:D}' and run_id = '{runId:D}'");
        slots.ShouldBe(2);

        async Task<ApiAnswer> GetRunAsync(Guid id) =>
            await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{id:D}", world.Admin);

        var fresh = await GetRunAsync(runId);
        fresh.Status.ShouldBe(HttpStatusCode.OK, fresh.ErrorMessage);
        fresh.Body.GetProperty("capture_config_stored").GetBoolean().ShouldBeTrue();
        fresh.Body.GetProperty("capture_control").GetString().ShouldBe("unknown");

        // A row created before the column existed stores NULL and no slots: not stored, label unknown.
        var legacyRunId = await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org);
        var legacy = await GetRunAsync(legacyRunId);
        legacy.Status.ShouldBe(HttpStatusCode.OK, legacy.ErrorMessage);
        legacy.Body.GetProperty("capture_config_stored").GetBoolean().ShouldBeFalse();
        legacy.Body.GetProperty("capture_control").GetString().ShouldBe("unknown");

        async Task SetControlAsync(string setClause)
        {
            await _fixture.ExecuteAsync(
                world.Database,
                $"update public.producer_slot set capture_control = {setClause} where org_id = '{world.Org:D}' and run_id = '{runId:D}'");
        }

        async Task<string?> ControlAsync()
        {
            var answer = await GetRunAsync(runId);
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

            return answer.Body.GetProperty("capture_control").GetString();
        }

        // One true beside a NULL is not "every slot true", so the label stays unknown.
        await SetControlAsync("case when shard_index = 1 then true else capture_control end");
        (await ControlAsync()).ShouldBe("unknown");

        await SetControlAsync("case when shard_index = 2 then true else capture_control end");
        (await ControlAsync()).ShouldBe("controlled");

        // A single false wins over an otherwise all-true set.
        await SetControlAsync("case when shard_index = 1 then false else capture_control end");
        (await ControlAsync()).ShouldBe("capture_uncontrolled");
    }

    private sealed class CaptureOptionsReadGate
    {
        private int _calls;

        internal TaskCompletionSource FirstRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal async ValueTask<IReadOnlyList<CaptureOptionsKind>> PassAsync(
            Func<CancellationToken, ValueTask<IReadOnlyList<CaptureOptionsKind>>> read,
            CancellationToken cancellationToken)
        {
            var options = await read(cancellationToken).ConfigureAwait(false);
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstRead.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return options;
        }
    }

    private sealed class GatedCaptureOptionsReader(ICaptureOptionsReader inner, CaptureOptionsReadGate gate) : ICaptureOptionsReader
    {
        public ValueTask<IReadOnlyList<CaptureOptionsKind>> GetAsync(
            Guid orgId,
            Guid projectId,
            CancellationToken cancellationToken) =>
            gate.PassAsync(ct => inner.GetAsync(orgId, projectId, ct), cancellationToken);
    }
}
