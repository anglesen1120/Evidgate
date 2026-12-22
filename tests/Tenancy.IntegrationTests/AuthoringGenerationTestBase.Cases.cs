using System.Globalization;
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

/// <summary>The seeds and drivers of test case generation.</summary>
public abstract partial class AuthoringGenerationTestBase
{
    private protected static async Task<Result<GenerationCreateResponse>> StartCasesAsync(
        World world,
        Guid template,
        IReadOnlyList<Guid> items,
        string key)
    {
        await using var scope = world.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>().Publish(world.Org, world.Project);
        using var principal = provider.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.Member(world.User));

        return await provider.GetRequiredService<IMediator>().Send(
            new StartGenerationCommand(
                world.Project,
                "test_case",
                IntakeId: null,
                FeatureNodeId: null,
                template,
                RoleProfileVersionNo: 1,
                RunNote: null,
                key,
                RoleProfilePin.SeedSource,
                ChecklistItemIds: items),
            Token);
    }

    /// <summary>A live checklist item under the world's node, or under another project's.</summary>
    private protected async Task<Guid> SeedItemAsync(
        World world,
        string title,
        string state = "active",
        Guid? project = null,
        Guid? node = null,
        bool deleted = false)
    {
        var id = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position, deleted_at)
                select '{id:D}', '{world.Org:D}', '{project ?? world.Project:D}', '{node ?? world.Node:D}', '{title}', 'medium',
                       '{state}', 'manual', count(*)::int, {(deleted ? "now()" : "null")}
                  from public.checklist_item where feature_node_id = '{node ?? world.Node:D}';
                """));
        return id;
    }

    /// <summary>A second project of the world's organization with one category node.</summary>
    private protected async Task<(Guid Project, Guid Node)> SeedOtherProjectAsync(World world)
    {
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.project (id, org_id, name, slug) values ('{project:D}', '{world.Org:D}', 'Q', '{Unique.Slug("q")}');
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values ('{node:D}', '{world.Org:D}', '{project:D}', 'category', 'Other', 0);
                """));
        return (project, node);
    }

    /// <summary>A model answer with one one-step case under each named item, in order.</summary>
    private protected static string CaseAnswer(params Guid[] items) =>
        JsonSerializer.Serialize(new
        {
            cases = items.Select((item, index) => new
            {
                checklist_item_id = item.ToString("D", CultureInfo.InvariantCulture),
                title = string.Create(CultureInfo.InvariantCulture, $"Case {index + 1}"),
                steps = new[] { new { no = 1, action = "Open the cart", expected = string.Empty } },
            }),
        });

    private protected async Task<int> CasesAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.manual_test_case where org_id = '{world.Org:D}'");

    private protected Task<string> RunStateAsync(World world, Guid generationId) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select concat_ws(' ', state, outcome_code, cost_micro, cache_hit::text, (ai_run_id is null)::text) from public.authoring_generation where id = '{generationId:D}'");
}
