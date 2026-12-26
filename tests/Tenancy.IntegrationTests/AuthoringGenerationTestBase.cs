using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The recording gateway, the seeded world and the start/run drivers of the generation tests.</summary>
public abstract partial class AuthoringGenerationTestBase(PostgresTenancyFixture fixture)
{
    /// <summary>The shared PostgreSQL the worlds live in.</summary>
    private protected PostgresTenancyFixture Fixture { get; } = fixture;

    private protected const string ValidContent =
        """{"items":[{"title":"Validate checkout total","description":"Total matches cart","priority_evidence":"critical","requirement_refs":["r1"]},{"title":"Show cart badge","description":"Badge count","priority_evidence":"high","requirement_refs":["r2"]}]}""";

    private protected const string Sentinel = "SENTINEL-REQ-TEXT-7c1f";

    private protected static readonly string ProfileJson =
        """{"name":"Checklist","description":"Review role","language":"en","style_instructions":"Be precise","allowed_output_kinds":["checklist"]}""";

    private protected static CancellationToken Token => TestContext.Current.CancellationToken;

    // A use row references the template by its content digest, so a seeded template carries the real one.
    private static string HashOf(string profileJson)
    {
        using var document = JsonDocument.Parse(profileJson);
        return RoleProfileDocument.Parse(document.RootElement, "/content").Document!.ContentHash(false);
    }

    private protected static string NewHash() =>
        "sha256:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
            + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    // The catalogue is shared by every world of the database and keyed by seed code, so each world seeds its own code.
    private protected static string NewSeedCode() => "t" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..20];

    private protected sealed record World(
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

    private protected sealed class SpyGateway : IAuthoringLlmGateway
    {
        private readonly HashSet<Guid> _placed = [];

        // Two runs may reach the gateway at once.
        private readonly Lock _gate = new();

        public AuthoringLlmRefusal? Access { get; set; }

        public bool Credit { get; set; } = true;

        public long? AvailableMicro { get; set; } = 5_000;

        public bool OptInRequested { get; set; }

        public AuthoringLlmRefusal? Refusal { get; set; }

        public string? Status { get; set; } = HealingLlmStatuses.Ok;

        public string? Content { get; set; } = ValidContent;

        public bool Pending { get; set; }

        public long CostMicro { get; set; } = 500;

        public long ReserveMicro { get; set; } = 1000;

        public AuthoringLlmCallRecord? FindResult { get; set; }

        /// <summary>What the egress redaction would change; nothing unless a test says so.</summary>
        public Func<string, bool> Masks { get; set; } = _ => false;

        public Func<AuthoringLlmCall, Task>? PersistCall { get; set; }

        public Func<AuthoringLlmCall, Task>? OnInvoke { get; set; }

        public Exception? Throw { get; set; }

        public int InvokeCalls { get; private set; }

        public List<Guid?> RequestedCallIds { get; } = [];

        public ValueTask<AuthoringLlmRefusal?> CheckAccessAsync(Guid projectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Access);

        public ValueTask<bool> HasCreditAsync(
            Guid orgId, string? model, long inputChars, int maxOutputTokens, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Credit);

        /// <summary>The largest sizes a quote was asked for.</summary>
        public (long InputChars, int MaxOutputTokens) QuotedSize { get; private set; }

        public long CallReserveMicro(string? model, long inputChars, int maxOutputTokens)
        {
            QuotedSize = (inputChars, maxOutputTokens);
            return ReserveMicro;
        }

        public bool WouldMask(string text) => Masks(text);

        public Func<string, AuthoringRedaction> Redacts { get; set; } = text => new AuthoringRedaction(text, false);

        public AuthoringRedaction Redact(string text) => Redacts(text);

        public string RedactionVersion { get; set; } = "test-v1";

        public ValueTask<long?> AvailableCreditMicroAsync(Guid orgId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AvailableMicro);

        public ValueTask<bool> HasPendingOptInAsync(Guid projectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(OptInRequested);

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
            var placed = Refusal is null && request.CallId is not null;
            lock (_gate)
            {
                InvokeCalls++;
                RequestedCallIds.Add(request.CallId);
                if (placed)
                {
                    _placed.Add(request.CallId!.Value);
                }
            }

            if (placed && PersistCall is not null)
            {
                await PersistCall(request);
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
    private protected sealed class CapturingLoggerProvider : ILoggerProvider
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

    private protected async Task<World> SeedWorldAsync(
        Action<SpyGateway>? configure = null,
        bool routed = true,
        string? requirement = null)
    {
        var database = await Fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var intake = Guid.CreateVersion7();
        var template = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var text = requirement ?? "Checkout requires the total to match the cart. " + Sentinel;

        await SeedRowsAsync(database, org, project, node, intake, template, user, membership, text, HashOf(ProfileJson));

        var spy = new SpyGateway();
        spy.PersistCall = call => Fixture.ExecuteAsync(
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
            Fixture.AppConnectionString(database),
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

    private protected static async Task<Result<GenerationCreateResponse>> StartAsync(
        World world,
        string action = "checklist",
        Guid? intake = null,
        Guid? node = null,
        string? note = null,
        string key = "key-1",
        Guid? profile = null,
        int? profileVersion = 1,
        string? profileSource = RoleProfilePin.SeedSource,
        bool withProfile = true)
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
                withProfile ? profile ?? world.Template : null,
                withProfile ? profileVersion : null,
                note,
                key,
                withProfile ? profileSource : null),
            Token);
    }

    private protected static async Task RunAsync(World world, Guid generationId)
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GenerationRunJob>()
            .RunAsync(generationId, world.Org, Token);
    }

    private protected static Action<HttpRequestHeaders> As(World world) =>
        TenancyApiFactory.Caller(org: world.Org, user: world.User);

    private protected static string ReasonOf(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString()!;

    /// <summary>Makes the spy gateway mask text with the real redaction pipeline.</summary>
    private protected static void RealRedaction(SpyGateway spy) => spy.Redacts = text =>
    {
        var outcome = new RedactionPipeline().Redact(text);
        return new AuthoringRedaction(outcome.Text, outcome.Blocked);
    };

    private protected static Dictionary<string, object?> GenerationBody(World world, string action = "checklist", string? note = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = action,
            ["intake_id"] = world.Intake,
            ["feature_node_id"] = world.Node,
            ["role_profile_ref"] = new { profile_id = world.Template, version_no = 1, source = "seed" },
        };
        if (note is not null)
        {
            body["run_note"] = note;
        }

        return body;
    }

    private protected async Task<int> CountAsync(World world, string sql) =>
        await Fixture.ScalarAsync<int>(world.Database, sql);

    private protected async Task<int> GenerationsAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}'");

    private protected async Task<int> ItemsAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}'");

    private protected async Task<int> AuditAsync(World world) =>
        await CountAsync(
            world,
            $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.create'");

    private protected async Task<int> OutboxAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.outbox where org_id = '{world.Org:D}'");

    private protected async Task<int> LedgerAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.ai_credit_entry where org_id = '{world.Org:D}'");

    private protected async Task SeedRowsAsync(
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
        await Fixture.ExecuteAsync(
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
    private protected async Task SeedSettingsAsync(World world, int versionNo, string critical, string high, string? contentHash = null)
    {
        var hash = contentHash ?? NewHash();
        await Fixture.ExecuteAsync(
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
    private protected async Task<Guid> SeedCustomProfileAsync(
        World world, string allowedKind, bool retired, string? style = null, string? contentHash = null, Guid? project = null)
    {
        var owner = project ?? world.Project;
        var profile = Guid.CreateVersion7();
        var content = ProfileJson.Replace("\"checklist\"]", $"\"{allowedKind}\"]", StringComparison.Ordinal);
        if (style is not null)
        {
            content = content.Replace("\"Be precise\"", JsonSerializer.Serialize(style), StringComparison.Ordinal);
        }

        content = content.Replace("'", "''", StringComparison.Ordinal);
        var hash = contentHash ?? NewHash();
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.role_profile (id, org_id, project_id) values ('{profile:D}', '{world.Org:D}', '{owner:D}');
                insert into public.role_profile_version
                    (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{owner:D}', '{profile:D}', 1,
                        '{content}'::jsonb, {(retired ? "true" : "false")}, '{hash}', '{world.Membership:D}');
                """));
        return profile;
    }

    /// <summary>A seed template that produces another output kind than the checklist.</summary>
    private protected async Task<Guid> SeedTestCaseTemplateAsync(World world)
    {
        var template = Guid.CreateVersion7();
        var content = ProfileJson.Replace("\"checklist\"]", "\"test_case\"]", StringComparison.Ordinal);
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.role_prompt_template (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
                values ('{template:D}', '{NewSeedCode()}', 1, 'test_case', 'en', 'body', '{content}'::jsonb, '{HashOf(content)}', 'seed');
                """));
        return template;
    }
}
