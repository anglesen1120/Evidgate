using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Test case generation under checklist items and the accept of its drafts, against a real PostgreSQL.</summary>
[Trait("Category", "Docker")]
public sealed class AuthoringTestCaseGenerationTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    [Fact]
    public async Task DraftsUnderItems()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var total = await SeedItemAsync(world, "Total matches cart");
            var badge = await SeedItemAsync(world, "Badge count", state: "draft");
            // A step number written with a decimal point is still the integer the schema asks for.
            world.Spy.Content = CaseAnswer(total, total, badge).Replace("\"no\":1,", "\"no\":1.0,", StringComparison.Ordinal);

            var started = await StartCasesAsync(world, template, [total, badge], "key-1");
            started.IsSuccess.ShouldBeTrue();
            await RunAsync(world, started.Value!.GenerationId);

            (await RunStateAsync(world, started.Value.GenerationId)).ShouldBe("succeeded ok 500 false false");
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where checklist_item_id = '{total:D}' and state = 'draft' and source = 'ai'")).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where checklist_item_id = '{badge:D}' and state = 'draft' and source = 'ai'")).ShouldBe(1);
            (await CountAsync(world, $"select count(distinct code)::int from public.manual_test_case where org_id = '{world.Org:D}'")).ShouldBe(3);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where org_id = '{world.Org:D}' and steps -> 'steps' -> 0 ->> 'expected' = ''")).ShouldBe(3);
            (await CountAsync(world, $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id = '{started.Value.GenerationId:D}'")).ShouldBe(1);

            var again = await StartCasesAsync(world, template, [badge, total], "key-2");
            again.Value!.CacheHit.ShouldBeTrue();
            await RunAsync(world, again.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await RunStateAsync(world, again.Value.GenerationId)).ShouldBe("succeeded cache_hit 0 true true");
            (await CasesAsync(world)).ShouldBe(6);

            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.checklist_item set title = 'Total includes tax' where id = '{total:D}'");
            (await StartCasesAsync(world, template, [total, badge], "key-3")).Value!.CacheHit.ShouldBeFalse();
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task ApprovedCaseUntouched()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var item = await SeedItemAsync(world, "Total matches cart");
            var approved = Guid.CreateVersion7();
            await Fixture.ExecuteAsync(
                world.Database,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $$"""
                    insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
                    values ('{{approved:D}}', '{{world.Org:D}}', '{{world.Project:D}}', '{{item:D}}', 'OLD-001', 'Kept',
                            '{"steps":[{"no":1,"action":"a","expected":"b"}]}'::jsonb, 'high', 'approved', 'manual');
                    """));
            var before = await CaseRowAsync(world, approved);
            world.Spy.Content = CaseAnswer(item);

            var started = await StartCasesAsync(world, template, [item], "key-1");
            await RunAsync(world, started.Value!.GenerationId);

            (await CaseRowAsync(world, approved)).ShouldBe(before);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where checklist_item_id = '{item:D}' and state = 'draft'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("eleven", "too_many_items")]
    [InlineData("deleted", "checklist_item_not_found")]
    [InlineData("foreign", "checklist_item_not_found")]
    [InlineData("retired", "checklist_item_retired")]
    public async Task BadItemsAreRefusedBeforeAnything(string bad, string reason)
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var live = await SeedItemAsync(world, "Live");
            var items = new List<Guid> { live };
            switch (bad)
            {
                case "eleven":
                    for (var index = 0; index < 10; index++)
                    {
                        items.Add(await SeedItemAsync(world, string.Create(CultureInfo.InvariantCulture, $"Item {index}")));
                    }

                    break;
                case "deleted":
                    items.Add(await SeedItemAsync(world, "Gone", deleted: true));
                    break;
                case "foreign":
                    var (project, node) = await SeedOtherProjectAsync(world);
                    items.Add(await SeedItemAsync(world, "Theirs", project: project, node: node));
                    break;
                default:
                    items.Add(await SeedItemAsync(world, "Old", state: "retired"));
                    break;
            }

            var refused = await StartCasesAsync(world, template, items, "key-1");

            refused.Error!.Status.ShouldBe(422);
            refused.Error.Details![0].Reason.ShouldBe(reason);
            (await GenerationsAsync(world)).ShouldBe(0);
            (await OutboxAsync(world)).ShouldBe(0);
            (await CasesAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("unrequested")]
    [InlineData("uncovered")]
    [InlineData("broken_step")]
    public async Task BadAnswerWritesNoCase(string bad)
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var first = await SeedItemAsync(world, "First");
            var second = await SeedItemAsync(world, "Second");
            var other = await SeedItemAsync(world, "Not asked");
            world.Spy.Content = bad switch
            {
                "unrequested" => CaseAnswer(first, second, other),
                "uncovered" => CaseAnswer(first),
                _ => CaseAnswer(first, second).Replace("\"Open the cart\"", "\"   \"", StringComparison.Ordinal),
            };

            var started = await StartCasesAsync(world, template, [first, second], "key-1");
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await CasesAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation_cache where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'llm_schema_violation'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task TenItemsAreTakenInOneBatch()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var items = new List<Guid>();
            for (var index = 0; index < 10; index++)
            {
                items.Add(await SeedItemAsync(world, string.Create(CultureInfo.InvariantCulture, $"Item {index}")));
            }

            world.Spy.Content = CaseAnswer([.. items]);
            var started = await StartCasesAsync(world, template, [.. items], "key-1");
            await RunAsync(world, started.Value!.GenerationId);

            (await CountAsync(world, $"select count(distinct checklist_item_id)::int from public.manual_test_case where org_id = '{world.Org:D}'")).ShouldBe(10);
            (await CountAsync(world, $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task QueuedHitAfterItsItemRetiredWritesNoCase()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var item = await SeedItemAsync(world, "One");
            world.Spy.Content = CaseAnswer(item);
            var first = await StartCasesAsync(world, template, [item], "key-1");
            await RunAsync(world, first.Value!.GenerationId);
            var second = await StartCasesAsync(world, template, [item], "key-2");
            second.Value!.CacheHit.ShouldBeTrue();

            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.checklist_item set state = 'retired' where id = '{item:D}'");
            await RunAsync(world, second.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await RunStateAsync(world, second.Value.GenerationId)).ShouldBe("failed error 0 false true");
            (await CasesAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation_cache where org_id = '{world.Org:D}' and hits = 0")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task AcceptPublishesCasesAndAStaleDraftRefusesAll()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var template = await SeedTestCaseTemplateAsync(world);
            var item = await SeedItemAsync(world, "Total matches cart");
            world.Spy.Content = CaseAnswer(item, item);
            var started = await StartCasesAsync(world, template, [item], "key-1");
            await RunAsync(world, started.Value!.GenerationId);
            using var client = world.Api.CreateClient();
            var url = $"/v1/projects/{world.Project:D}/authoring/generations/{started.Value.GenerationId:D}";
            var detail = await client.SendAsync(HttpMethod.Get, url, As(world));
            var version = detail.Body.GetProperty("version").GetInt32();
            var refs = detail.Body.GetProperty("output_refs").EnumerateArray()
                .Select(entry => new
                {
                    entity_kind = entry.GetProperty("entity_kind").GetString(),
                    entity_id = entry.GetProperty("entity_id").GetGuid(),
                    version_no = entry.GetProperty("version_no").GetInt32(),
                })
                .ToArray();
            refs.Select(reference => reference.entity_kind).ShouldBe(["manual_test_case", "manual_test_case"]);

            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.manual_test_case set version = version + 1 where id = '{refs[1].entity_id:D}'");
            var stale = await client.SendAsync(HttpMethod.Post, url + "/accept", As(world), new { refs }, NewKey(), $"\"{version}\"");
            stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where org_id = '{world.Org:D}' and state = 'draft'")).ShouldBe(2);

            var fresh = new[] { refs[0] };
            var accepted = await client.SendAsync(HttpMethod.Post, url + "/accept", As(world), new { refs = fresh }, NewKey(), $"\"{version}\"");
            accepted.Status.ShouldBe(HttpStatusCode.OK);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where id = '{refs[0].entity_id:D}' and state = 'approved'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where entity_id = '{refs[0].entity_id:D}' and change_kind = 'update' and content ->> 'state' = 'approved'")).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private Task<string> CaseRowAsync(World world, Guid caseId) =>
        Fixture.ScalarAsync<string>(world.Database, $"select c::text from public.manual_test_case c where id = '{caseId:D}'");
}
