using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The optimistic-concurrency contract through the routes: a stale <c>If-Match</c> is 412 <c>precondition_failed</c>
/// naming the current head before the no-op test and before any write, and two concurrent saves from one head give
/// exactly one winner and one 412.
/// </summary>
/// <remarks>
/// The race starts both requests from one gate and awaits both; no delay is used to order them. Nothing-written is
/// checked in the identity, version, audit and idempotency tables.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileConcurrencyTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileConcurrencyTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A stale tag is 412 naming the head, and writes nothing anywhere.</summary>
    [Fact]
    public async Task StaleIfMatch_Is412_AndWritesNothing()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Head")), RoleProfileCalls.Tag(1));
        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        foreach (var stale in new[] { RoleProfileCalls.Tag(0), RoleProfileCalls.Tag(1), RoleProfileCalls.Tag(3), RoleProfileCalls.Tag(99) })
        {
            var refused = await RoleProfileCalls.SaveAsync(
                world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Stale write")), stale);

            refused.Status.ShouldBe(HttpStatusCode.PreconditionFailed, $"If-Match {stale} is not the head");
            refused.ErrorCode.ShouldBe("precondition_failed");
            RoleProfileCalls.Details(refused).ShouldContain(("version", "2"), "the 412 names the current head");
        }

        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var head = await RoleProfileCalls.StoredAsync(_fixture, world, id, 2);
        head.Content["name"]!.GetValue<string>().ShouldBe("Head");
    }

    /// <summary>A stale tag precedes the no-op test: an identical body with a stale tag is 412, not 200.</summary>
    [Fact]
    public async Task StaleIfMatch_OnIdenticalBody_Is412NotNoOp()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var current = RoleProfileCalls.Document(name: "Head");
        var saved = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(current), RoleProfileCalls.Tag(1));
        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var stale = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(current), RoleProfileCalls.Tag(1));

        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, "the tag is checked before content equality");
        stale.ErrorCode.ShouldBe("precondition_failed");
        RoleProfileCalls.Details(stale).ShouldContain(("version", "2"));
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var fresh = await RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(current), RoleProfileCalls.Tag(2));
        fresh.Status.ShouldBe(HttpStatusCode.OK, "the same body against the head is a no-op");
        fresh.ETag.ShouldBe("\"2\"");
    }

    /// <summary>Two concurrent saves from one head give one 201 winner and one 412 loser, with one new version.</summary>
    [Fact]
    public async Task ConcurrentSaves_FromOneHead_OneWinsOne412()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var auditsBefore = await RoleProfileCalls.AuditCountAsync(_fixture, world);
        var first = RoleProfileCalls.Document(name: "Concurrent first");
        var second = RoleProfileCalls.Document(name: "Concurrent second");

        var answers = await RoleProfileCalls.RaceAsync(
            () => RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(first), RoleProfileCalls.Tag(1)),
            () => RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(second), RoleProfileCalls.Tag(1)));

        var winners = answers.Where(answer => answer.Status == HttpStatusCode.Created).ToList();
        var losers = answers.Where(answer => answer.Status == HttpStatusCode.PreconditionFailed).ToList();
        winners.Count.ShouldBe(1, $"exactly one save wins from one head: {string.Join(", ", answers.Select(a => a.Status))}");
        losers.Count.ShouldBe(1, "the other save is refused as stale");

        var winner = winners[0];
        winner.ETag.ShouldBe("\"2\"");
        winner.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
        var expectedWinnerHash = winner.Text("content_hash");
        var winnerIsFirst = expectedWinnerHash == RoleProfileCalls.HashOf(first);
        expectedWinnerHash.ShouldBe(winnerIsFirst ? RoleProfileCalls.HashOf(first) : RoleProfileCalls.HashOf(second));
        var loser = losers[0];
        loser.ErrorCode.ShouldBe("precondition_failed");
        RoleProfileCalls.Details(loser).ShouldContain(("version", "2"));

        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(1);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(2, "the loser appended nothing");
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(auditsBefore + 1, "only the winner is audited");
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, id, 2);
        stored.ContentHash.ShouldBe(expectedWinnerHash);
        stored.Content["name"]!.GetValue<string>().ShouldBe(winnerIsFirst ? "Concurrent first" : "Concurrent second");
    }

    /// <summary>Two concurrent saves from a stale tag both lose: neither changes the head.</summary>
    [Fact]
    public async Task ConcurrentSaves_FromStaleTag_BothLose()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Head")), RoleProfileCalls.Tag(1));
        saved.Status.ShouldBe(HttpStatusCode.Created, saved.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var answers = await RoleProfileCalls.RaceAsync(
            () => RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Lose one")), RoleProfileCalls.Tag(1)),
            () => RoleProfileCalls.SaveAsync(world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Lose two")), RoleProfileCalls.Tag(1)));

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.PreconditionFailed);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
    }
}
