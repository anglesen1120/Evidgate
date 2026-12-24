using System.Globalization;
using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The filing budget's separated keys, the required Idempotency-Key, source-read enforcement for automated
/// failures, redaction of an automated failure message, and a queued sync run updating the filed bug in place.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerFilingBudgetTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public TrackerFilingBudgetTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task NewFilingAtBudgetLimit_Returns429WithRetryAfter()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Over budget", "Too many results");
        await world.SeedRateLimitAsync($"user:{world.Admin:D}");

        var filed = await world.FileManualAsync(connection, resultId, key: NewKey());

        filed.Status.ShouldBe(HttpStatusCode.TooManyRequests, filed.ErrorMessage);
        filed.Headers.TryGetValues("Retry-After", out var values).ShouldBeTrue();
        int.TryParse(values.Single(), CultureInfo.InvariantCulture, out var seconds).ShouldBeTrue();
        seconds.ShouldBeGreaterThan(0);
        world.Provider.Requests.Where(world.Provider.IsCreate).ShouldBeEmpty();
    }

    [Fact]
    public async Task RetryBudgetExhausted_StillAllowsNewFiling()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultA = await world.CreateFailedManualResultAsync("Retry A", "Lost answer");
        world.Provider.CreateStatus = 500;
        world.Provider.RecordCreateEvenOnError = true;
        var first = await world.FileManualAsync(connection, resultA, key: NewKey());
        first.Text("state").ShouldBe("unknown");
        world.Provider.CreateStatus = 200;
        world.Provider.RecordCreateEvenOnError = false;
        await world.SeedRateLimitAsync($"retry:{world.Admin:D}");

        var retried = await world.FileManualAsync(connection, resultA, key: NewKey());
        retried.Status.ShouldBe(HttpStatusCode.TooManyRequests, retried.ErrorMessage);
        retried.Headers.TryGetValues("Retry-After", out var values).ShouldBeTrue();
        values.Single().ShouldNotBeNullOrEmpty();

        var resultB = await world.CreateFailedManualResultAsync("New B", "Within new budget");
        var filed = await world.FileManualAsync(connection, resultB, key: NewKey());
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(2);
    }

    [Fact]
    public async Task NewFilingBudgetExhausted_StillAllowsRetry()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultA = await world.CreateFailedManualResultAsync("Retry A", "Lost answer");
        world.Provider.CreateStatus = 500;
        world.Provider.RecordCreateEvenOnError = true;
        var first = await world.FileManualAsync(connection, resultA, key: NewKey());
        first.Text("state").ShouldBe("unknown");
        world.Provider.CreateStatus = 200;
        world.Provider.RecordCreateEvenOnError = false;
        await world.SeedRateLimitAsync($"user:{world.Admin:D}");

        var resultB = await world.CreateFailedManualResultAsync("New B", "Over new budget");
        var refused = await world.FileManualAsync(connection, resultB, key: NewKey());
        refused.Status.ShouldBe(HttpStatusCode.TooManyRequests, refused.ErrorMessage);
        refused.Headers.TryGetValues("Retry-After", out var values).ShouldBeTrue();
        values.Single().ShouldNotBeNullOrEmpty();

        var retried = await world.FileManualAsync(connection, resultA, key: NewKey());
        retried.Status.ShouldBe(HttpStatusCode.OK, retried.ErrorMessage);
        retried.Text("state").ShouldBe("linked");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    [Fact]
    public async Task MissingIdempotencyKey_IsRefusedWith400()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("No key", "Missing idempotency key");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;

        var answer = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/tracker/issues", world.As(),
            new { connection_id = connection, source = new { manual_result_id = resultId }, content_hash = hash },
            null, null);

        answer.Status.ShouldBe(HttpStatusCode.BadRequest, answer.ErrorMessage);
        world.Provider.Requests.Where(world.Provider.IsCreate).ShouldBeEmpty();
    }

    [Fact]
    public async Task AutomatedSourceWithoutRunRead_IsRefused()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var (runId, executionKey, attemptNo) = await world.SeedFailedAttemptAsync("Restricted case", "Failure detail");
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var member = await TrackerFilingRefusalTests.SeedTrackerOnlyMemberAsync(world);

        var preview = await world.PreviewAttemptAsync(connection, runId, executionKey, attemptNo, member);

        preview.Status.ShouldBe(HttpStatusCode.Forbidden, preview.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task AutomatedFailureCanary_IsRedactedBeforeAnyProviderCall()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var canary = "ghp_" + new string('B', 36);
        var (runId, executionKey, attemptNo) = await world.SeedFailedAttemptAsync(
            "Secret automated failure", $"attempt failed with token {canary}");
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);

        var preview = await world.PreviewAttemptAsync(connection, runId, executionKey, attemptNo);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Body.GetRawText().ShouldNotContain(canary);

        var filed = await world.FileAttemptAsync(
            connection, runId, executionKey, attemptNo, preview.Text("content_hash")!, key: NewKey());
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        (await world.AuditTextAsync()).ShouldNotContain(canary);
        world.Provider.Requests.ShouldAllBe(r => !r.Body.Contains(canary, StringComparison.Ordinal));
        world.Provider.Requests.ShouldAllBe(r => !r.Url.Contains(canary, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SyncRunJob_UpdatesTheFiledBugWithNoSecondItem()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Filed bug", "Sync should refresh it");
        var filed = await world.FileManualAsync(connection, resultId, key: NewKey());
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        var itemId = filed.Body.GetProperty("tracker_item_id").GetGuid();
        var issue = world.Provider.Issues.Single(i => i.Key != "LINK");
        world.Provider.Rename(issue.ProviderId, "Filed bug renamed upstream");

        var runId = await world.QueueSyncAsync(connection);
        await world.DeliverSyncAsync(connection, runId);

        (await world.CountAsync("tracker_item", $"provider_id = '{issue.ProviderId}'")).ShouldBe(1);
        var stored = await world.ScalarAsync<string>(
            $"select kind || '|' || title from public.tracker_item where org_id = '{world.Org:D}' and id = '{itemId:D}'");
        stored.ShouldBe("bug|Filed bug renamed upstream");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }
}
