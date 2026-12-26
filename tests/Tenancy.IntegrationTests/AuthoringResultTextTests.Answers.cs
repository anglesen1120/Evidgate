using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>What happens to the model's answer: refused, stored once, shown to who may read the facts, never accepted.</summary>
public sealed partial class AuthoringResultTextTests
{
    [Theory]
    [InlineData("release_summary", "citation")]
    [InlineData("release_summary", "number")]
    [InlineData("failure_triage", "citation")]
    [InlineData("failure_triage", "number")]
    [InlineData("failure_triage", "next_check")]
    public async Task Answer_CitingNoSentFactOrAnUncitedNumber_FailsTheRunWithoutAText(string action, string broken)
    {
        await using var world = await SeedResultWorldAsync();
        var good = GoodAnswer(action);
        var bad = broken switch
        {
            "citation" => good.Replace("[1]", "[64]", StringComparison.Ordinal),
            "number" => good.Replace("\"text\":\"", "\"text\":\"7777 ", StringComparison.Ordinal),
            _ => good.Replace("attempt log", "attempt log line 7777", StringComparison.Ordinal),
        };
        bad.ShouldNotBe(good);
        world.Spy.Content = bad;
        world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 0);

        var id = await GenerateAsync(world, action);

        (await world.Run.ScalarAsync<string>(
            $"select state || ':' || coalesce(error ->> 'code', '') from public.authoring_generation where id = '{id:D}'"))
            .ShouldBe("failed:llm_schema_violation");
        (await TextCountAsync(world)).ShouldBe(0);
        HasNoText((await GetAsync(world, id)).Body).ShouldBeTrue();
        // The gateway must refuse this answer before it settles, so the job hands it the same judgement.
        var call = world.Calls.ShouldHaveSingleItem();
        call.Accepts!(bad).ShouldBeFalse();
        call.Accepts!(good).ShouldBeTrue();
    }

    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Answer_RefusedTwiceByTheGateway_IsRefundedAndAGoodOneIsCharged(string action)
    {
        await using var world = await SeedResultWorldAsync();
        var good = GoodAnswer(action);
        world.Spy.Content = good;
        await GenerateAsync(world, action);
        var content = good.Replace("[1]", "[64]", StringComparison.Ordinal);
        var provider = new AuthoringSpyProvider(
            (_, _) => new HealingLlmResult(HealingLlmStatuses.Ok, content, 12, 0.01m));
        await using var seam = await AuthoringSeamWorld.StartAsync(Fixture, provider);
        // The call exactly as the job built it, sent through the real gateway and credit ledger.
        var call = world.Calls.ShouldHaveSingleItem() with
        {
            ProjectId = seam.Project,
            Model = "healing-test-model",
            CallId = null,
        };

        var refused = await seam.InvokeAsync(call);

        refused.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        refused.Content.ShouldBeNull();
        provider.Calls.ShouldBe(2);
        var entries = await seam.ReadCreditEntriesAsync();
        entries.ShouldNotContain(entry => entry.Kind == "consume");
        entries.ShouldContain(entry => entry.Kind == "refund");
        (await seam.ReservedMicroAsync()).ShouldBe(0);

        content = good;
        var accepted = await seam.InvokeAsync(call);

        accepted.Status.ShouldBe(HealingLlmStatuses.Ok);
        (await seam.ReadCreditEntriesAsync()).Count(entry => entry.Kind == "consume").ShouldBe(1);
    }

    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Answer_SameFrozenFactsAskedTwice_IsServedFromCacheWithItsOwnTextAndNoSecondCharge(string action)
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = GoodAnswer(action);
        var first = await GenerateAsync(world, action);
        // A second provider call would be refused, so only the cache can make the second run succeed.
        world.Spy.Content = "{}";

        var second = await GenerateAsync(world, action);

        second.ShouldNotBe(first);
        var detail = (await GetAsync(world, second)).Body;
        detail.GetProperty("state").GetString().ShouldBe("succeeded", detail.GetRawText());
        detail.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
        detail.GetProperty("cost_micro").GetInt64().ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(1);
        (await world.Run.ScalarAsync<long>(
            $"select count(*) from public.healing_llm_call where org_id = '{world.Run.Org:D}'")).ShouldBe(1);
        (await TextCountAsync(world)).ShouldBe(2);
        (await world.Run.ScalarAsync<bool>($"""
            select a.facts = b.facts and a.statements = b.statements
              from public.authoring_result_text a, public.authoring_result_text b
             where a.id = '{first:D}' and b.id = '{second:D}'
            """)).ShouldBeTrue();
        await AssertStoredFactsMatchTheSchemaAsync(world, second);
    }

    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Accept_SucceededResultText_IsA422AndChangesNothing(string action)
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = GoodAnswer(action);
        var id = await GenerateAsync(world, action);
        var rowSql =
            $"select state || ':' || version || ':' || coalesce(accepted_at::text, '-') from public.authoring_generation where id = '{id:D}'";
        var before = await world.Run.ScalarAsync<string>(rowSql);
        before.ShouldStartWith("succeeded:");

        // A version no run has: the kind is refused before the version is compared.
        var refused = await world.Run.Client.SendAsync(
            HttpMethod.Post,
            $"{world.Url}/{id:D}/accept",
            world.Run.As(world.Run.Admin),
            new { refs = new[] { new { entity_kind = "checklist_item", entity_id = Guid.CreateVersion7(), version_no = 1 } } },
            NewKey(),
            "\"999\"");

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body.GetRawText());
        ReasonOf(refused).ShouldBe("not_supported");
        (await world.Run.ScalarAsync<string>(rowSql)).ShouldBe(before);
    }

    [Fact]
    public async Task Get_ReaderWithoutTheReadPermissionOfTheFacts_IsRefused()
    {
        await using var world = await SeedResultWorldAsync();
        var summary = await GenerateAsync(world, "release_summary");
        world.Spy.Content = TriageAnswer;
        var triage = await GenerateAsync(world, "failure_triage");
        var (read, runRead, decisionRead) =
            (Permissions.Authoring.Read, Permissions.Run.Read, Permissions.Decision.Read);

        foreach (var (generation, claims) in new (Guid, string[])[]
                 {
                     (summary, [read]), (summary, [read, runRead]), (summary, [read, decisionRead]), (triage, [read]),
                     (triage, [read, decisionRead]),
                 })
        {
            var refused = await ReadAsAsync(world, generation, claims);
            refused.IsSuccess.ShouldBeFalse(string.Join(',', claims));
            refused.Error!.Status.ShouldBe(403);
        }

        var readSummary = await ReadAsAsync(world, summary, [read, runRead, decisionRead]);
        var readTriage = await ReadAsAsync(world, triage, [read, runRead]);
        readSummary.IsSuccess.ShouldBeTrue(readSummary.Error?.Message);
        readSummary.Value!.ResultText.ShouldNotBeNull();
        readTriage.IsSuccess.ShouldBeTrue(readTriage.Error?.Message);
        readTriage.Value!.ResultText.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Get_NewerRevisionAfterTheText_IsFlaggedAndTheTextIsUnchanged(string action)
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = GoodAnswer(action);
        var id = await GenerateAsync(world, action);
        var fresh = (await GetAsync(world, id)).Body.GetProperty("result_text");
        fresh.GetProperty("newer_evidence").GetBoolean().ShouldBeFalse();

        await ReleaseReportSeed.AddRevisionAsync(world.Run, world.Web.RunId);

        var stale = (await GetAsync(world, id)).Body.GetProperty("result_text");
        stale.GetProperty("newer_evidence").GetBoolean().ShouldBeTrue();
        stale.GetProperty("statements").GetRawText().ShouldBe(fresh.GetProperty("statements").GetRawText());
        stale.GetProperty("facts").GetRawText().ShouldBe(fresh.GetProperty("facts").GetRawText());
    }

    [Fact]
    public async Task Get_UnknownOrAnotherProjectsGeneration_IsNotFoundAndTheListCarriesNoText()
    {
        await using var world = await SeedResultWorldAsync();
        var id = await GenerateAsync(world, "release_summary");
        var admin = world.Run.As(world.Run.Admin);
        var sibling = $"/v1/projects/{world.Run.SiblingProject:D}/authoring/generations/{id:D}";

        (await GetAsync(world, Guid.CreateVersion7())).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.Run.Client.SendAsync(HttpMethod.Get, sibling, admin)).Status.ShouldBe(HttpStatusCode.NotFound);
        var list = await world.Run.Client.SendAsync(HttpMethod.Get, world.Url, admin);

        list.Status.ShouldBe(HttpStatusCode.OK, list.Body.GetRawText());
        list.Body.GetRawText().ShouldContain(id.ToString("D"));
        list.Body.GetRawText().ShouldNotContain("One component did not pass.");
        (await GetAsync(world, id)).Body.GetRawText().ShouldContain("One component did not pass.");
    }

    [Fact]
    public async Task StoredText_IsNeverRewrittenAndOnlyTheOwnerDeletesIt()
    {
        await using var world = await SeedResultWorldAsync();
        var id = await GenerateAsync(world, "release_summary");
        (await TextCountAsync(world)).ShouldBe(1);
        var app = Fixture.AppConnectionString(world.Run.Database);
        var owner = Fixture.OwnerConnectionString(world.Run.Database);
        var update = $"update public.authoring_result_text set statements = statements where id = '{id:D}'";
        var delete = $"delete from public.authoring_result_text where id = '{id:D}'";
        var insert = $"""
            insert into public.authoring_result_text (id, org_id, project_id, output_kind, statements, facts)
            values ('{id:D}', '{world.Run.Org:D}', '{world.Run.Project:D}', 'release_summary',
                    jsonb_build_array(1), jsonb_build_object())
            """;

        (await RefusalOfAsync(app, world, update)).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await RefusalOfAsync(app, world, delete)).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await RefusalOfAsync(owner, world, update)).MessageText.ShouldContain("authoring_result_text_immutable");
        await using (var erasure = await TenantScope.BeginAsync(owner, world.Run.Org))
        {
            (await erasure.ExecuteAsync(delete)).ShouldBe(1);
            await erasure.CommitAsync();
        }

        (await TextCountAsync(world)).ShouldBe(0);
        // The run has finished, so no second text can be put in the place of the first.
        (await RefusalOfAsync(app, world, insert)).MessageText.ShouldContain("authoring_result_text_invalid");
    }

    private static string GoodAnswer(string action) =>
        action == "release_summary" ? SummaryAnswer : TriageAnswer;

    private static async Task<Guid> GenerateAsync(ResultWorld world, string action)
    {
        var body = action == "release_summary" ? SummaryBody(world.Release) : TriageBody(world.Web.RunId);
        var created = await PostAsync(world, body);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.Body.GetRawText());
        var id = created.Id("generation_id");
        await RunJobAsync(world, id);
        return id;
    }

    private static Task<long> TextCountAsync(ResultWorld world) => world.Run.ScalarAsync<long>(
        $"select count(*) from public.authoring_result_text where org_id = '{world.Run.Org:D}'");

    private static bool HasNoText(JsonElement detail) =>
        !detail.TryGetProperty("result_text", out var text) || text.ValueKind == JsonValueKind.Null;

    private static async Task<PostgresException> RefusalOfAsync(string connectionString, ResultWorld world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(connectionString, world.Run.Org);
        return await Should.ThrowAsync<PostgresException>(() => scope.ExecuteAsync(sql));
    }

    /// <summary>The detail query as a token holding exactly <paramref name="claims"/>.</summary>
    private static async Task<Result<GenerationDetailDto>> ReadAsAsync(ResultWorld world, Guid generation, string[] claims)
    {
        await using var scope = world.Run.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>()
            .Publish(world.Run.Org, world.Run.Project);
        using var published = provider.GetRequiredService<IRequestPrincipalSetter>()
            .Publish(RequestPrincipal.ApiToken(Guid.CreateVersion7(), world.Run.Project, claims));

        return await provider.GetRequiredService<IMediator>()
            .Send(new GetGenerationQuery(world.Run.Project, generation), Token);
    }
}
