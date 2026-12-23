using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Tenancy.IntegrationTests;

// Rebuild and translate start from drafts that exist, and the output limit of a call shows in the token hold.
internal sealed partial class GenerationEvalWorld
{
    // An id that goes to the model. The phone rule can read ten digits inside one as a number and mask it, which
    // changes the sent text and so the estimate a test compares the token hold with.
    private static Guid NewTargetId()
    {
        Guid id;
        do
        {
            id = Guid.CreateVersion7();
        }
        while (TenDigits().IsMatch(id.ToString("D")));

        return id;
    }

    [GeneratedRegex(@"[0-9](?:-?[0-9]){9}")]
    private static partial Regex TenDigits();

    /// <summary>Cases to rebuild or translate, one under each seeded item.</summary>
    internal async Task<IReadOnlyList<Guid>> SeedCasesAsync(EvalScenario scenario, IReadOnlyList<(string Title, string Steps)> cases)
    {
        // Sorted: a run reads its targets in id order, and ids made in one millisecond are not.
        var ids = cases.Select(_ => NewTargetId()).Order().ToList();
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        for (var index = 0; index < cases.Count; index++)
        {
            await seed.ExecuteAsync(
                """
                insert into public.manual_test_case
                    (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
                values (@id, @org, @project, @item, @code, @title, @steps::jsonb, 'medium', 'draft', 'ai')
                """,
                ("id", ids[index]),
                ("org", _org),
                ("project", scenario.Project),
                ("item", scenario.Items[index]),
                ("code", $"EVAL-{index + 1:000}"),
                ("title", cases[index].Title),
                ("steps", cases[index].Steps));
            await InsertVersionAsync(seed, scenario.Project, "manual_test_case", ids[index]);
        }

        await seed.CommitAsync();
        return ids;
    }

    // A rebuild removes the draft through the writer, which appends to the draft's history.
    private Task<int> InsertVersionAsync(TenantScope seed, Guid project, string kind, Guid entity) =>
        seed.ExecuteAsync(
            """
            insert into public.authoring_version
                (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind,
                 content, content_hash, source)
            values (@id, @org, @project, @kind, @entity, 1, @batch, 'create',
                    jsonb_build_object('state', 'draft'), 'sha256:' || repeat('a', 64), 'ai')
            """,
            ("id", Guid.CreateVersion7()),
            ("org", _org),
            ("project", project),
            ("kind", kind),
            ("entity", entity),
            ("batch", Guid.CreateVersion7()));

    /// <summary>A rebuild or translate of the scenario's items, or of <paramref name="cases"/>.</summary>
    internal async Task<Result<GenerationCreateResponse>> StartTargetedAsync(
        EvalScenario scenario, string action, IReadOnlyList<Guid>? cases)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<IRequestTenantContextSetter>().Publish(_org, scenario.Project);
        using var principal = services.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Member(_user));

        var rebuild = action == "rebuild";
        return await services.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                scenario.Project,
                action,
                IntakeId: null,
                FeatureNodeId: null,
                rebuild ? scenario.Profile : null,
                rebuild ? scenario.ProfileVersion : null,
                RunNote: null,
                "targeted",
                rebuild ? scenario.ProfileSource : null,
                ChecklistItemIds: cases is null ? scenario.Items : null,
                ManualCaseIds: cases,
                TargetLanguage: rebuild ? null : "en",
                ConfirmEdited: rebuild ? true : null),
            Token);
    }

    /// <summary>A daily token budget for the project, so the hold of a call is visible while it is in flight.</summary>
    internal async Task SeedTokenBudgetAsync(Guid project)
    {
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_database.Name));
        await seed.ExecuteAsync(
            """
            insert into public.healing_llm_budget
                (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens, used_cost, used_tokens)
            values (@id, @org, @project, 'daily', (now() at time zone 'utc')::date, 1000, 100000000, 0, 0)
            """,
            ("id", Guid.CreateVersion7()),
            ("org", _org),
            ("project", project));
        await seed.CommitAsync();
    }

    internal Task<int> HeldTokensAsync(Guid project) =>
        _fixture.ScalarAsync<int>(
            _database.Name,
            $"select used_tokens from public.healing_llm_budget where project_id = '{project:D}'");
}
