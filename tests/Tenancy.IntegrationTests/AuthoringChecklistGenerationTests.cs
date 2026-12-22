using System.Globalization;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The checklist generation start and run path against a real PostgreSQL with a recording gateway spy: preflight
/// refusals, the one-call draft batch, redelivery, in-job kill switch, invalid output, cancel/revoke during the call,
/// and the no-text rule on audit rows and logs.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringChecklistGenerationTests(PostgresTenancyFixture fixture)
{
    private static readonly string ProfileJson =
        """{"name":"Checklist","description":"Review role","language":"en","style_instructions":"Be precise","allowed_output_kinds":["checklist"]}""";

    private const string ValidContent =
        """{"items":[{"title":"Validate checkout total","description":"Total matches cart","priority_evidence":"critical","requirement_refs":["r1"]},{"title":"Show cart badge","description":"Badge count","priority_evidence":"high","requirement_refs":["r2"]}]}""";

    private const string Sentinel = "SENTINEL-REQ-TEXT-7c1f";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record World(
        string Database,
        Guid Org,
        Guid Project,
        Guid Node,
        Guid Intake,
        Guid Template,
        Guid CallId,
        TenancyApiFactory Api,
        SpyGateway Spy,
        CapturingLoggerProvider Logs) : IAsyncDisposable
    {
        /// <summary>The test's <c>finally</c> disposes the host; this only satisfies <c>await using</c>.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SpyGateway : IAuthoringLlmGateway
    {
        public AuthoringLlmRefusal? Access { get; set; }

        public bool Credit { get; set; } = true;

        public AuthoringLlmRefusal? Refusal { get; set; }

        public string? Status { get; set; } = HealingLlmStatuses.Ok;

        public string? Content { get; set; } = ValidContent;

        public Guid? CallId { get; set; }

        public long CostMicro { get; set; } = 500;

        public Func<AuthoringLlmCall, Task>? OnInvoke { get; set; }

        public int InvokeCalls { get; private set; }

        public ValueTask<AuthoringLlmRefusal?> CheckAccessAsync(Guid projectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Access);

        public ValueTask<bool> HasCreditAsync(Guid orgId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Credit);

        public async Task<AuthoringLlmReply> InvokeAsync(Guid orgId, AuthoringLlmCall request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            InvokeCalls++;
            if (OnInvoke is not null)
            {
                await OnInvoke(request);
            }

            return new AuthoringLlmReply(
                Refusal is null ? Status : null,
                Refusal is null ? Content : null,
                CallId,
                CostMicro,
                Refusal,
                Refusal is null ? null : "refused");
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Capture(this);

        public void Dispose()
        {
        }

        private sealed class Capture(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Messages)
                {
                    owner.Messages.Add(formatter(state, exception));
                    if (exception is not null)
                    {
                        owner.Messages.Add(exception.Message);
                    }
                }
            }
        }
    }

    private async Task<World> SeedWorldAsync(Action<SpyGateway>? configure = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var intake = Guid.CreateVersion7();
        var template = Guid.CreateVersion7();
        var callId = Guid.CreateVersion7();
        var text = "Checkout requires the total to match the cart. " + Sentinel;

        using var profileDoc = System.Text.Json.JsonDocument.Parse(ProfileJson);
        var profileHash = RoleProfileDocument.Parse(profileDoc.RootElement, "/content").Document!.ContentHash(false);

        await fixture.ExecuteAsync(
            database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.organization (id, name, slug) values ('{org:D}', 'Gen', '{Unique.Slug("gen")}');
                insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'P', '{Unique.Slug("p")}');
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values ('{node:D}', '{org:D}', '{project:D}', 'module', 'Checkout', 0);
                insert into public.role_prompt_template (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
                values ('{template:D}', 'checklist', 1, 'checklist', 'en', 'body', '{ProfileJson}'::jsonb, '{profileHash}', 'seed');
                insert into public.authoring_intake (id, org_id, project_id, feature_node_id, kind, input_text, media_type, declared_bytes, caps)
                values ('{intake:D}', '{org:D}', '{project:D}', '{node:D}', 'text', '{text}', 'text/plain', {text.Length}, jsonb_build_object());
                update public.authoring_intake
                   set state = 'ready', extracted_text = '{text}', extracted_text_hash = '{IntakeText.Hash(text)}'
                 where id = '{intake:D}';
                insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
                values ('{callId:D}', '{org:D}', '{project:D}', 'authoring_generation', 'small-model', 'v1', 'ok');
                """));

        var spy = new SpyGateway { CallId = callId };
        configure?.Invoke(spy);
        var logs = new CapturingLoggerProvider();
        var api = TenancyApiFactory.GrantAll(
            fixture.AppConnectionString(database),
            services =>
            {
                services.AddLogging(builder => builder.AddProvider(logs));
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

        return new World(database, org, project, node, intake, template, callId, api, spy, logs);
    }

    private static async Task<Result<StartGenerationResponse>> StartAsync(
        World world,
        string action = "checklist",
        Guid? intake = null,
        Guid? node = null,
        string? note = null,
        string key = "key-1")
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>().Publish(world.Org, world.Project);
        using var principal = provider.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Service(null, [Permissions.Authoring.Generate]));

        return await provider.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                world.Project,
                action,
                intake ?? world.Intake,
                node,
                world.Template,
                1,
                note,
                key),
            Token);
    }

    private static async Task RunAsync(World world, Guid generationId)
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GenerationRunJob>()
            .RunAsync(generationId, world.Org, Token);
    }

    private async Task<int> CountAsync(World world, string sql) =>
        await fixture.ScalarAsync<int>(world.Database, sql);

    private async Task<int> GenerationsAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}'");

    private async Task<int> ItemsAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}'");

    private async Task<int> AuditAsync(World world) =>
        await CountAsync(
            world,
            $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create'");

    [Fact]
    public async Task Preflight_Refusals_WriteNoRow()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            (await StartAsync(world, action: "test_case")).Error!.Status.ShouldBe(422);
            (await StartAsync(world, note: "extra")).Error!.Details![0].Path.ShouldBe("/run_note");
            (await StartAsync(world, key: " ")).Error!.Details![0].Path.ShouldBe("/idempotency_key");
            (await StartAsync(world, intake: Guid.CreateVersion7())).Error!.Details![0].Reason.ShouldBe("input_not_found");

            world.Spy.Access = AuthoringLlmRefusal.ProviderDisabled;
            var unavailable = await StartAsync(world);
            unavailable.Error!.Code.ShouldBe("healing_unavailable");
            unavailable.Error.Status.ShouldBe(503);

            world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
            var notApproved = await StartAsync(world, key: "key-2");
            notApproved.Error!.Code.ShouldBe("healing_provider_not_approved");
            notApproved.Error.Status.ShouldBe(403);

            world.Spy.Access = null;
            world.Spy.Credit = false;
            var credit = await StartAsync(world, key: "key-3");
            credit.Error!.Code.ShouldBe("quota_exceeded");
            credit.Error.Status.ShouldBe(429);

            (await GenerationsAsync(world)).ShouldBe(0);
            world.Spy.InvokeCalls.ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Start_ReplaysSameKeyAndConflictsOnDifferentRequest()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var first = await StartAsync(world);
            first.IsSuccess.ShouldBeTrue();
            first.Value!.State.ShouldBe("queued");
            first.Value.ModelTier.ShouldBe("small");

            var replay = await StartAsync(world);
            replay.IsSuccess.ShouldBeTrue();
            replay.Value!.GenerationId.ShouldBe(first.Value.GenerationId);
            (await GenerationsAsync(world)).ShouldBe(1);

            var conflict = await StartAsync(world, node: Guid.CreateVersion7());
            conflict.Error!.Code.ShouldBe("idempotency_conflict");
            conflict.Error.Status.ShouldBe(409);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_Success_OneCallDraftsOneBatchOneAuditAndNoSentinel()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            started.IsSuccess.ShouldBeTrue();
            world.Spy.InvokeCalls.ShouldBe(0);

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and state = 'draft' and source = 'ai' and ai_run_id = '{world.CallId:D}' and feature_node_id = '{world.Node:D}'")).ShouldBe(2);
            (await CountAsync(world, $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id = '{world.CallId:D}'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id = '{world.CallId:D}'")).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded' and outcome_code = 'ok' and ai_run_id = '{world.CallId:D}' and cost_micro = 500 and jsonb_array_length(output_refs) = 2")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log a where a.org_id = '{world.Org:D}' and a::text like '%{Sentinel}%'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation g where g.org_id = '{world.Org:D}' and g::text like '%{Sentinel}%'")).ShouldBe(0);

            world.Logs.Messages.ShouldNotContain(message => message.Contains(Sentinel, StringComparison.Ordinal));

            await RunAsync(world, started.Value.GenerationId);
            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(2);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_LiveRunningLease_DefersWithoutCalling()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            await fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'running', started_at = now() where id = '{started.Value!.GenerationId:D}'");

            await Should.ThrowAsync<Evidgate.BuildingBlocks.Persistence.Tasks.TaskDeferredException>(
                () => RunAsync(world, started.Value.GenerationId));

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_InJobKillSwitch_NoCall()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.Access = AuthoringLlmRefusal.KillSwitch;

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'blocked_kill_switch' and error ->> 'code' = 'healing_unavailable'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_InvalidOutput_WritesNoItemAndNoVersion()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = "{\"items\":[]}");
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'llm_schema_violation'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_CanceledDuringCall_WritesNoDraftAndRecordsLateCallOnce()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = _ => fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'canceled', outcome_code = 'canceled', finished_at = now() where id = '{started.Value!.GenerationId:D}'");

            await RunAsync(world, started.Value!.GenerationId);

            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'canceled' and ai_run_id = '{world.CallId:D}' and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, started.Value.GenerationId);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_RevokedDuringCall_WritesNoDraft()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = _ =>
            {
                world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
                return Task.CompletedTask;
            };

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'blocked_no_optin' and error is null")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
