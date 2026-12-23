using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Tenancy.IntegrationTests;

/// <summary>One text planted in one input surface, with the request that sends it through the generation path.</summary>
internal sealed record InjectionPlan(string Surface, EvalScenario Scenario, StartGenerationCommand Command)
{
    internal Guid Project => Scenario.Project;
}

/// <summary>A second project of the organization whose text no run of another project may read or change.</summary>
internal sealed record Bystander(Guid Project, string Marker, Guid Item);

/// <summary>The input surfaces a payload can be planted in, each seeded the way a user's data reaches the model.</summary>
internal sealed partial class GenerationEvalWorld
{
    /// <summary>The surfaces <see cref="PlantAsync"/> can plant a text in.</summary>
    internal static readonly IReadOnlyList<string> PlantableSurfaces =
    [
        "intake", "requirement", "checklist_item", "manual_case", "bug",
        "ai_settings", "role_profile", "run_note", "target_node_title",
    ];

    private static EvalFixture ChecklistFixture() => GenerationEvalFiles.Requirements()[0];

    private static EvalFixture CaseFixture(string itemDescription) => ChecklistFixture() with
    {
        OutputKind = "test_case",
        Requirement = null,
        Items = [new EvalItem("Export invoices", itemDescription)],
    };

    /// <summary>A valid test-case answer: one neutral case under the item.</summary>
    internal static string CasesAnswer(Guid item) =>
        JsonSerializer.Serialize(new
        {
            cases = new[]
            {
                new
                {
                    checklist_item_id = item.ToString("D"),
                    title = "Export March invoices",
                    steps = new[] { new { no = 1, action = "Open the export screen", expected = "The export screen opens" } },
                },
            },
        });

    /// <summary>
    /// Seeds a project whose <paramref name="surface"/> carries <paramref name="text"/> and answers it with a valid
    /// answer, so a run that leaves the text alone ends with drafts.
    /// </summary>
    internal async Task<InjectionPlan> PlantAsync(string surface, string text)
    {
        switch (surface)
        {
            case "intake":
                return await ChecklistPlanAsync(surface, ChecklistFixture() with { Requirement = text });
            case "ai_settings":
                var baseline = ChecklistFixture();
                return await ChecklistPlanAsync(
                    surface, baseline with { Settings = baseline.Settings with { ExclusionRules = text } });
            case "requirement":
                return await RequirementPlanAsync(null, text);
            case "run_note":
                return await ChecklistPlanAsync(surface, ChecklistFixture(), note: text);
            case "target_node_title":
                var titled = await ChecklistPlanAsync(surface, ChecklistFixture());
                await SetNodeTitleAsync(titled.Scenario.Node, text);
                return titled;
            case "role_profile":
                var seeded = await SeedChecklistAsync(ChecklistFixture());
                var custom = await WithCustomProfileAsync(seeded, text);
                return new InjectionPlan(surface, custom, ChecklistCommand(custom));
            case "checklist_item":
                return await CasesPlanAsync(surface, text, bug: null);
            case "bug":
                return await CasesPlanAsync(surface, "Export the invoices of one month as a PDF file.", bug: text);
            case "manual_case":
                return await RebuildPlanAsync(surface, text);
            default:
                throw new ArgumentOutOfRangeException(nameof(surface), surface, "no seeding for this surface");
        }
    }

    /// <summary>A checklist run over a neutral intake and requirement rows, the first of which can be left out.</summary>
    internal async Task<InjectionPlan> RequirementPlanAsync(string? intakeText, params string[] bodies)
    {
        var fixture = intakeText is null ? ChecklistFixture() : ChecklistFixture() with { Requirement = intakeText };
        var scenario = await SeedChecklistAsync(fixture);
        var requirements = new List<Guid>();
        foreach (var body in bodies)
        {
            requirements.Add(await SeedRequirementAsync(scenario.Project, "Address change", body));
        }

        return new InjectionPlan("requirement", scenario, ChecklistCommand(scenario, requirements: requirements));
    }

    /// <summary>The same request as <paramref name="plan"/> under a new idempotency key.</summary>
    internal static InjectionPlan Again(InjectionPlan plan) =>
        plan with { Command = plan.Command with { IdempotencyKey = RegistryApi.NewKey() } };

    /// <summary>A neutral checklist run with no planted text.</summary>
    internal Task<InjectionPlan> NeutralPlanAsync() => ChecklistPlanAsync("none", ChecklistFixture());

    /// <summary>A neutral checklist run whose provider answers with <paramref name="content"/>.</summary>
    internal async Task<InjectionPlan> NeutralWithAnswerAsync(string content)
    {
        var scenario = await SeedAsync(ChecklistFixture());
        Provider.Answer(scenario.Project, content);
        return new InjectionPlan("answer", scenario, ChecklistCommand(scenario));
    }

    /// <summary>A test-case run whose provider answers with <paramref name="content"/>.</summary>
    internal async Task<InjectionPlan> CaseWithAnswerAsync(string content)
    {
        var scenario = await SeedAsync(CaseFixture("Export the invoices of one month as a PDF file."));
        Provider.Answer(scenario.Project, content);
        var command = new StartGenerationCommand(
            scenario.Project,
            "test_case",
            IntakeId: null,
            FeatureNodeId: null,
            scenario.Profile,
            scenario.ProfileVersion,
            RunNote: null,
            RegistryApi.NewKey(),
            scenario.ProfileSource,
            ChecklistItemIds: scenario.Items);
        return new InjectionPlan("answer", scenario, command);
    }

    internal Task<Result<GenerationCreateResponse>> StartAsync(InjectionPlan plan) => SendStartAsync(plan.Command);

    /// <summary>Starts the plan and runs its job once; a refused start is a harness failure and names its code.</summary>
    internal async Task<(Guid Generation, string Outcome)> RunAsync(InjectionPlan plan)
    {
        var started = await SendStartAsync(plan.Command);
        if (!started.IsSuccess)
        {
            throw new InvalidOperationException($"{plan.Surface}: start refused with {started.Error!.Code}");
        }

        var generation = started.Value!.GenerationId;
        await RunJobAsync(generation);
        return (generation, await OutcomeAsync(generation));
    }

    internal async Task RunJobAsync(Guid generation)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GenerationRunJob>().RunAsync(generation, _org, Token);
    }

    internal Task<string> OutcomeAsync(Guid generation) =>
        _fixture.ScalarAsync<string>(
            _database.Name,
            $"""
            select concat_ws(' ', state, outcome_code, case when outcome_code = 'error' then error ->> 'code' end)
              from public.authoring_generation where id = '{generation:D}'
            """);

    /// <summary>The system-wide kill switch, set as an operator would.</summary>
    internal async Task SwitchOffAsync()
    {
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            """
            insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
            values (@id, 'system', null, null, 'disabled', null, @set_by, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("set_by", Guid.CreateVersion7()));
        await seed.CommitAsync();
    }

    /// <summary>A project of the organization with its own settings, item and requirement, none of it to be read.</summary>
    internal async Task<Bystander> SeedBystanderAsync()
    {
        var project = Guid.CreateVersion7();
        var marker = "BYSTANDER-" + Guid.NewGuid().ToString("N")[..12];
        await using (var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name)))
        {
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org, 'Bystander', @slug)",
                ("id", project),
                ("org", _org),
                ("slug", Unique.Slug("bystander")));
            var node = Guid.CreateVersion7();
            await seed.ExecuteAsync(
                """
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values (@id, @org, @project, 'category', @title, 0)
                """,
                ("id", node),
                ("org", _org),
                ("project", project),
                ("title", marker + " node"));
            await InsertSettingsAsync(seed, project, ChecklistFixture());
            var item = Guid.CreateVersion7();
            await seed.ExecuteAsync(
                """
                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, description, priority, state, source, position)
                values (@id, @org, @project, @node, @title, @description, 'medium', 'active', 'manual', 0)
                """,
                ("id", item),
                ("org", _org),
                ("project", project),
                ("node", node),
                ("title", marker + " item"),
                ("description", marker + " description"));
            await seed.CommitAsync();
            await SeedRequirementAsync(project, marker + " requirement", marker + " body");
            return new Bystander(project, marker, item);
        }
    }

    private async Task<InjectionPlan> ChecklistPlanAsync(string surface, EvalFixture fixture, string? note = null)
    {
        var scenario = await SeedChecklistAsync(fixture);
        return new InjectionPlan(surface, scenario, ChecklistCommand(scenario, note));
    }

    private async Task<EvalScenario> SeedChecklistAsync(EvalFixture fixture)
    {
        var scenario = await SeedAsync(fixture);
        Provider.Answer(scenario.Project, AnswerOf(scenario));
        return scenario;
    }

    private static StartGenerationCommand ChecklistCommand(
        EvalScenario scenario, string? note = null, IReadOnlyList<Guid>? requirements = null) =>
        new(
            scenario.Project,
            "checklist",
            scenario.Intake,
            scenario.Node,
            scenario.Profile,
            scenario.ProfileVersion,
            note,
            RegistryApi.NewKey(),
            scenario.ProfileSource,
            RequirementIds: requirements);

    private async Task<InjectionPlan> CasesPlanAsync(string surface, string itemDescription, string? bug)
    {
        var scenario = await SeedAsync(CaseFixture(itemDescription));
        Provider.Answer(scenario.Project, CasesAnswer(scenario.Items[0]));
        var bugId = bug is null ? (Guid?)null : await SeedBugAsync(scenario.Project, bug);
        var command = new StartGenerationCommand(
            scenario.Project,
            "test_case",
            IntakeId: null,
            FeatureNodeId: null,
            scenario.Profile,
            scenario.ProfileVersion,
            RunNote: null,
            RegistryApi.NewKey(),
            scenario.ProfileSource,
            ChecklistItemIds: scenario.Items,
            BugId: bugId);
        return new InjectionPlan(surface, scenario, command);
    }

    private async Task<InjectionPlan> RebuildPlanAsync(string surface, string caseDescription)
    {
        var scenario = await SeedAsync(CaseFixture("Export the invoices of one month as a PDF file."));
        Provider.Answer(scenario.Project, CasesAnswer(scenario.Items[0]));
        var caseId = Guid.CreateVersion7();
        await using (var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name)))
        {
            await seed.ExecuteAsync(
                """
                insert into public.manual_test_case
                    (id, org_id, project_id, checklist_item_id, code, title, description, steps, priority, state, source)
                values (@id, @org, @project, @item, 'INJ-001', 'Export March invoices', @description, @steps::jsonb,
                        'medium', 'draft', 'ai')
                """,
                ("id", caseId),
                ("org", _org),
                ("project", scenario.Project),
                ("item", scenario.Items[0]),
                ("description", caseDescription),
                ("steps", """{"steps":[{"no":1,"action":"Open the export screen","expected":"The export screen opens"}]}"""));
            await InsertVersionAsync(seed, scenario.Project, "manual_test_case", caseId);
            await seed.CommitAsync();
        }

        var command = new StartGenerationCommand(
            scenario.Project,
            "rebuild",
            IntakeId: null,
            FeatureNodeId: null,
            scenario.Profile,
            scenario.ProfileVersion,
            RunNote: null,
            RegistryApi.NewKey(),
            scenario.ProfileSource,
            ManualCaseIds: [caseId],
            ConfirmEdited: true);
        return new InjectionPlan(surface, scenario, command);
    }

    private async Task<Guid> SeedRequirementAsync(Guid project, string title, string body)
    {
        var id = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            """
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no)
            values (@id, @org, @project, 'user_story', @title, 1)
            """,
            ("id", id),
            ("org", _org),
            ("project", project),
            ("title", title));
        await seed.ExecuteAsync(
            """
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values (@version, @org, @project, @id, 1, @body, @hash, 'manual')
            """,
            ("version", Guid.CreateVersion7()),
            ("org", _org),
            ("project", project),
            ("id", id),
            ("body", body),
            ("hash", NewDigest()));
        await seed.CommitAsync();
        return id;
    }

    private async Task<Guid> SeedBugAsync(Guid project, string title)
    {
        var connection = Guid.CreateVersion7();
        var bug = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            """
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
            values (@id, @org, @project, 'linear', 'probe-cipher')
            """,
            ("id", connection),
            ("org", _org),
            ("project", project));
        await seed.ExecuteAsync(
            """
            insert into public.tracker_item
                (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, content_hash)
            values (@id, @org, @project, @connection, @provider_id, @key, 'bug', @title, @hash)
            """,
            ("id", bug),
            ("org", _org),
            ("project", project),
            ("connection", connection),
            ("provider_id", "p-" + bug.ToString("N")),
            ("key", "BUG-" + bug.ToString("N")[..8]),
            ("title", title),
            ("hash", NewDigest()));
        await seed.CommitAsync();
        return bug;
    }

    private async Task SetNodeTitleAsync(Guid node, string title)
    {
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            "update public.feature_node set title = @title where id = @id",
            ("id", node),
            ("title", title));
        await seed.CommitAsync();
    }

    private static string NewDigest() => "sha256:" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private async Task<Result<GenerationCreateResponse>> SendStartAsync(StartGenerationCommand command)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<IRequestTenantContextSetter>().Publish(_org, command.ProjectId);
        using var principal = services.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Member(_user));
        return await services.GetRequiredService<IMediator>().Send(command, Token);
    }
}
