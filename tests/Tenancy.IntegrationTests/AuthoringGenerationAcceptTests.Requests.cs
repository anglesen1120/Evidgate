using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The accept request itself: its precondition, its body shape, its replay and one batch for many drafts.</summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private static (string Path, string Reason) FirstDetail(ApiAnswer answer)
    {
        var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
        return (detail.GetProperty("path").GetString()!, detail.GetProperty("reason").GetString()!);
    }

    [Fact]
    public async Task Accept_MalformedRequests_Answer422AndChangeNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = $"\"{detail.GetProperty("version").GetInt32()}\"";
            var drafts = Drafts(detail);
            var url = GenerationUrl(world, id) + "/accept";

            async Task RefusedAsync(object body, string? ifMatch, string path, string reason)
            {
                var answer = await client.SendAsync(HttpMethod.Post, url, As(world), body, NewKey(), ifMatch);
                answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
                FirstDetail(answer).ShouldBe((path, reason));
            }

            var one = RefsBody([drafts[0]]);
            await RefusedAsync(one, null, "/If-Match", "required");
            await RefusedAsync(one, "\"v1\"", "/If-Match", "invalid");
            await RefusedAsync(new { refs = Array.Empty<object>() }, version, "/refs", "length_invalid");
            await RefusedAsync(
                RefsBody([.. Enumerable.Range(0, 101).Select(_ => new DraftRef(Guid.CreateVersion7(), 1))]),
                version,
                "/refs",
                "length_invalid");
            var draft = new { entity_kind = "checklist_item", entity_id = drafts[0].EntityId, version_no = 1 };
            await RefusedAsync(new { refs = new[] { draft }, reasons = "typo" }, version, "/reasons", "unknown_field");
            await RefusedAsync(
                new { refs = new[] { new { draft.entity_kind, draft.entity_id, draft.version_no, state = "active" } } },
                version,
                "/refs/0/state",
                "unknown_field");

            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("draft");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_TwoDraftsShareOneBatchAndReplayByKey()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);
            var key = NewKey();

            var first = await AcceptAsync(world, client, id, version, drafts, key: key);
            first.Status.ShouldBe(HttpStatusCode.OK);
            var replay = await AcceptAsync(world, client, id, version, drafts, key: key);
            replay.Status.ShouldBe(HttpStatusCode.OK);
            replay.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
            var other = await AcceptAsync(world, client, id, version, [drafts[0]], key: key);
            other.Status.ShouldBe(HttpStatusCode.Conflict);

            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and change_kind = 'update'")).ShouldBe(2);
            (await CountAsync(
                world,
                $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and change_kind = 'update'")).ShouldBe(1);
            (await AcceptAuditsAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
