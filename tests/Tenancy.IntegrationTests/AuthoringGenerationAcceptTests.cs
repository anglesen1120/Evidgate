using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The accept route end to end over HTTP with the recording gateway: a ready intake, a created and run generation, its
/// detail read, then accepting some or all of its drafts. Every refusal leaves the item and generation rows untouched.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private sealed record DraftRef(Guid EntityId, int VersionNo);

    private static Action<HttpRequestHeaders> As(World world) =>
        TenancyApiFactory.Caller(org: world.Org, user: world.User);

    private static string GenerationUrl(World world, Guid generationId) =>
        $"/v1/projects/{world.Project:D}/authoring/generations/{generationId:D}";

    private static async Task<Guid> CreateAsync(World world, HttpClient client)
    {
        var created = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/generations",
            As(world),
            new
            {
                action = "checklist",
                intake_id = world.Intake,
                feature_node_id = world.Node,
                role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
            },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Accepted);
        return created.Id("generation_id");
    }

    private static async Task<(Guid Id, JsonElement Detail)> StartAndRunAsync(World world, HttpClient client)
    {
        var id = await CreateAsync(world, client);
        await RunAsync(world, id);
        var detail = await DetailAsync(world, client, id);
        detail.Status.ShouldBe(HttpStatusCode.OK);
        detail.Text("state").ShouldBe("succeeded");
        return (id, detail.Body);
    }

    private static Task<ApiAnswer> DetailAsync(World world, HttpClient client, Guid generationId) =>
        client.SendAsync(HttpMethod.Get, GenerationUrl(world, generationId), As(world));

    private static List<DraftRef> Drafts(JsonElement detail) =>
        [.. detail.GetProperty("output_refs").EnumerateArray().Select(entry =>
            new DraftRef(entry.GetProperty("entity_id").GetGuid(), entry.GetProperty("version_no").GetInt32()))];

    private static object RefsBody(IReadOnlyList<DraftRef> refs, string? reason = null)
    {
        var array = refs.Select(refItem => new
        {
            entity_kind = "checklist_item",
            entity_id = refItem.EntityId,
            version_no = refItem.VersionNo,
        }).ToArray();

        if (reason is null)
        {
            return new { refs = array };
        }

        return new { refs = array, reason };
    }

    private static Task<ApiAnswer> AcceptAsync(
        World world,
        HttpClient client,
        Guid generationId,
        int version,
        IReadOnlyList<DraftRef> refs,
        string? reason = null,
        string? key = null) =>
        client.SendAsync(
            HttpMethod.Post,
            GenerationUrl(world, generationId) + "/accept",
            As(world),
            RefsBody(refs, reason),
            key ?? NewKey(),
            $"\"{version}\"");

    private async Task<int> AcceptAuditsAsync(World world) =>
        await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.accept'");

    private async Task<string?> ItemStateAsync(World world, Guid itemId) =>
        await fixture.ScalarAsync<string>(world.Database, $"select state from public.checklist_item where id = '{itemId:D}'");

    private async Task<int> AcceptVersionsAsync(World world, Guid itemId) =>
        await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and entity_id = '{itemId:D}' and change_kind = 'update'");

    [Fact]
    public async Task Accept_PublishesChosenDraftInOneBatchAndKeepsTheRestDraft()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);
            drafts.Count.ShouldBe(2);
            detail.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);

            var answer = await AcceptAsync(world, client, id, version, [drafts[0]], reason: "Ready for the checklist");
            answer.Status.ShouldBe(HttpStatusCode.OK);
            answer.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
            var accepted = answer.Body.GetProperty("accepted");
            accepted.GetArrayLength().ShouldBe(1);
            accepted[0].GetProperty("entity_kind").GetString().ShouldBe("checklist_item");
            accepted[0].GetProperty("entity_id").GetGuid().ShouldBe(drafts[0].EntityId);
            accepted[0].GetProperty("version_no").GetInt32().ShouldBe(2);
            accepted[0].GetProperty("version_id").GetGuid().ShouldNotBe(Guid.Empty);

            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("active");
            (await ItemStateAsync(world, drafts[1].EntityId)).ShouldBe("draft");
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and entity_id = '{drafts[0].EntityId:D}' "
                + "and change_kind = 'update' and content ->> 'state' = 'active' and reason = 'Ready for the checklist'")).ShouldBe(1);
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and batch_id = "
                + $"(select batch_id from public.authoring_version where org_id = '{world.Org:D}' and entity_id = '{drafts[0].EntityId:D}' and change_kind = 'update')")).ShouldBe(1);
            (await fixture.ScalarAsync<string>(
                world.Database,
                $"select concat_ws('|', accepted_at is not null, accepted_by = '{world.Membership:D}', jsonb_array_length(accepted_refs), version = {version + 1}) "
                + $"from public.authoring_generation where id = '{id:D}'")).ShouldBe("true|true|1|true");

            (await AcceptAuditsAsync(world)).ShouldBe(1);
            (await CountAsync(
                world,
                $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.accept' and metadata ->> 'count' = '1'")).ShouldBe(1);
            (await CountAsync(
                world,
                $"select count(*)::int from public.audit_log a where a.org_id = '{world.Org:D}' and a.action = 'authoring.generation.accept' and a::text like '%Ready for the checklist%'")).ShouldBe(0);
            world.Logs.Messages.ShouldNotContain(message => message.Contains("Ready for the checklist", StringComparison.Ordinal));

            var after = await DetailAsync(world, client, id);
            after.Body.GetProperty("version").GetInt32().ShouldBe(version + 1);
            after.Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_SecondPartialExtendsAcceptedRefsAndKeepsFirstTime()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            (await AcceptAsync(world, client, id, version, [drafts[0]])).Status.ShouldBe(HttpStatusCode.OK);
            var first = (await DetailAsync(world, client, id)).Body;
            var firstAt = await fixture.ScalarAsync<string>(
                world.Database,
                $"select accepted_at::text || '|' || accepted_by::text from public.authoring_generation where id = '{id:D}'");

            var second = await AcceptAsync(world, client, id, first.GetProperty("version").GetInt32(), [drafts[1]]);
            second.Status.ShouldBe(HttpStatusCode.OK);
            second.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();

            var final = (await DetailAsync(world, client, id)).Body;
            final.GetProperty("accepted_refs").GetArrayLength().ShouldBe(2);
            (await fixture.ScalarAsync<string>(
                world.Database,
                $"select accepted_at::text || '|' || accepted_by::text from public.authoring_generation where id = '{id:D}'")).ShouldBe(firstAt);
            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("active");
            (await ItemStateAsync(world, drafts[1].EntityId)).ShouldBe("active");
            (await AcceptAuditsAsync(world)).ShouldBe(2);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_AlreadyAccepted_AnswersChangedFalseAndWritesNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            (await AcceptAsync(world, client, id, version, [drafts[0]])).Status.ShouldBe(HttpStatusCode.OK);
            var afterFirst = (await DetailAsync(world, client, id)).Body;
            var generationVersion = afterFirst.GetProperty("version").GetInt32();
            var itemVersion = await fixture.ScalarAsync<int>(world.Database, $"select version from public.checklist_item where id = '{drafts[0].EntityId:D}'");
            var auditCount = await AcceptAuditsAsync(world);
            var versionRows = await AcceptVersionsAsync(world, drafts[0].EntityId);

            var repeat = await AcceptAsync(world, client, id, generationVersion, [drafts[0]]);
            repeat.Status.ShouldBe(HttpStatusCode.OK);
            repeat.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
            repeat.Body.GetProperty("accepted").GetArrayLength().ShouldBe(1);

            (await DetailAsync(world, client, id)).Body.GetProperty("version").GetInt32().ShouldBe(generationVersion);
            (await fixture.ScalarAsync<int>(world.Database, $"select version from public.checklist_item where id = '{drafts[0].EntityId:D}'")).ShouldBe(itemVersion);
            (await AcceptAuditsAsync(world)).ShouldBe(auditCount);
            (await AcceptVersionsAsync(world, drafts[0].EntityId)).ShouldBe(versionRows);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_StaleGenerationVersion_Answers412AndChangesNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var answer = await AcceptAsync(world, client, id, version - 1, [drafts[0]]);
            answer.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
            answer.ErrorCode.ShouldBe("precondition_failed");
            answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ToList()
                .ShouldContain(detailItem => detailItem.GetProperty("path").GetString() == "/version"
                    && detailItem.GetProperty("reason").GetString() == version.ToString(System.Globalization.CultureInfo.InvariantCulture));

            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("draft");
            (await AcceptVersionsAsync(world, drafts[0].EntityId)).ShouldBe(0);
            (await AcceptAuditsAsync(world)).ShouldBe(0);
            (await DetailAsync(world, client, id)).Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_StaleDraftVersion_Answers412ForTheWholeCallAndChangesNothing()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var drafts = Drafts(detail);

            var edited = await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/projects/{world.Project:D}/authoring/checklist-items/{drafts[0].EntityId:D}",
                As(world),
                new { title = "Revised draft title" },
                NewKey(),
                $"\"{drafts[0].VersionNo}\"");
            edited.Status.ShouldBe(HttpStatusCode.OK);

            var stale = await AcceptAsync(world, client, id, version, drafts);
            stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
            stale.ErrorCode.ShouldBe("precondition_failed");
            var details = stale.Body.GetProperty("error").GetProperty("details").EnumerateArray().ToList();
            details.ShouldContain(detailItem => detailItem.GetProperty("path").GetString() == "/refs/0/version_no"
                && detailItem.GetProperty("reason").GetString() == "stale");
            details.ShouldContain(detailItem => detailItem.GetProperty("path").GetString() == "/refs/0/current_version_no"
                && detailItem.GetProperty("reason").GetString() == (drafts[0].VersionNo + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("draft");
            (await ItemStateAsync(world, drafts[1].EntityId)).ShouldBe("draft");
            (await AcceptAuditsAsync(world)).ShouldBe(0);
            (await DetailAsync(world, client, id)).Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);

            var fresh = await AcceptAsync(
                world,
                client,
                id,
                version,
                [drafts[0] with { VersionNo = drafts[0].VersionNo + 1 }, drafts[1]]);
            fresh.Status.ShouldBe(HttpStatusCode.OK);
            fresh.Body.GetProperty("accepted").GetArrayLength().ShouldBe(2);
            (await ItemStateAsync(world, drafts[0].EntityId)).ShouldBe("active");
            (await ItemStateAsync(world, drafts[1].EntityId)).ShouldBe("active");
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
