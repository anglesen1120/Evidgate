using System.Globalization;
using System.Text.Json;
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
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The recording gateway, the seeded world and the start/run drivers of the checklist generation tests.</summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private const string ValidContent =
        """{"items":[{"title":"Validate checkout total","description":"Total matches cart","priority_evidence":"critical","requirement_refs":["r1"]},{"title":"Show cart badge","description":"Badge count","priority_evidence":"high","requirement_refs":["r2"]}]}""";

    private const string Sentinel = "SENTINEL-REQ-TEXT-7c1f";

    private static readonly string ProfileJson =
        """{"name":"Checklist","description":"Review role","language":"en","style_instructions":"Be precise","allowed_output_kinds":["checklist"]}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The catalogue is shared by every world of the database and keyed by seed code, so each world seeds its own code.
    private static string NewSeedCode() => "t" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..20];

    private sealed record World(
        string Database,
        Guid Org,
        Guid Project,
        Guid Node,
        Guid Intake,
        Guid Template,
        Guid User,
        Guid Membership,
        TenancyApiFactory Api,
        SpyGateway Spy,
        CapturingLoggerProvider Logs) : IAsyncDisposable
    {
        /// <summary>The test's <c>finally</c> disposes the host; this only satisfies <c>await using</c>.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SpyGateway : IAuthoringLlmGateway
    {
        private readonly HashSet<Guid> _placed = [];

        public AuthoringLlmRefusal? Access { get; set; }

        public bool Credit { get; set; } = true;

        public AuthoringLlmRefusal? Refusal { get; set; }

        public string? Status { get; set; } = HealingLlmStatuses.Ok;

        public string? Content { get; set; } = ValidContent;

        public bool Pending { get; set; }

        public long CostMicro { get; set; } = 500;

        public long ReserveMicro { get; set; } = 1000;

        public AuthoringLlmCallRecord? FindResult { get; set; }

        public Func<AuthoringLlmCall, Task>? PersistCall { get; set; }

        public Func<AuthoringLlmCall, Task>? OnInvoke { get; set; }

        public Exception? Throw { get; set; }

        public int InvokeCalls { get; private set; }

        public List<Guid?> RequestedCallIds { get; } = [];

        public ValueTask<AuthoringLlmRefusal?> CheckAccessAsync(Guid projectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Access);

        public ValueTask<bool> HasCreditAsync(Guid orgId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Credit);

        public long CallReserveMicro() => ReserveMicro;

        public Task<AuthoringLlmCallRecord> FindCallAsync(Guid orgId, Guid callId, CancellationToken cancellationToken)
        {
            if (FindResult is not null)
            {
                return Task.FromResult(FindResult);
            }

            return Task.FromResult(
                _placed.Contains(callId)
                    ? new AuthoringLlmCallRecord(Pending, true, CostMicro)
                    : new AuthoringLlmCallRecord(false, false, 0));
        }

        public async Task<AuthoringLlmReply> InvokeAsync(Guid orgId, AuthoringLlmCall request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            InvokeCalls++;
            RequestedCallIds.Add(request.CallId);
            if (Refusal is null && request.CallId is { } callId)
            {
                _placed.Add(callId);
                if (PersistCall is not null)
                {
                    await PersistCall(request);
                }
            }

            if (OnInvoke is not null)
            {
                await OnInvoke(request);
            }

            if (Throw is not null)
            {
                throw Throw;
            }

            return new AuthoringLlmReply(
                Refusal is null ? Status : null,
                Refusal is null ? Content : null,
                Refusal is null ? request.CallId : null,
                Refusal,
                Refusal is null ? null : "refused");
        }
    }

    /// <summary>Keeps every formatted message, structured value and exception text a logger was handed.</summary>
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
                    if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                    {
                        owner.Messages.AddRange(pairs.Select(pair => $"{pair.Key}={pair.Value}"));
                    }

                    if (exception is not null)
                    {
                        owner.Messages.Add(exception.ToString());
                    }
                }
            }
        }
    }

    private async Task<World> SeedWorldAsync(
        Action<SpyGateway>? configure = null,
        bool routed = true,
        string? requirement = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var intake = Guid.CreateVersion7();
        var template = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var text = requirement ?? "Checkout requires the total to match the cart. " + Sentinel;

        using var profileDoc = JsonDocument.Parse(ProfileJson);
        var profileHash = RoleProfileDocument.Parse(profileDoc.RootElement, "/content").Document!.ContentHash(false);

        await SeedRowsAsync(database, org, project, node, intake, template, user, membership, text, profileHash);

        var spy = new SpyGateway();
        spy.PersistCall = call => fixture.ExecuteAsync(
            database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
                values ('{call.CallId!.Value:D}', '{org:D}', '{project:D}', 'authoring_generation', '{call.Model}', '{call.PromptVersion}', 'ok');
                """));
        configure?.Invoke(spy);
        var logs = new CapturingLoggerProvider();
        var api = TenancyApiFactory.GrantAll(
            fixture.AppConnectionString(database),
            services =>
            {
                services.AddLogging(builder => builder.AddProvider(logs));
                if (routed)
                {
                    services.Configure<GenerationRoutingOptions>(options =>
                    {
                        options.SmallModel = "small-model";
                        options.LargeModel = "large-model";
                        options.SmallMaxInputChars = 20000;
                        options.SmallMaxScopeItems = 40;
                    });
                }

                services.AddAuthoringGenerationJobs();
                services.AddSingleton<IAuthoringLlmGateway>(spy);
            });

        return new World(database, org, project, node, intake, template, user, membership, api, spy, logs);
    }

    private static async Task<Result<GenerationCreateResponse>> StartAsync(
        World world,
        string action = "checklist",
        Guid? intake = null,
        Guid? node = null,
        string? note = null,
        string key = "key-1",
        Guid? profile = null,
        int? profileVersion = 1,
        string? profileSource = RoleProfilePin.SeedSource)
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>().Publish(world.Org, world.Project);
        using var principal = provider.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Member(world.User));

        return await provider.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                world.Project,
                action,
                intake ?? world.Intake,
                node,
                profile ?? world.Template,
                profileVersion,
                note,
                key,
                profileSource),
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

    private async Task<int> OutboxAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.outbox where org_id = '{world.Org:D}'");

    private async Task<int> LedgerAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.ai_credit_entry where org_id = '{world.Org:D}'");

    private async Task SeedRowsAsync(
        string database,
        Guid org,
        Guid project,
        Guid node,
        Guid intake,
        Guid template,
        Guid user,
        Guid membership,
        string text,
        string profileHash)
    {
        await fixture.ExecuteAsync(
            database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.organization (id, name, slug) values ('{org:D}', 'Gen', '{Unique.Slug("gen")}');
                insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'P', '{Unique.Slug("p")}');
                insert into public."user" (id, email) values ('{user:D}', 'member-{user:N}@example.test');
                insert into public.membership (id, org_id, user_id, invited_email, status, created_at, updated_at, version)
                values ('{membership:D}', '{org:D}', '{user:D}', 'member-{user:N}@example.test', 'active', now(), now(), 1);
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values ('{node:D}', '{org:D}', '{project:D}', 'category', 'Checkout', 0);
                insert into public.role_prompt_template (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
                values ('{template:D}', '{NewSeedCode()}', 1, 'checklist', 'en', 'body', '{ProfileJson}'::jsonb, '{profileHash}', 'seed');
                insert into public.authoring_intake (id, org_id, project_id, feature_node_id, kind, input_text, media_type, declared_bytes, caps)
                values ('{intake:D}', '{org:D}', '{project:D}', '{node:D}', 'text', '{text}', 'text/plain', {text.Length}, jsonb_build_object());
                update public.authoring_intake
                   set state = 'ready', extracted_text = '{text}', extracted_text_hash = '{IntakeText.Hash(text)}'
                 where id = '{intake:D}';
                """));
    }

    /// <summary>One saved settings version as the owner writes it; the content digest only has to be well formed.</summary>
    private async Task SeedSettingsAsync(World world, int versionNo, string critical, string high)
    {
        var hash = "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
            + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        await fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.project_ai_settings
                    (id, org_id, project_id, version_no, languages, priority_criterion_critical, priority_criterion_high,
                     content_hash, author_membership_id)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', {versionNo}, array['en'],
                        '{critical}', '{high}', '{hash}', '{world.Membership:D}');
                """));
    }

    /// <summary>One custom role profile with a single version, as the owner writes it.</summary>
    private async Task<Guid> SeedCustomProfileAsync(World world, string allowedKind, bool retired)
    {
        var profile = Guid.CreateVersion7();
        var content = ProfileJson.Replace("\"checklist\"]", $"\"{allowedKind}\"]", StringComparison.Ordinal);
        var hash = "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
            + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        await fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.role_profile (id, org_id, project_id) values ('{profile:D}', '{world.Org:D}', '{world.Project:D}');
                insert into public.role_profile_version
                    (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{profile:D}', 1,
                        '{content}'::jsonb, {(retired ? "true" : "false")}, '{hash}', '{world.Membership:D}');
                """));
        return profile;
    }

    /// <summary>A seed template that produces another output kind than the checklist.</summary>
    private async Task<Guid> SeedTestCaseTemplateAsync(World world)
    {
        var template = Guid.CreateVersion7();
        var content = ProfileJson.Replace("\"checklist\"]", "\"test_case\"]", StringComparison.Ordinal);
        await fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.role_prompt_template (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
                values ('{template:D}', '{NewSeedCode()}', 1, 'test_case', 'en', 'body', '{content}'::jsonb, 'sha256:{new string('b', 64)}', 'seed');
                """));
        return template;
    }
}
