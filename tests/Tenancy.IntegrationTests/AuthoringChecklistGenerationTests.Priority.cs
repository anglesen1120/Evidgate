using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The drafts' priority follows the settings version the start pinned, not a newer version saved before the run,
/// and an item whose text matches no criterion of its claimed level is stored as medium flagged.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    [Fact]
    public async Task Run_AfterNewerSettingsVersion_DraftsFollowThePinnedCriteria()
    {
        const string Answer = """
            {"items":[
              {"title":"Pinned critical phrase","description":null,"priority_evidence":"critical","requirement_refs":["r1"]},
              {"title":"Newer high phrase","description":null,"priority_evidence":"high","requirement_refs":["r2"]},
              {"title":"Unrelated wording","description":null,"priority_evidence":"low","requirement_refs":["r3"]}
            ]}
            """;
        await using var world = await SeedWorldAsync(spy => spy.Content = Answer);
        try
        {
            await SeedSettingsAsync(world, 1, critical: "Pinned critical phrase", high: "Pinned high phrase");
            var started = await StartAsync(world);
            started.IsSuccess.ShouldBeTrue();

            await SeedSettingsAsync(world, 2, critical: "Newer critical phrase", high: "Newer high phrase");
            await RunAsync(world, started.Value!.GenerationId);

            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and title = 'Pinned critical phrase' and priority = 'critical'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and title = 'Newer high phrase' and priority = 'medium'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and title = 'Unrelated wording' and priority = 'medium'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and priority in ('high', 'low')")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation g, jsonb_array_elements(g.output_refs) r where g.org_id = '{world.Org:D}' and (r ->> 'priority_flagged')::boolean")).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation g, jsonb_array_elements(g.output_refs) r join public.checklist_item i on i.org_id = g.org_id and i.id = (r ->> 'entity_id')::uuid where g.org_id = '{world.Org:D}' and (r ->> 'priority_flagged')::boolean and i.title = 'Pinned critical phrase'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and jsonb_array_length(output_refs) = 3")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
