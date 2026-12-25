using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    internal sealed record StabilityEnv(Guid ManualCaseId, Guid TestCaseId, Guid EnvironmentRevisionId, Guid CaseRevisionId);

    internal sealed record StabilityScript(
        Guid ScriptId,
        string ContentHash,
        Guid RevisionId,
        StabilityEnv Env,
        DateTimeOffset ApprovedAt);

    internal sealed class StabilityFactsReader : IScriptRunFactsReader
    {
        public Dictionary<Guid, ScriptRunFacts> Facts { get; } = new();

        public Func<Task>? Gate { get; set; }

        /// <summary>A project whose facts read fails, to drive the sweep's per-script failure path.</summary>
        public Guid? FailProject { get; set; }

        public async Task<IReadOnlyList<ScriptRunFacts>> ReadAsync(
            Guid projectId,
            Guid? testCaseId,
            IReadOnlyList<Guid> runIds,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailProject == projectId)
            {
                throw new InvalidOperationException("the facts source is unavailable");
            }

            if (Gate is { } gate)
            {
                Gate = null;
                await gate();
            }

            return runIds.Where(Facts.ContainsKey).Select(id => Facts[id]).ToList();
        }
    }

    internal async Task<StabilityEnv> SeedStabilityEnvAsync(
        World world,
        string title = "Cart case",
        string? stepsJson = null,
        string filePath = "tests/stability.spec.ts")
    {
        var code = "STB-" + Random.Shared.Next(100, 9_999_999).ToString(CultureInfo.InvariantCulture);
        var manualCase = await SeedApprovedCaseWithEnvironmentAsync(world, code, title, stepsJson);
        var catalogCase = await SeedCatalogCaseAsync(world);
        await LinkAsync(world, manualCase, catalogCase);
        var envRevision = await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.environment_revision where org_id = '{world.Org:D}' order by created_at desc limit 1");
        var caseRevision = Guid.CreateVersion7();
        var hash = "sha256:" + new string('b', 64);
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.test_revision
              (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
            values ('{caseRevision:D}', '{world.Org:D}', '{catalogCase:D}', '{hash}', 'abcdef0', '{filePath}',
                    'playwright', '{hash}', '{hash}')
            """);
        return new StabilityEnv(manualCase, catalogCase, envRevision, caseRevision);
    }

    internal static async Task<StabilityScript> ApproveStabilityScriptAsync(
        World world,
        StabilityEnv env,
        string suffix,
        string locatorName = "Save",
        string environmentRevision = EnvironmentRevision)
    {
        var registered = await RegisterBoundScriptAsync(
            world, env.ManualCaseId, "stab-" + suffix, locatorName, environmentRevision);
        var answer = await ApproveAsync(world, registered.ScriptId, registered.ContentHash);
        answer.Status.ShouldBe(System.Net.HttpStatusCode.Created, answer.ErrorMessage);
        return new StabilityScript(
            registered.ScriptId,
            registered.ContentHash,
            answer.Id("revision_id"),
            env,
            answer.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime());
    }

    internal async Task<StabilityScript> SeedStabilityScriptAsync(World world, string suffix)
    {
        var env = await SeedStabilityEnvAsync(world);
        return await ApproveStabilityScriptAsync(world, env, suffix);
    }

    private static ScriptRunFacts FactsFor(
        Guid runId,
        Guid evidenceRevisionId,
        int revisionNo,
        StabilityScript script,
        DateTimeOffset? finishedAt = null,
        string origin = "ci",
        string componentsJson = """{"web":"1.0"}""",
        int required = 1,
        int passedFirst = 1,
        int passedLater = 0) =>
        new(
            runId,
            false,
            evidenceRevisionId,
            revisionNo,
            finishedAt ?? script.ApprovedAt.AddMinutes(5),
            origin,
            "abcdef0",
            script.Env.EnvironmentRevisionId,
            componentsJson,
            script.Env.CaseRevisionId,
            1,
            required,
            passedFirst,
            passedLater,
            1);

    private async Task<Guid> SeedStabilityRunAsync(World world, Guid environmentRevisionId)
    {
        var runId = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            set session_replication_role = replica;
            insert into public.run
              (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
               collection_deadline_at, late_window_minutes)
            values ('{runId:D}', '{world.Org:D}', '{world.Project:D}', '{Guid.CreateVersion7():D}', '{Guid.CreateVersion7():D}',
                    '{environmentRevisionId:D}', now() + interval '1 hour', 1440);
            """);
        return runId;
    }

    private async Task<Guid> SeedEvidenceRevisionAsync(World world, Guid runId, int revisionNo)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            set session_replication_role = replica;
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            values ('{{id:D}}', '{{world.Org:D}}', '{{runId:D}}', {{revisionNo}}, 'complete', '{}'::text[], 'all_passed', 0, 'probe');
            """);
        return id;
    }

    private async Task SeedPinAsync(
        World world, Guid scriptId, string contentHash, Guid runId, DateTimeOffset? checkedAt = null)
    {
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.script_run_pin (org_id, project_id, run_id, script_id, content_hash)
            values ('{world.Org:D}', '{world.Project:D}', '{runId:D}', '{scriptId:D}', '{contentHash}');
            """);
        await SeedPendingAsync(world, scriptId, runId, checkedAt);
    }

    private Task SeedPendingAsync(World world, Guid scriptId, Guid runId, DateTimeOffset? checkedAt = null)
    {
        var stamp = checkedAt is { } instant
            ? $"'{instant.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}'"
            : "now()";
        return _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.script_run_pending (org_id, project_id, run_id, script_id, checked_at)
            values ('{world.Org:D}', '{world.Project:D}', '{runId:D}', '{scriptId:D}', {stamp});
            """);
    }

    internal async Task<Guid> QueueRunAsync(
        World world,
        StabilityScript script,
        StabilityFactsReader reader,
        DateTimeOffset? checkedAt = null,
        DateTimeOffset? finishedAt = null,
        string origin = "ci",
        string componentsJson = """{"web":"1.0"}""",
        int required = 1,
        int passedFirst = 1,
        int passedLater = 0,
        Guid? runId = null)
    {
        var run = runId ?? await SeedStabilityRunAsync(world, script.Env.EnvironmentRevisionId);
        var revision = await SeedEvidenceRevisionAsync(world, run, 1);
        await SeedPinAsync(world, script.ScriptId, script.ContentHash, run, checkedAt);
        reader.Facts[run] = FactsFor(
            run, revision, 1, script, finishedAt, origin, componentsJson, required, passedFirst, passedLater);
        return run;
    }

    internal Task SetScriptStateAsync(World world, Guid scriptId, string state) =>
        _fixture.ExecuteAsync(
            world.Database, $"update public.generated_script set state = '{state}' where id = '{scriptId:D}'");

    internal Task<long> StabilityEvidenceCountAsync(World world, Guid scriptId) =>
        CountAsync(world, "generated_script_run", $"script_id = '{scriptId:D}'");

    internal Task<long> StabilityPendingCountAsync(World world, Guid scriptId) =>
        CountAsync(world, "script_run_pending", $"script_id = '{scriptId:D}'");

    internal async Task<World> StartStabilityWorldAsync(StabilityFactsReader reader, string? dedicatedDatabase = null) =>
        await StartAsync(
            services =>
            {
                services.RemoveAll<IScriptRunFactsReader>();
                services.AddSingleton<IScriptRunFactsReader>(reader);
            },
            dedicatedDatabase);

    internal static async Task<ScriptStabilityOutcome?> RefreshStabilityAsync(
        World world, Guid scriptId, Guid? projectId = null, Action<int>? onOpen = null)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        var project = projectId ?? world.Project;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, project, false, Token);
        onOpen?.Invoke(scope.Connection.ProcessID);
        var evaluator = provider.GetRequiredService<ScriptStabilityEvaluator>();
        var outcome = await evaluator.RefreshAsync(project, scriptId, Token);
        await scope.CommitAsync(Token);
        return outcome;
    }

    private static async Task<T> ReadStabilityAsync<T>(
        World world, Guid projectId, Func<ScriptStabilityEvaluator, Task<T>> read)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, projectId, true, Token);
        return await read(provider.GetRequiredService<ScriptStabilityEvaluator>());
    }

    private async Task WaitForLockWaiterAsync(World world, int holderPid)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var waiters = await _fixture.ScalarAsync<long>(
                world.Database,
                $"select count(*) from pg_stat_activity where datname = current_database() "
                + $"and pid <> {holderPid} and wait_event_type = 'Lock' "
                + $"and {holderPid} = any(pg_blocking_pids(pid))");
            if (waiters >= 1)
            {
                return;
            }

            await Task.Delay(25, Token);
        }

        throw new InvalidOperationException($"no backend is blocked by pid {holderPid}");
    }
}
