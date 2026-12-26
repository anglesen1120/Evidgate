using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
        await SeedLanguagesAsync(seeding);
        await SeedErrorAsync(seeding, web, FailedCase, ErrorText);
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

        return seeding with { Policy = policy, Decision = decision, Web = judged };
    }

    private static Task SeedLanguagesAsync(ResultWorld world) => world.Run.ExecuteAsync($"""
        insert into public.project_ai_settings
            (id, org_id, project_id, version_no, languages, priority_criterion_critical, priority_criterion_high,
             content_hash, author_membership_id)
        select '{Guid.CreateVersion7():D}', '{world.Run.Org:D}', '{world.Run.Project:D}', 1, array['vi', 'en'],
               'blocks payment', 'blocks a main flow', 'sha256:' || repeat('d', 64), m.id
          from public.membership m
         where m.org_id = '{world.Run.Org:D}' and m.user_id = '{world.Run.Admin:D}';
        """);

    /// <summary>The finished-test event that carries one case's error text; a later revision freezes it.</summary>
    private static async Task SeedErrorAsync(ResultWorld world, SeededRun run, int index, string errorText)
    {
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{run.Tag}|exec|{index}"))));
        var payload = System.Text.Json.JsonSerializer.Serialize(new { ext = new { error_summary = errorText } })
            .Replace("'", "''", StringComparison.Ordinal);
        await world.Run.ExecuteAsync($$"""
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            select '{{Guid.CreateVersion7():D}}', '{{world.Run.Org:D}}', '{{run.RunId:D}}', 1, 'shard-1'
             where not exists (select 1 from public.producer_slot
                                where org_id = '{{world.Run.Org:D}}' and run_id = '{{run.RunId:D}}' and producer_id = 'shard-1');
            insert into public.event
                (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type, payload_hash, payload)
            values ('{{Guid.CreateVersion7():D}}', '{{world.Run.Org:D}}', '{{run.RunId:D}}', '{{Guid.CreateVersion7():D}}', 'shard-1',
                    {{index.ToString(CultureInfo.InvariantCulture)}}, '{{key}}', 1, 'test.finished', 'sha256:' || repeat('b', 64),
                    '{{payload}}'::jsonb);
            """);
    }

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
