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
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The rows one fixture's run needs.</summary>
internal sealed record EvalScenario(
    EvalFixture Fixture,
    Guid Project,
    Guid Node,
    Guid? Intake,
    IReadOnlyList<Guid> Items,
    Guid Profile,
    int ProfileVersion,
    string ProfileSource);

/// <summary>
/// One organisation on a private database with the real generation path: the start command, the run job, the
/// authoring gateway, the redaction pipeline and the healing gateway. Only the provider adapter is a double.
/// </summary>
internal sealed partial class GenerationEvalWorld : IAsyncDisposable
{
    private static readonly string[] Languages = ["en", "vi"];

    private readonly PostgresTenancyFixture _fixture;
    private readonly DedicatedDatabase _database;
    private readonly TenancyApiFactory _api;
    private readonly Guid _org = Guid.CreateVersion7();
    private readonly Guid _user = Guid.CreateVersion7();
    private readonly Guid _membership = Guid.CreateVersion7();

    private GenerationEvalWorld(PostgresTenancyFixture fixture, DedicatedDatabase database, TenancyApiFactory api)
    {
        _fixture = fixture;
        _database = database;
        _api = api;
    }

    internal GenerationEvalProvider Provider { get; } = new();

    /// <summary>Everything the host logged at its configured levels, arrangement included.</summary>
    internal CapturingLoggerProvider Logs { get; } = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The calls a live provider answered, in order.</summary>
    internal GenerationEvalMeter Meter { get; } = new();

    internal TenancyApiFactory Api => _api;

    internal Guid User => _user;

    private Action<EvalScenario>? Seeded { get; init; }

    internal Task<T> ScalarAsync<T>(string sql) => _fixture.ScalarAsync<T>(_database.Name, sql);

    internal static async Task<GenerationEvalWorld> StartAsync(
        PostgresTenancyFixture fixture,
        GenerationEvalLive? live = null,
        Action<GenerationOutputLimits>? limits = null,
        string? liveModel = null,
        Action<IServiceCollection>? extra = null,
        bool seedConsent = true)
    {
        var database = await fixture.CreateDedicatedDatabaseAsync();
        var model = liveModel ?? live?.Models[0] ?? GenerationEvalFiles.Rubric().EvaluatedModels[0];
        GenerationEvalWorld? world = null;
        var api = TenancyApiFactory.GrantAll(
            fixture.AppConnectionString(database.Name),
            services =>
            {
                services.Configure<GenerationRoutingOptions>(options =>
                {
                    options.SmallModel = model;
                    options.LargeModel = model;
                    options.SmallMaxInputChars = 20000;
                    options.SmallMaxScopeItems = 40;
                    limits?.Invoke(options.MaxOutputTokens);
                });
                services.AddAuthoringGenerationJobs();
                services.AddSingleton<ILoggerProvider>(_ => world!.Logs);
                if (live is null)
                {
                    services.PostConfigure<HealingProviderOptions>(options => options.Kind = HealingProviderKind.Mock);
                    services.AddSingleton<IHealingLlmProvider>(_ => world!.Provider);
                }
                else
                {
                    live.Configure(services, world!.Meter);
                }

                extra?.Invoke(services);
            },
            // The published model settings start from configuration, so a live run names its model there too.
            configuration: live is null
                ? null
                : new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["EVIDGATE:Authoring:Generation:Routing:SmallModel"] = model,
                    ["EVIDGATE:Authoring:Generation:Routing:LargeModel"] = model,
                });
        world = new GenerationEvalWorld(fixture, database, api) { Seeded = live?.Seeded };
        await world.SeedTenantAsync(seedConsent ? live?.Provider ?? HealingProviderSelection.Mock : null);
        return world;
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        await _database.DisposeAsync();
    }

    /// <summary>The platform seeds as the migrated database holds them, head version of each cell.</summary>
    internal async Task<IReadOnlyList<EvalSeedSource>> SeedsAsync()
    {
        var rows = await _fixture.ColumnAsync<string>(
            _database.Name,
            """
            select distinct on (seed_code, output_kind, locale)
                   json_build_object('code', seed_code, 'output_kind', output_kind, 'locale', locale,
                                     'seed_version', seed_version, 'body', body, 'defaults', profile_defaults::text)::text
              from public.role_prompt_template
             where seed_code not like 'evalx%'
             order by seed_code, output_kind, locale, seed_version desc
            """);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        return [.. rows.Select(row => JsonSerializer.Deserialize<EvalSeedSource>(row, options)!)];
    }

    internal async Task<EvalRun> RunAsync(EvalFixture fixture)
    {
        var scenario = await SeedAsync(fixture);
        Seeded?.Invoke(scenario);
        Provider.Answer(scenario.Project, AnswerOf(scenario));
        var started = await StartAsync(scenario);
        return started.IsSuccess
            ? await CompleteAsync(scenario, started.Value!.GenerationId)
            : new EvalRun(false, "refused: " + started.Error!.Code, [], []);
    }

    /// <summary>The recorded answer with the seeded ids in place of its markers.</summary>
    internal static string AnswerOf(EvalScenario scenario)
    {
        var answer = scenario.Fixture.Answer.GetRawText();
        for (var index = 0; index < scenario.Items.Count; index++)
        {
            answer = answer.Replace(
                string.Create(CultureInfo.InvariantCulture, $"{{{{item:{index + 1}}}}}"),
                scenario.Items[index].ToString("D"),
                StringComparison.Ordinal);
        }

        return answer;
    }

    internal async Task<EvalScenario> SeedAsync(EvalFixture fixture)
    {
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        Guid? intake = fixture.Items is null ? Guid.CreateVersion7() : null;
        var items = (fixture.Items ?? []).Select(_ => Guid.CreateVersion7()).ToList();
        var profile = fixture.Role is null ? default : await SeedProfileAsync(fixture);

        await using (var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name)))
        {
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org, 'Evaluation', @slug)",
                ("id", project),
                ("org", _org),
                ("slug", Unique.Slug("eval")));
            await seed.ExecuteAsync(
                """
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values (@id, @org, @project, 'category', 'Evaluation', 0)
                """,
                ("id", node),
                ("org", _org),
                ("project", project));
            await InsertSettingsAsync(seed, project, fixture);
            if (intake is { } id)
            {
                var text = fixture.RequirementText;
                await seed.ExecuteAsync(
                    """
                    insert into public.authoring_intake
                        (id, org_id, project_id, feature_node_id, kind, input_text, media_type, declared_bytes, caps)
                    values (@id, @org, @project, @node, 'text', @text, 'text/plain', @bytes, jsonb_build_object())
                    """,
                    ("id", id),
                    ("org", _org),
                    ("project", project),
                    ("node", node),
                    ("text", text),
                    ("bytes", System.Text.Encoding.UTF8.GetByteCount(text)));
                await seed.ExecuteAsync(
                    "update public.authoring_intake set state = 'ready', extracted_text = @text, extracted_text_hash = @hash where id = @id",
                    ("id", id),
                    ("text", text),
                    ("hash", IntakeText.Hash(text)));
            }

            // Items of a checklist fixture are only ever targets of a rebuild, which replaces untouched AI drafts.
            var targets = fixture.OutputKind == "checklist";
            for (var index = 0; index < items.Count; index++)
            {
                await seed.ExecuteAsync(
                    """
                    insert into public.checklist_item
                        (id, org_id, project_id, feature_node_id, title, description, priority, state, source, position)
                    values (@id, @org, @project, @node, @title, @description, 'medium', @state, @source, @position)
                    """,
                    ("id", items[index]),
                    ("org", _org),
                    ("project", project),
                    ("node", node),
                    ("title", fixture.Items![index].Title),
                    ("description", fixture.Items[index].Description),
                    ("state", targets ? "draft" : "active"),
                    ("source", targets ? "ai" : "manual"),
                    ("position", index));
                if (targets)
                {
                    await InsertVersionAsync(seed, project, "checklist_item", items[index]);
                }
            }

            await seed.CommitAsync();
        }

        if (fixture.Role is null)
        {
            profile = await SeedProfileAsync(fixture);
        }

        return new EvalScenario(
            fixture, project, node, intake, items, profile.Id, profile.Version, RoleProfilePin.SeedSource);
    }

    /// <summary>A custom role profile of the scenario's project with the given style instructions.</summary>
    internal async Task<EvalScenario> WithCustomProfileAsync(EvalScenario scenario, string style)
    {
        var profile = Guid.CreateVersion7();
        var content = ProfileDocument("Team profile", scenario.Fixture.Locale, style, scenario.Fixture.OutputKind);
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            "insert into public.role_profile (id, org_id, project_id) values (@id, @org, @project)",
            ("id", profile),
            ("org", _org),
            ("project", scenario.Project));
        await seed.ExecuteAsync(
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
            values (@id, @org, @project, @profile, 1, @content::jsonb, false, @hash, @membership)
            """,
            ("id", Guid.CreateVersion7()),
            ("org", _org),
            ("project", scenario.Project),
            ("profile", profile),
            ("content", content),
            ("hash", ProfileHash(content)),
            ("membership", _membership));
        await seed.CommitAsync();
        return scenario with { Profile = profile, ProfileVersion = 1, ProfileSource = RoleProfilePin.CustomSource };
    }

    internal async Task<Result<GenerationCreateResponse>> StartAsync(EvalScenario scenario)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<IRequestTenantContextSetter>().Publish(_org, scenario.Project);
        using var principal = services.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Member(_user));

        var cases = scenario.Fixture.OutputKind == "test_case";
        return await services.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                scenario.Project,
                scenario.Fixture.OutputKind,
                scenario.Intake,
                cases ? null : scenario.Node,
                scenario.Profile,
                scenario.ProfileVersion,
                RunNote: null,
                "evaluation",
                scenario.ProfileSource,
                ChecklistItemIds: cases ? scenario.Items : null),
            Token);
    }

    internal async Task<EvalRun> CompleteAsync(EvalScenario scenario, Guid generationId)
    {
        await using (var scope = _api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GenerationRunJob>().RunAsync(generationId, _org, Token);
        }

        var outcome = await _fixture.ScalarAsync<string>(
            _database.Name,
            $"""
            select concat_ws(' ', state, outcome_code, case when outcome_code = 'error' then error ->> 'code' end)
              from public.authoring_generation where id = '{generationId:D}'
            """);
        return new EvalRun(
            outcome.StartsWith("succeeded", StringComparison.Ordinal),
            outcome,
            await EntriesAsync(scenario),
            [.. Provider.SendsOf(scenario.Project).Select(send => send.Payload)]);
    }

    private async Task<List<EvalEntry>> EntriesAsync(EvalScenario scenario)
    {
        var sql = scenario.Fixture.OutputKind == "test_case"
            ? $"""
               select json_build_object('item_id', checklist_item_id, 'title', title, 'description', description,
                        'precondition', precondition, 'priority', priority, 'steps', steps->'steps')::text
                 from public.manual_test_case where project_id = '{scenario.Project:D}' order by id
               """
            : $"""
               select json_build_object('title', title, 'description', description, 'priority', priority)::text
                 from public.checklist_item where project_id = '{scenario.Project:D}' and source = 'ai' order by position
               """;
        var rows = await _fixture.ColumnAsync<string>(_database.Name, sql);
        return [.. rows.Select(row => Entry(row, scenario.Items))];
    }

    private static EvalEntry Entry(string row, IReadOnlyList<Guid> items)
    {
        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        int? item = root.TryGetProperty("item_id", out var id) && id.ValueKind == JsonValueKind.String
            ? items.ToList().IndexOf(id.GetGuid()) + 1
            : null;
        var steps = root.TryGetProperty("steps", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Select(step => new EvalStep(Text(step, "action") ?? "", Text(step, "expected") ?? "", Text(step, "data")))
                .ToList()
            : [];
        return new EvalEntry(
            item,
            Text(root, "title")!,
            Text(root, "description"),
            Text(root, "precondition"),
            Text(root, "priority")!,
            steps);
    }

    private static string? Text(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) ? value.GetString() : null;

    private static string ProfileDocument(string name, string locale, string style, string outputKind) =>
        JsonSerializer.Serialize(new
        {
            name,
            description = "",
            language = locale,
            style_instructions = style,
            allowed_output_kinds = new[] { outputKind },
        });

    private static string ProfileHash(string content)
    {
        using var document = JsonDocument.Parse(content);
        return RoleProfileDocument.Parse(document.RootElement, "/content").Document!.ContentHash(false);
    }

    /// <summary>The head version of one platform seed cell of the migrated database.</summary>
    internal static async Task<(Guid Id, int Version)> PlatformSeedAsync(
        PostgresTenancyFixture fixture, string database, string role, string outputKind, string locale)
    {
        var found = await fixture.ScalarAsync<string>(
            database,
            $"""
             select concat_ws(' ', id, seed_version) from public.role_prompt_template
              where seed_code = '{role}' and output_kind = '{outputKind}' and locale = '{locale}'
              order by seed_version desc limit 1
             """);
        var parts = found.Split(' ');
        return (Guid.Parse(parts[0]), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    // A role cell runs under the platform seed of the migrations; a requirement fixture under a neutral template.
    private async Task<(Guid Id, int Version)> SeedProfileAsync(EvalFixture fixture)
    {
        if (fixture.Role is { } role)
        {
            return await PlatformSeedAsync(_fixture, _database.Name, role, fixture.OutputKind, fixture.Locale);
        }

        var template = Guid.CreateVersion7();
        var content = ProfileDocument("Evaluation", fixture.Locale, "Be precise", fixture.OutputKind);
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            """
            insert into public.role_prompt_template
                (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values (@id, @code, 1, @kind, @locale, 'Write testable entries.', @content::jsonb, @hash, 'seed')
            """,
            ("id", template),
            ("code", "evalx" + Guid.NewGuid().ToString("N")[..20]),
            ("kind", fixture.OutputKind),
            ("locale", fixture.Locale),
            ("content", content),
            ("hash", ProfileHash(content)));
        await seed.CommitAsync();
        return (template, 1);
    }

    private async Task InsertSettingsAsync(TenantScope seed, Guid project, EvalFixture fixture)
    {
        var settings = fixture.Settings;
        await seed.ExecuteAsync(
            """
            insert into public.project_ai_settings
                (id, org_id, project_id, version_no, languages, coverage_strategy, priority_criterion_critical,
                 priority_criterion_high, priority_criterion_medium, priority_criterion_low, exclusion_rules,
                 step_detail, content_hash, author_membership_id)
            values (@id, @org, @project, 1, @languages, @coverage, @critical, @high, @medium, @low, @exclusion,
                    @detail, @hash, @membership)
            """,
            ("id", Guid.CreateVersion7()),
            ("org", _org),
            ("project", project),
            ("languages", Languages),
            ("coverage", settings.CoverageStrategy),
            ("critical", settings.PriorityCriteria["critical"]),
            ("high", settings.PriorityCriteria["high"]),
            ("medium", settings.PriorityCriteria["medium"]),
            ("low", settings.PriorityCriteria["low"]),
            ("exclusion", settings.ExclusionRules),
            ("detail", settings.StepDetail),
            ("hash", "sha256:" + new string('0', 64)),
            ("membership", _membership));
    }

    // A null provider leaves the workspace without AI consent, so the test gives it through the API.
    private async Task SeedTenantAsync(string? consentProvider)
    {
        var home = Guid.CreateVersion7();
        var owner = _fixture.OwnerConnectionString(_database.Name);
        await using (var seed = await TenantScope.BeginAsync(owner))
        {
            await seed.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@id, 'Evaluation', @slug)",
                ("id", _org),
                ("slug", Unique.Slug("eval")));
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org, 'Home', @slug)",
                ("id", home),
                ("org", _org),
                ("slug", Unique.Slug("home")));
            await seed.ExecuteAsync(
                """insert into public."user" (id, email) values (@id, @email)""",
                ("id", _user),
                ("email", $"eval-{_user:N}@example.test"));
            await seed.ExecuteAsync(
                """
                insert into public.membership (id, org_id, user_id, invited_email, status, created_at, updated_at, version)
                values (@id, @org, @user, @email, 'active', now(), now(), 1)
                """,
                ("id", _membership),
                ("org", _org),
                ("user", _user),
                ("email", $"eval-{_user:N}@example.test"));
            await seed.CommitAsync();
        }

        if (consentProvider is not null)
        {
            await HealingLlmOptInTestSupport.SeedActiveOptInAsync(owner, _org, consentProvider);
        }

        await HealingLlmCreditTestSupport.GrantAsync(_api.Services, _org, home);
    }
}
