// GET /v1/releases/{id}/decision: the word it serves for each component's evidence, the precedence between words, the
// facts of the evaluation the decision used, and that reading changes nothing stored.
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FreshnessSeed;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReleaseEvidenceStateTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseEvidenceStateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    /// <summary>What the run froze after the decision was stored.</summary>
    public enum Later
    {
        Nothing,
        Evaluated,
        Unevaluated,
        EvaluatedThenUnevaluated,
        ShadowOnly,
    }

    [Theory]
    [InlineData(false, Later.Nothing, false, "current")]
    [InlineData(false, Later.Evaluated, false, "newer_evidence")]
    [InlineData(false, Later.Unevaluated, false, "not_evaluated")]
    [InlineData(false, Later.ShadowOnly, false, "not_evaluated")]
    [InlineData(true, Later.Nothing, false, "run_canceled")]
    [InlineData(false, Later.Nothing, true, "predates_build")]
    [InlineData(true, Later.Unevaluated, false, "run_canceled")]
    [InlineData(false, Later.EvaluatedThenUnevaluated, false, "not_evaluated")]
    [InlineData(false, Later.Unevaluated, true, "not_evaluated")]
    [InlineData(false, Later.Evaluated, true, "newer_evidence")]
    [InlineData(true, Later.Evaluated, true, "run_canceled")]
    public async Task EvidenceState_ServesTheHighestWordThatApplies_WithTheUsedEvaluationsFacts(
        bool canceled,
        Later later,
        bool endedBeforeDigest,
        string expected)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "states", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        var recorded = await DigestRecordedAtAsync(_fixture, world, release, "web");
        var ended = recorded.AddHours(endedBeforeDigest ? -1 : 1);
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1, ended);
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1, 'a', "incomplete", "has_failures", "FAIL"));
        await ReleaseAggregationTests.AggregateAsync(world, release);
        await FreezeLaterAsync(world, run, policy, later);
        if (canceled)
        {
            await SetRunAsync(_fixture, world.Database, run, "state = 'canceled'");
        }

        var answer = await ReadReleaseAsync(world, release);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Served(answer, "web").ShouldBe(
            new ServedEvidence(expected, "incomplete", "has_failures", Hash('a'), ended, null),
            "the facts are those of the evaluation the decision used, never of a later one");
        var stored = Component(answer, "web");
        stored.GetProperty("evidence_revision").GetInt32().ShouldBe(1);
        stored.GetProperty("decision").GetString().ShouldBe("FAIL");
    }

    [Theory]
    [InlineData(-1, "predates_build")]
    [InlineData(0, "current")]
    [InlineData(1, "current")]
    public async Task PredatesBuild_StartsStrictlyBeforeTheDigestWasRecorded(int microseconds, string expected)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "boundary", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        var ended = (await DigestRecordedAtAsync(_fixture, world, release, "web")).AddMicroseconds(microseconds);
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1, ended);
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        var answer = await ReadReleaseAsync(world, release);

        Served(answer, "web").ShouldBe(new ServedEvidence(expected, "complete", "all_passed", Hash('a'), ended, null));
    }

    [Fact]
    public async Task PredatesBuild_IsDecidedByTheRunsFirstRevision_EvidenceAtByTheUsedOne()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "first-revision", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        var recorded = await DigestRecordedAtAsync(_fixture, world, release, "web");
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1, recorded.AddHours(-1));
        await FreezeAsync(_fixture, world.Database, world.Org, run, 2, recorded.AddHours(1));
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1, 'a'));
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(2, 'b'));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        var answer = await ReadReleaseAsync(world, release);

        Component(answer, "web").GetProperty("evidence_revision").GetInt32().ShouldBe(2);
        Served(answer, "web").ShouldBe(
            new ServedEvidence("predates_build", "complete", "all_passed", Hash('b'), recorded.AddHours(1), null));
    }

    [Fact]
    public async Task ComponentWithoutARun_IsNoRun_WithEveryFactNull()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "no-run", "active", ("web", 'a'), ("api", 'b'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1);
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        var answer = await ReadReleaseAsync(world, release);

        Component(answer, "api").GetProperty("run_id").ValueKind.ShouldBe(JsonValueKind.Null);
        Served(answer, "api").ShouldBe(new ServedEvidence("no_run", null, null, null, null, null));
        Served(answer, "web").State.ShouldBe("current", "the bound component keeps its own word");
    }

    /// <summary>The stored component names a run and no revision, because the run had no verdict when it was stored.</summary>
    [Fact]
    public async Task ComponentStoredWithoutAVerdict_IsNotEvaluated_ThenNewerEvidenceOnceTheRunIsJudged()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "waiting", "active", ("web", 'a'), ("api", 'b'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var web = await BoundRunAsync(world, release, "web", 'a');
        var api = await BoundRunAsync(world, release, "api", 'b');
        await FreezeAsync(_fixture, world.Database, world.Org, web, 1);
        await EvaluateAsync(_fixture, world, web, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        var before = await ReadReleaseAsync(world, release);
        await FreezeAsync(_fixture, world.Database, world.Org, api, 1);
        await EvaluateAsync(_fixture, world, api, policy, new SeededEvaluation(1, 'b'));
        var after = await ReadReleaseAsync(world, release);

        Component(before, "api").GetProperty("run_id").GetGuid().ShouldBe(api);
        Served(before, "api").ShouldBe(new ServedEvidence("not_evaluated", null, null, null, null, null));
        Served(after, "api").ShouldBe(
            new ServedEvidence("newer_evidence", null, null, null, null, null),
            "the decision used no evaluation, so none of its facts appear");
    }

    [Fact]
    public async Task JudgedRunWithNothingFrozen_IsNotEvaluated_WithoutAnEvidenceInstant()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "unfrozen", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        var answer = await ReadReleaseAsync(world, release);

        Served(answer, "web").ShouldBe(new ServedEvidence("not_evaluated", "complete", "all_passed", Hash('a'), null, null));
    }

    [Fact]
    public async Task LateEvidence_ChangesTheServedWord_AndLeavesTheStoredDecisionRowByteIdentical()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "late", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1);
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);
        var stored = await StoredRowsAsync(world, release);
        var first = await ReadReleaseAsync(world, release);

        await FreezeAsync(_fixture, world.Database, world.Org, run, 2);
        var unevaluated = await ReadReleaseAsync(world, release);
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(2, 'b', "complete", "has_failures", "FAIL"));
        var evaluated = await ReadReleaseAsync(world, release);

        Served(first, "web").State.ShouldBe("current");
        Served(unevaluated, "web").State.ShouldBe("not_evaluated");
        Served(evaluated, "web").State.ShouldBe("newer_evidence");
        evaluated.Text("decision").ShouldBe("PASS", "a late failure never rewrites the stored verdict here");
        evaluated.Text("inputs_hash").ShouldBe(first.Text("inputs_hash"));
        Component(evaluated, "web").GetProperty("evidence_revision").GetInt32().ShouldBe(1);
        stored.ShouldContain("sha256:");
        (await StoredRowsAsync(world, release)).ShouldBe(stored);
    }

    private async Task FreezeLaterAsync(RunCreationTests.World world, Guid run, Guid policy, Later later)
    {
        if (later == Later.Nothing)
        {
            return;
        }

        await FreezeAsync(_fixture, world.Database, world.Org, run, 2);
        if (later is Later.Evaluated or Later.EvaluatedThenUnevaluated or Later.ShadowOnly)
        {
            var mode = later == Later.ShadowOnly ? "shadow" : "live";
            await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(2, 'b', Mode: mode));
        }

        if (later == Later.EvaluatedThenUnevaluated)
        {
            await FreezeAsync(_fixture, world.Database, world.Org, run, 3);
        }
    }

    /// <summary>Every stored decision of the release, each whole row as text.</summary>
    private Task<string> StoredRowsAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select string_agg(d::text, ';' order by d.id) from public.release_decision d where d.release_id = '{release}'");
}
