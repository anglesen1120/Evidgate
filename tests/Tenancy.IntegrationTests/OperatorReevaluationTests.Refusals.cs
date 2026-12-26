using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    [Fact]
    public async Task Post_RevisionTheRunNeverFroze_Is422_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        foreach (var revision in new[] { 2, 0, -1 })
        {
            var answer = await host.AskAsync(world.Org, world.RunId, $"{{\"evidence_revision\":{revision}}}");

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"revision {revision}");
            answer.ErrorCode.ShouldBe("revision_unknown", $"revision {revision}");
        }

        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_BodyThatIsNotAnOptionalRevisionNumber_Is400_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);
        string[] bodies =
        [
            "[]",
            "{\"evidence_revision\":\"1\"}",
            "{\"evidence_revision\":1.5}",
            "{\"other\":1}",
            "{\"evidence_revision\":1,\"other\":1}",
            "",
            "{",
            "{\"evidence_revision\":1,\"evidence_revision\":2}",
            "{\"evidence_revision\":null}",
            "{\"evidence_revision\":true}",
            "{\"evidence_revision\":2147483648}",
        ];

        foreach (var body in bodies)
        {
            var answer = await host.AskAsync(world.Org, world.RunId, body);

            answer.Status.ShouldBe(HttpStatusCode.BadRequest, body);
            answer.ErrorCode.ShouldBe("request_invalid", body);
        }

        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_RevisionDecidedByAnotherEvaluatorVersion_Is409_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartIncompleteRunAsync(world);
        await DropFreezeTriggersAsync(world);
        await SeedEvaluationAsync(world, world.RunId);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, world.RunId);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("evaluator_changed");
        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_CanceledRunWithFrozenEvidence_Is409_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await ArrangeCanceledReprocessAsync(world);
        await DropFreezeTriggersAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var latest = await host.AskAsync(world.Org, world.RunId);
        var named = await host.AskAsync(world.Org, world.RunId, "{\"evidence_revision\":1}");

        latest.Status.ShouldBe(HttpStatusCode.Conflict);
        latest.ErrorCode.ShouldBe("run_canceled");
        named.Status.ShouldBe(HttpStatusCode.Conflict);
        named.ErrorCode.ShouldBe("run_canceled");
        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_RunWithNoFrozenRevision_Is409_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, world.RunId);

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.ErrorCode.ShouldBe("no_frozen_revision");
        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_UnknownRun_Is404_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, Guid.CreateVersion7());

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.ErrorCode.ShouldBe("not_found");
        await ShouldHaveQueuedNothingAsync(world);
    }

    [Fact]
    public async Task Post_RunOfAnotherOrg_AnswersLikeUnknownRun_AndQueuesNothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        // The run has a frozen revision, so only the organization in the path stands between the ask and a task.
        await StartFrozenUnevaluatedRunAsync(world);
        var (otherOrg, _) = await world.CreateOtherOrgAsync(Unique.Slug("other"));
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var foreign = await host.AskAsync(otherOrg, world.RunId);
        var unknown = await host.AskAsync(otherOrg, Guid.CreateVersion7());

        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe("not_found");
        (foreign.Status, foreign.ErrorCode, foreign.ErrorMessage)
            .ShouldBe((unknown.Status, unknown.ErrorCode, unknown.ErrorMessage));
        await ShouldHaveQueuedNothingAsync(world);
    }

    /// <summary>No evaluation task and no audit row anywhere in the database, whatever organization they name.</summary>
    private static async Task ShouldHaveQueuedNothingAsync(IngestTestWorld world)
    {
        (await world.CountAsync("task", "payload ? 'evidence_revision_id'")).ShouldBe(0);
        (await world.CountAsync("audit_log", "action = 'run.reevaluate'")).ShouldBe(0);
    }
}
