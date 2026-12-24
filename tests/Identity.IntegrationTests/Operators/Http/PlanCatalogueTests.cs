using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Publishing plan revisions: one winner per base, all or nothing, and only well-formed limits.</summary>
[Trait("Category", "Docker")]
public sealed class PlanCatalogueTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task TwoPublishesOnOneBase_OneWins_OneAnswers412()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture, scope: null);
        var code = PlanTestWorld.NewCode();

        var answers = await Task.WhenAll(
            world.PublishAsync(code, PlanTestWorld.Terms(10)),
            world.PublishAsync(code, PlanTestWorld.Terms(20)));

        answers.Select(a => a.Status).Order().ToArray().ShouldBe(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], string.Join(" | ", answers.Select(a => a.Body)));
        var winner = answers.Single(a => a.Status == HttpStatusCode.OK);
        answers.Single(a => a.Status != HttpStatusCode.OK).ETag.ShouldBe(winner.ETag, "the loser learns the new base");
        (await RevisionCountAsync(world, code)).ShouldBe(1L);

        // The winner's revision is the next base; the older all-zero one is stale.
        var second = await world.PublishAsync(code, PlanTestWorld.Terms(30), winner.ETag!);
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        second.Json.GetProperty("revision").GetInt64().ShouldBe(2L);
        (await world.PublishAsync(code, PlanTestWorld.Terms(40))).Status.ShouldBe(HttpStatusCode.PreconditionFailed);

        var history = await world.SendAsync(HttpMethod.Get, $"/internal/operator/plans/{code}");
        history.Status.ShouldBe(HttpStatusCode.OK, history.Body);
        history.ETag.ShouldBe(second.ETag);
        history.Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("revision").GetInt64())
            .ShouldBe([2L, 1L]);
        var listed = await world.SendAsync(HttpMethod.Get, "/internal/operator/plans?limit=200");
        listed.Json.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("code").GetString() == code)
            .GetProperty("revision").GetInt64().ShouldBe(2L);
        (await world.SendAsync(HttpMethod.Get, "/internal/operator/plans/no-such-plan")).Status
            .ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AuditFailure_RollsBackTheRevision()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(TestContext.Current.CancellationToken);
        using var world = await PlanTestWorld.CreateAsync(dedicated, scope: null);
        var code = PlanTestWorld.NewCode();
        await world.SqlAsync(
            """
            create function public.plan_fail_audit() returns trigger language plpgsql as $$
            begin
              raise exception 'injected audit failure' using errcode = '23514';
            end
            $$;
            create trigger plan_fail_audit before insert on public.platform_operator_audit
              for each row when (new.action = 'usage_plan.publish') execute function public.plan_fail_audit();
            """);

        var failed = await world.PublishAsync(code, PlanTestWorld.Terms(10));

        ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500, failed.Body);
        (await RevisionCountAsync(world, code)).ShouldBe(0L);
        await world.SqlAsync("drop trigger plan_fail_audit on public.platform_operator_audit");
        (await world.PublishAsync(code, PlanTestWorld.Terms(10))).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("unknown_metric", """{"metric":"seats","unit":"seat","period":"month","limit":1}""", "unknown_plan_metric")]
    [InlineData("unoffered_metric", """{"metric":"runner_minutes","unit":"minute","period":"month","limit":1}""", "unknown_plan_metric")]
    [InlineData("unknown_unit", """{"metric":"results","unit":"minute","period":"month","limit":1}""", "unknown_plan_unit")]
    [InlineData("unknown_period", """{"metric":"results","unit":"result","period":"year","limit":1}""", "unknown_plan_unit")]
    [InlineData("negative", """{"metric":"results","unit":"result","period":"month","limit":-1}""", "invalid_plan_limit")]
    [InlineData("overflow", """{"metric":"results","unit":"result","period":"month","limit":9223372036854775808}""", "invalid_plan_limit")]
    [InlineData("above_maximum", """{"metric":"results","unit":"result","period":"month","limit":1000000000000001}""", "invalid_plan_limit")]
    [InlineData("fraction", """{"metric":"results","unit":"result","period":"month","limit":1.5}""", "invalid_plan_limit")]
    public async Task InvalidLimit_IsRefusedAndPublishesNothing(string name, string resultsLimit, string expectedCode)
    {
        using var world = await PlanTestWorld.CreateAsync(fixture, scope: null);
        var code = PlanTestWorld.NewCode();
        var body = $$"""
            {"label":"Pilot","limits":[{{resultsLimit}},
              {"metric":"ai_credit","unit":"micro_credit","period":"month","limit":0}]}
            """;

        var answer = await world.PublishAsync(code, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, name + ": " + answer.Body);
        answer.ErrorCode.ShouldBe(expectedCode, name);
        (await RevisionCountAsync(world, code)).ShouldBe(0L);
    }

    [Theory]
    [InlineData("""{"label":"","limits":[]}""", "invalid_plan_label")]
    [InlineData("""{"label":"Pilot","limits":[{"metric":"results","unit":"result","period":"month","limit":1}]}""", "plan_limit_missing")]
    [InlineData("""{"label":"Pilot","limits":[{"metric":"results","unit":"result","period":"month","limit":1},{"metric":"results","unit":"result","period":"month","limit":2}]}""", "duplicate_plan_limit")]
    public async Task IncompleteTerms_AreRefused(string body, string expectedCode)
    {
        using var world = await PlanTestWorld.CreateAsync(fixture, scope: null);
        var code = PlanTestWorld.NewCode();

        var answer = await world.PublishAsync(code, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body);
        answer.ErrorCode.ShouldBe(expectedCode);
        (await RevisionCountAsync(world, code)).ShouldBe(0L);
    }

    [Fact]
    public async Task APublishedRevision_IsNeitherChangedNorRemoved()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture, scope: null);
        var revision = await world.PlanAsync(10);

        foreach (var sql in new[]
        {
            "update public.usage_plan_revision set results_limit = 11 where id = @id",
            "delete from public.usage_plan_revision where id = @id",
        })
        {
            var refused = await Should.ThrowAsync<Npgsql.PostgresException>(() => world.SqlAsync(sql, ("id", revision)));
            refused.SqlState.ShouldBe("23514", sql);
        }
    }

    private static Task<long> RevisionCountAsync(PlanTestWorld world, string code) => world.ScalarAsync<long>(
        "select count(*) from public.usage_plan_revision where code = @code", ("code", code));
}
