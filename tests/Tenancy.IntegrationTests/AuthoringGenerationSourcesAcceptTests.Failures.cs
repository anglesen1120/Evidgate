using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGenerationSourcesAcceptTests
{
    private Task<int> LinkAuditCountAsync(World world, int requirementLinks, int bugLinks) =>
        CountAsync(
            world,
            string.Create(
                CultureInfo.InvariantCulture,
                $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.accept' and metadata ->> 'requirement_link_count' = '{requirementLinks}' and metadata ->> 'bug_link_count' = '{bugLinks}'"));

    [Fact]
    public async Task Accept_RequirementDeletedAfterTheRun_PublishesAndReportsTheSkippedLink()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1"]));
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var (id, _) = await CreateAsync(world, client, RequirementBody(world, requirement));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);

            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.requirement set deleted_at = now() where id = '{requirement:D}'");

            var accepted = await AcceptAsync(world, client, id, detail);
            accepted.Status.ShouldBe(HttpStatusCode.OK);
            accepted.Body.GetProperty("links_written").GetInt32().ShouldBe(0);
            accepted.Body.GetProperty("links_skipped").GetInt32().ShouldBe(1);
            (await LinkAuditCountAsync(world, requirementLinks: 0, bugLinks: 0)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_LinkInsertLockContention_AnswersUnavailableAndPublishesNothing()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1"]));
        var gate = "s744c_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var (id, _) = await CreateAsync(world, client, RequirementBody(world, requirement));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            var item = detail.GetProperty("output_refs")[0].GetProperty("entity_id").GetGuid();

            await Fixture.ExecuteAsync(
                world.Database,
                $"""
                create or replace function public.{gate}() returns trigger language plpgsql as $$
                begin
                  if new.org_id = '{world.Org:D}' then
                    raise exception 's744 lock timeout' using errcode = '55P03';
                  end if;
                  return new;
                end $$;
                create trigger {gate} before insert on public.requirement_link for each row execute function public.{gate}();
                """);

            var answer = await AcceptAsync(world, client, id, detail);
            answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await Fixture.ScalarAsync<string>(world.Database, $"select state from public.checklist_item where id = '{item:D}'"))
                .ShouldBe("draft");
        }
        finally
        {
            await DropTriggerAsync(world, gate);
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_ParentRetiredAfterAPartialAccept_NamesTheRequestIndexOfThePendingCase()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            world.Spy.Content = CasesAnswer(parent, 2);
            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);
            var refs = (await DetailAsync(world, client, id)).GetProperty("output_refs").EnumerateArray().ToArray();

            (await AcceptRefsAsync(world, client, id, await DetailAsync(world, client, id), refs[..1]))
                .Status.ShouldBe(HttpStatusCode.OK);
            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.checklist_item set state = 'retired' where id = '{parent:D}'");

            var answer = await AcceptRefsAsync(world, client, id, await DetailAsync(world, client, id), refs);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
            detail.GetProperty("path").GetString().ShouldBe("/refs/1/entity_id");
            detail.GetProperty("reason").GetString().ShouldBe("checklist_item_not_approved");
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static Task<ApiAnswer> AcceptRefsAsync(
        World world,
        HttpClient client,
        Guid generationId,
        JsonElement detail,
        IReadOnlyList<JsonElement> refs) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/generations/{generationId:D}/accept",
            As(world),
            new
            {
                refs = refs.Select(entry => new
                {
                    entity_kind = entry.GetProperty("entity_kind").GetString(),
                    entity_id = entry.GetProperty("entity_id").GetGuid(),
                    version_no = entry.GetProperty("version_no").GetInt32(),
                }).ToArray(),
            },
            NewKey(),
            $"\"{detail.GetProperty("version").GetInt32()}\"");
}
