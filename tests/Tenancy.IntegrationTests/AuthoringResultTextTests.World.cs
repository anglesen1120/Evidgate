using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One project with a release, its stored decision, two counted runs and the error text of the failed tests, served by
/// the real resolver host with the recording provider of the generation tests.
/// </summary>
public sealed partial class AuthoringResultTextTests
{
    private const string SummaryAnswer =
        """{"statements":[{"text":"One component did not pass.","citations":[1]}]}""";

    private const string TriageAnswer =
        """{"statements":[{"text":"A test failed while waiting.","citations":[1],"hypothesis":"environment","next_check":"Open the attempt log."}]}""";

    private const string ErrorText = "Timeout waiting for the checkout total";

    private const int FailedCase = 2;

    private const int TimedOutCase = 3;

    private sealed record ResultWorld(
        ManualRunWorld Run,
        SpyGateway Spy,
        List<AuthoringLlmCall> Calls,
        Guid Release,
        Guid Policy,
        Guid Decision,
        SeededRun Api,
        SeededRun Web) : IAsyncDisposable
    {
        public string Url => $"/v1/projects/{Run.Project:D}/authoring/generations";

        /// <summary>Everything the provider was sent, records and target alike.</summary>
        public string Sent => string.Join('\n', Calls.SelectMany(call => call.Inputs).Select(input => input.Text));

        public ValueTask DisposeAsync() => Run.DisposeAsync();
    }

    private async Task<ResultWorld> SeedResultWorldAsync()
    {
        var spy = new SpyGateway { Content = SummaryAnswer };
        RealRedaction(spy);
        var calls = new List<AuthoringLlmCall>();
        var run = await ManualRunWorld.StartAsync(Fixture, hosts, services =>
        {
            services.Configure<GenerationRoutingOptions>(options =>
            {
                options.SmallModel = "small-model";
                options.LargeModel = "large-model";
                options.SmallMaxInputChars = 20000;
                options.SmallMaxScopeItems = 40;
            });
            services.AddAuthoringGenerationJobs();
            services.AddSingleton<IAuthoringLlmGateway>(spy);
        });
        spy.PersistCall = call => run.ExecuteAsync($"""
            insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
            values ('{call.CallId!.Value:D}', '{run.Org:D}', '{run.Project:D}', 'authoring_generation', '{call.Model}', '{call.PromptVersion}', 'ok');
            """);
        spy.OnInvoke = call =>
        {
            lock (calls)
            {
                calls.Add(call);
            }

            return Task.CompletedTask;
        };

        var tenant = ReportTenant.Of(run);
        var release = await ReleaseReportSeed.SeedReleaseAsync(run, tenant, "v-results", ["api", "web", "worker"]);
        var api = await ReleaseReportSeed.SeedRunAsync(run, tenant, "api", 3);
        var web = await ReleaseReportSeed.SeedRunAsync(
            run, tenant, "checkout", 4, ["passed", "failed", "timed_out", "flaky"]);
        var seeding = new ResultWorld(run, spy, calls, release, Guid.Empty, Guid.Empty, api, web);
        await ResultRunSeed.LanguagesAsync(run);
        await ResultRunSeed.ErrorAsync(run, web, FailedCase, ErrorText);
        // The decision is stored after the error text is frozen, so nothing is newer than what it read.
        var judged = web with { Revision = await ReleaseReportSeed.AddRevisionAsync(run, web.RunId) };

        var policy = await ReleaseReportSeed.SeedPolicyAsync(run, run.Project);
        var decision = await ReleaseReportSeed.SeedDecisionAsync(
            run,
            release,
            policy,
            "FAIL",
            ["component_failed"],
            [
                StoredComponent.Judged("api", api, "PASS"),
                StoredComponent.Judged("web", judged, "FAIL", "execution_failed"),
                StoredComponent.Missing("worker"),
            ],
            DateTimeOffset.UtcNow.AddMinutes(-5));
        await SeedJudgementsAsync(run, judged);

        return seeding with { Policy = policy, Decision = decision, Web = judged };
    }

    // An incident and an evaluation, so "nothing changed" compares rows a result text could have rewritten.
    private static Task SeedJudgementsAsync(ManualRunWorld world, SeededRun judged) => world.ExecuteAsync($"""
        insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
        select gen_random_uuid(), a.org_id, '{world.Project:D}', a.run_id, a.id, a.case_id, p.case_revision_id, a.execution_key, 'playwright'
          from public.case_attempt a join public.planned_execution p using (org_id, run_id, execution_key)
         where a.org_id = '{world.Org:D}' and a.run_id = '{judged.RunId:D}' and a.normalized_status = 'failed'
         order by a.execution_key
         limit 1;
        insert into public.evaluation
            (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness, outcome,
             decision, evaluator_version, mode, exceptions_hash, exceptions_as_of)
        select gen_random_uuid(), r.org_id, r.id, {judged.Revision}, p.id, 'sha256:' || repeat('a', 64), m.manifest_hash,
               'complete', 'has_failures', 'FAIL', 'seed', 'shadow', 'sha256:' || repeat('b', 64), now()
          from public.run r
          join public.manifest m on (m.org_id, m.id) = (r.org_id, r.manifest_id)
          join public.policy_revision p on p.org_id = r.org_id
         where r.org_id = '{world.Org:D}' and r.id = '{judged.RunId:D}'
         limit 1;
        """);

    private static Task SetTitleAsync(ResultWorld world, SeededRun run, int index, string title) =>
        world.Run.ExecuteAsync($"""
            update public.test_case set name = '{title.Replace("'", "''", StringComparison.Ordinal)}'
             where org_id = '{world.Run.Org:D}' and id = '{run.CaseId(index):D}';
            """);

    private static Dictionary<string, object?> SummaryBody(Guid release, string? language = null) =>
        Body("release_summary", "release_id", release, language);

    private static Dictionary<string, object?> TriageBody(Guid run, int? revision = null, string? language = null)
    {
        var body = Body("failure_triage", "run_id", run, language);
        if (revision is not null)
        {
            body["evidence_revision"] = revision;
        }

        return body;
    }

    private static Dictionary<string, object?> Body(string action, string member, Guid id, string? language)
    {
        var body = new Dictionary<string, object?> { ["action"] = action, [member] = id };
        if (language is not null)
        {
            body["target_language"] = language;
        }

        return body;
    }

    private static Task<ApiAnswer> PostAsync(ResultWorld world, object body, Guid? user = null, string suffix = "") =>
        world.Run.Client.SendAsync(
            HttpMethod.Post, world.Url + suffix, world.Run.As(user ?? world.Run.Admin), body, NewKey());

    private static Task<ApiAnswer> GetAsync(ResultWorld world, Guid generation) =>
        world.Run.Client.SendAsync(HttpMethod.Get, $"{world.Url}/{generation:D}", world.Run.As(world.Run.Admin));

    private static async Task RunJobAsync(ResultWorld world, Guid generation)
    {
        await using var scope = world.Run.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GenerationRunJob>()
            .RunAsync(generation, world.Run.Org, Token);
    }

    /// <summary>The start command as a principal the routes cannot spell, with the permission behaviour in front of it.</summary>
    private static async Task<Result<GenerationCreateResponse>> SendAsAsync(
        ResultWorld world,
        RequestPrincipal principal,
        string action,
        Guid? release = null,
        Guid? run = null)
    {
        await using var scope = world.Run.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>()
            .Publish(world.Run.Org, world.Run.Project);
        using var published = provider.GetRequiredService<IRequestPrincipalSetter>().Publish(principal);

        return await provider.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                world.Run.Project,
                action,
                IntakeId: null,
                FeatureNodeId: null,
                RoleProfileId: null,
                RoleProfileVersionNo: null,
                RunNote: null,
                NewKey(),
                RoleProfileSource: null,
                ReleaseId: release,
                RunId: run),
            Token);
    }
}
