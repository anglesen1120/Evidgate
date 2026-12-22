using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The accept route's refusals over HTTP: discarded, deleted and foreign references, shape errors, a non-succeeded run and a parallel accept race.</summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    [Fact]
    public async Task Accept_DiscardedDraft_Answers409InvalidTransition()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var retired = await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/projects/{world.Project:D}/authoring/checklist-items/{drafts[0].EntityId:D}",
                As(world),
                new { state = "retired", reason = "Not wanted" },
                NewKey(),
                $"\"{drafts[0].VersionNo}\"");
            retired.Status.ShouldBe(HttpStatusCode.OK);

            var answer = await AcceptAsync(world, client, id, version, [drafts[0]]);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.ErrorCode.ShouldBe("invalid_transition");
            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("retired");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
            (await DetailAsync(world, client, id)).Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_DeletedDraft_Answers409InvalidTransition()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var deleted = await client.SendAsync(
                HttpMethod.Delete,
                $"/v1/projects/{world.Project:D}/authoring/checklist-items/{drafts[0].EntityId:D}",
                As(world),
                null,
                NewKey(),
                $"\"{drafts[0].VersionNo}\"");
            ((int)deleted.Status).ShouldBeOneOf(200, 204);

            var answer = await AcceptAsync(world, client, id, version, [drafts[0]]);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.ErrorCode.ShouldBe("invalid_transition");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
            (await DetailAsync(world, client, id)).Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_ForeignRef_Answers422AndChangesNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var created = await client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{world.Project:D}/authoring/checklist-items",
                As(world),
                new { node_id = world.Node, title = "Manual item", priority = "high" },
                NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created);
            var foreign = new DraftRef(created.Id("item_id"), created.Body.GetProperty("version").GetInt32());

            var answer = await AcceptAsync(world, client, id, version, [foreign]);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("request_invalid");
            var detailEntry = answer.Body.GetProperty("error").GetProperty("details")[0];
            detailEntry.GetProperty("path").GetString().ShouldBe("/refs/0/entity_id");
            detailEntry.GetProperty("reason").GetString().ShouldBe("not_in_generation");

            (await ItemStateAsync(world, foreign.EntityId)).ShouldBe("active");
            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("draft");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_DuplicateRefs_Answers422()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var answer = await AcceptAsync(world, client, id, version, [drafts[0], drafts[0]]);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("request_invalid");
            answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString().ShouldBe("/refs/1/entity_id");
            answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString().ShouldBe("duplicate");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_NonSucceededGeneration_Answers409InvalidTransition()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var id = await CreateAsync(world, client);
            var queued = (await DetailAsync(world, client, id)).Body;
            queued.GetProperty("state").GetString().ShouldBe("queued");

            var answer = await AcceptAsync(
                world,
                client,
                id,
                queued.GetProperty("version").GetInt32(),
                [new DraftRef(Guid.CreateVersion7(), 1)]);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.ErrorCode.ShouldBe("invalid_transition");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_FailedGeneration_Answers409InvalidTransition()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = "{\"items\":[]}");
        try
        {
            using var client = world.Api.CreateClient();
            var id = await CreateAsync(world, client);
            await RunAsync(world, id);
            var failed = (await DetailAsync(world, client, id)).Body;
            failed.GetProperty("state").GetString().ShouldBe("failed");

            var answer = await AcceptAsync(
                world,
                client,
                id,
                failed.GetProperty("version").GetInt32(),
                [new DraftRef(Guid.CreateVersion7(), 1)]);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.ErrorCode.ShouldBe("invalid_transition");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_ReasonOutsideBounds_Answers422()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var tooLong = await AcceptAsync(world, client, id, version, [drafts[0]], reason: new string('r', 501));
            tooLong.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            tooLong.Body.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString().ShouldBe("/reason");
            tooLong.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString().ShouldBe("length_invalid");

            var blank = await AcceptAsync(world, client, id, version, [drafts[0]], reason: "   ");
            blank.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_TwoParallelAccepts_PublishOnce()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var first = AcceptAsync(world, client, id, version, [drafts[0]]);
            var second = AcceptAsync(world, client, id, version, [drafts[0]]);
            var answers = await Task.WhenAll(first, second);

            answers.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1);
            answers.Count(answer => answer.Status == HttpStatusCode.PreconditionFailed).ShouldBe(1);
            answers.Single(answer => answer.Status == HttpStatusCode.OK).Body.GetProperty("changed").GetBoolean().ShouldBeTrue();

            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("active");
            (await Fixture.ScalarAsync<int>(world.Database, $"select version from public.checklist_item where id = '{drafts[0].EntityId:D}'")).ShouldBe(drafts[0].VersionNo + 1);
            (await AcceptVersionsAsync(world, drafts[0].EntityId)).ShouldBe(1);
            (await AcceptAuditsAsync(world)).ShouldBe(1);
            (await DetailAsync(world, client, id)).Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
