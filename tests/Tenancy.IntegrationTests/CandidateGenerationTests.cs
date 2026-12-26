using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Candidate generation over a real PostgreSQL: what one generation writes, the cap of three under redelivery and
/// concurrency, and the label that asks for it. Only the page outline, the object store and the retrieval are doubles.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class CandidateGenerationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task candidate_links_patch_artifact_and_context_hash()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);

        await GenerateAsync(world, drift);

        var row = await RowAsync(world, drift, "to_jsonb(c)::text");
        using var candidate = JsonDocument.Parse(row);
        var found = candidate.RootElement;
        found.GetProperty("state").GetString().ShouldBe("proposed");
        found.GetProperty("strategy").GetString().ShouldBe("role");
        found.GetProperty("context_hash").GetString().ShouldBe(HealingCandidateSeeder.ContextHash);
        found.GetProperty("base_script_revision").GetGuid().ShouldBe(drift.ScriptRevision);
        found.GetProperty("base_content_hash").GetString().ShouldBe(drift.ScriptContentHash);
        found.GetProperty("rule_version").GetString().ShouldBe("locator-rules-v1");
        found.GetProperty("step_no").GetInt32().ShouldBe(1);
        found.GetProperty("uniqueness").GetString().ShouldBe("proven");
        found.GetProperty("new_locator").GetProperty("name").GetString().ShouldBe("Save orders");
        found.GetProperty("retrieval_refs").EnumerateArray().ShouldHaveSingleItem()
            .GetGuid().ShouldBe(world.Retrieval.Earlier);
        (found.GetProperty("expires_at").GetDateTimeOffset() - found.GetProperty("created_at").GetDateTimeOffset())
            .ShouldBe(TimeSpan.FromHours(72), TimeSpan.FromMinutes(1));

        // The hash an approval binds to covers this base, this step, both locators and this context.
        var patch = new HealingPatch(
            drift.ScriptRevision,
            drift.ScriptContentHash,
            1,
            new PatchLocator("role", "button", HealingCandidateSeeder.OldName, null, true),
            new PatchLocator("role", "button", "Save orders", null, true));
        found.GetProperty("candidate_hash").GetString()
            .ShouldBe(patch.CandidateHash(HealingCandidateSeeder.ContextHash, "locator-rules-v1"));

        var stored = world.Storage.Objects.ShouldHaveSingleItem();
        stored.Value.ShouldBe(patch.ToCanonicalUtf8());
        var artifact = found.GetProperty("patch_artifact_id").GetGuid();
        (await CountAsync(
            world,
            $"public.artifact where id = '{artifact:D}' and kind = 'patch' and object_key = '{stored.Key}' "
            + $"and checksum = 'sha256:{Convert.ToHexStringLower(SHA256.HashData(stored.Value))}'")).ShouldBe(1);
    }

    [Fact]
    public async Task mint_emits_candidate_changed_and_audit()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);

        await GenerateAsync(world, drift);

        var id = await RowAsync(world, drift, "c.id::text");
        (await CountAsync(
            world,
            $"public.outbox where task_type = 'healing.candidate_changed' and aggregate_id = '{id}' "
            + $"and payload->>'state' = 'proposed' and payload->>'incident_id' = '{drift.Incident:D}'")).ShouldBe(1);
        (await CountAsync(
            world,
            $"public.audit_log where org_id = '{world.Org:D}' and action = 'healing_candidate.proposed' "
            + $"and actor_type = 'system' and object_type = 'healing_candidate' and object_id = '{id}'")).ShouldBe(1);
        world.Logs.Lines.ShouldContain($"incident {drift.Incident} candidate generation wrote 1 candidate(s)");
    }

    [Fact]
    public async Task generation_redelivery_is_noop()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);

        await GenerateAsync(world, drift);
        await GenerateAsync(world, drift);

        (await CandidatesAsync(world, drift)).ShouldBe(1);
        world.Storage.Objects.Count.ShouldBe(1);
        (await CountAsync(
            world, $"public.outbox where org_id = '{world.Org:D}' and task_type = 'healing.candidate_changed'"))
            .ShouldBe(1);
        (await CountAsync(
            world, $"public.audit_log where org_id = '{world.Org:D}' and action = 'healing_candidate.proposed'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task candidate_cap_three()
    {
        await using var world = await StartAsync();
        // Two proposals: the renamed button and the test id the step used before.
        var drift = await SeedAsync(world, new DriftSpec(EarlierTestId: "save-order"));

        await GenerateAsync(world, drift);
        (await CandidatesAsync(world, drift)).ShouldBe(2);

        world.Outline.Names = _ => ["Save order!"];
        await GenerateAsync(world, drift);
        (await CandidatesAsync(world, drift)).ShouldBe(3);

        world.Outline.Names = _ => ["Save order?"];
        var reads = world.Outline.Calls;
        await GenerateAsync(world, drift);

        (await CandidatesAsync(world, drift)).ShouldBe(3);
        world.Outline.Calls.ShouldBe(reads);
        (await CountAsync(
            world, $"public.outbox where org_id = '{world.Org:D}' and task_type = 'healing.candidate_changed'"))
            .ShouldBe(3);
        (await CountAsync(
            world, $"public.audit_log where org_id = '{world.Org:D}' and action = 'healing_candidate.proposed'"))
            .ShouldBe(3);
        Stopped(world, drift, "candidate_cap");
    }

    [Fact]
    public async Task cap_is_counted_again_in_the_write_transaction()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(EarlierTestId: "save-order"));
        // Two candidates appear after the read phase saw none.
        world.Outline.OnRead = async _ =>
        {
            await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift);
            await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift);
        };

        await GenerateAsync(world, drift);

        (await CandidatesAsync(world, drift)).ShouldBe(3);
        Stopped(world, drift, "candidate_cap");
    }

    [Fact]
    public async Task cap_counts_validated_candidates_and_ignores_closed_ones()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        var validated = new[]
        {
            await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift),
            await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift),
        };
        var rejected = await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift);
        var expired = await HealingCandidateSeeder.SeedCandidateAsync(fixture, world.Database, drift);
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            update public.healing_candidate set state = 'validated'
             where id in ('{validated[0]:D}', '{validated[1]:D}');
            update public.healing_candidate set state = 'rejected' where id = '{rejected:D}';
            update public.healing_candidate set state = 'expired' where id = '{expired:D}';
            """);

        await GenerateAsync(world, drift);

        (await CandidatesAsync(world, drift)).ShouldBe(5);
        (await CountAsync(
            world,
            $"public.healing_candidate where incident_id = '{drift.Incident:D}' "
            + "and state in ('proposed', 'validated')"))
            .ShouldBe(3);
        var reads = world.Outline.Calls;
        await GenerateAsync(world, drift);
        (await CandidatesAsync(world, drift)).ShouldBe(5);
        world.Outline.Calls.ShouldBe(reads);
        Stopped(world, drift, "candidate_cap");
    }

    [Fact]
    public async Task concurrent_mint_never_exceeds_three()
    {
        const int Tasks = 20;
        const string Suffixes = "!.?:;,*+-=~^|<>()[]{}";
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        // Every task has passed the read phase before the first one writes, and each proposes another name.
        var allRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Outline.Names = call => [HealingCandidateSeeder.OldName + Suffixes[call - 1]];
        world.Outline.OnRead = async call =>
        {
            if (call == Tasks)
            {
                allRead.SetResult();
            }

            await allRead.Task.WaitAsync(TimeSpan.FromMinutes(1), Ct);
        };

        await Task.WhenAll(Enumerable.Range(0, Tasks).Select(_ => GenerateAsync(world, drift)));

        (await CandidatesAsync(world, drift)).ShouldBe(3);
        (await CountAsync(
            world,
            $"(select distinct candidate_hash from public.healing_candidate where incident_id = '{drift.Incident:D}') h"))
            .ShouldBe(3);
        world.Storage.Objects.Count.ShouldBe(Tasks);
        foreach (var key in world.Storage.Objects.Keys)
        {
            // A file without a row is left to the orphan sweep, which has to recognise its key.
            ArtifactKeyMinter.TryParse(key, world.Org, out _).ShouldBeTrue(key);
        }
    }

    [Fact]
    public async Task label_writes_the_outbox_row_once_and_it_generates()
    {
        // A dedicated database: the dispatcher drains every outbox row it can see.
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(owned.Name);
        var drift = await SeedAsync(world, new DriftSpec(Label: null));

        for (var evaluation = 0; evaluation < 2; evaluation++)
        {
            await using var scope = await ContractScope.BeginAsync(world.Api, world.Org);
            var evaluated = await scope.Resolve<EvaluateIncidentRulesHandler>()
                .Handle(new EvaluateIncidentRules(world.Project, drift.Run, drift.Incident), Ct);
            evaluated.IsSuccess.ShouldBeTrue();
            await scope.CommitAsync();
        }

        (await CountAsync(world, $"public.outbox where task_type = 'incident.labeled' and aggregate_id = '{drift.Incident:D}'"))
            .ShouldBe(1);

        await world.Api.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Ct);
        (await world.Api.Services.GetRequiredService<TaskConsumer>()
            .PollOnceAsync(IncidentTasks.GenerateCandidates, Ct)).ShouldBe(1);

        (await CandidatesAsync(world, drift)).ShouldBe(1);
        (await CountAsync(
            world,
            $"public.task where org_id = '{world.Org:D}' and task_type = 'healing.generate_candidates' and state = 'done'"))
            .ShouldBe(1);
    }

    private sealed record World(
        TenancyApiFactory Api,
        HttpClient Client,
        string Database,
        Guid Org,
        Guid Project,
        OutlineDouble Outline,
        PatchStorageDouble Storage,
        RetrievalDouble Retrieval,
        LogDouble Logs) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private async Task<World> StartAsync(string? database = null, Action<IServiceCollection>? extra = null)
    {
        database ??= await fixture.SharedDatabaseAsync();
        var outline = new OutlineDouble();
        var storage = new PatchStorageDouble();
        var retrieval = new RetrievalDouble();
        var logs = new LogDouble();
        var api = hosts.RealResolver(database, services: services =>
        {
            services.AddSingleton<IIncidentSnapshotReader>(outline);
            services.AddSingleton<IObjectStorageWriter>(storage);
            services.AddSingleton<IRetrievalQuery>(retrieval);
            services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Information));
            // The dispatcher and the consumer run under the worker role, which an Api host does not compose.
            services.AddEvidgateTasks(new ConfigurationBuilder().Build());
            TaskWorkerTestServices.Configure(services, fixture.AppConnectionString(database), required: true);
            // Its own queue, so a test can drive the generation task alone.
            services.PostConfigure<TasksOptions>(options => options.QueueRoutes.Add(new QueueRouteOptions
            {
                TaskType = IncidentTasks.GenerateCandidates,
                Queue = IncidentTasks.GenerateCandidates,
            }));
            extra?.Invoke(services);
        });
        var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("generate"));
        var project = await CreateProjectAsync(client, founder, org, "generate-probe");
        return new World(api, client, database, org, project, outline, storage, retrieval, logs);
    }

    private Task<DriftIncident> SeedAsync(World world, DriftSpec? spec = null) =>
        HealingCandidateSeeder.SeedDriftIncidentAsync(
            fixture, world.Database, world.Org, world.Project, spec);

    private static Task GenerateAsync(World world, DriftIncident drift) =>
        world.Api.Services.GetRequiredService<GenerateCandidatesTaskHandler>()
            .HandleAsync(new GenerateCandidatesPayload(world.Org, world.Project, drift.Incident), world.Org, Ct)
            .AsTask();

    private Task<long> CountAsync(World world, string from) =>
        fixture.ScalarAsync<long>(world.Database, $"select count(*) from {from}");

    private Task<long> CandidatesAsync(World world, DriftIncident drift) =>
        CountAsync(world, $"public.healing_candidate where incident_id = '{drift.Incident:D}'");

    /// <summary>One column expression of the incident's only candidate.</summary>
    private Task<string> RowAsync(World world, DriftIncident drift, string column) =>
        fixture.ScalarAsync<string>(
            world.Database,
            $"select {column} from public.healing_candidate c where c.incident_id = '{drift.Incident:D}'");

    private static void Stopped(World world, DriftIncident drift, string reason) =>
        world.Logs.Lines.ShouldContain($"incident {drift.Incident} candidate generation stopped: {reason}");
}
