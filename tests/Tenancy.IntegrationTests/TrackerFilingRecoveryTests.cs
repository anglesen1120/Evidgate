using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Recovery around an existing reservation: a stopped process finishes by marker lookup, a withdrawn connection
/// sends nothing, a late refusal is still recorded, and a provider title longer than the cap is stored truncated.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerFilingRecoveryTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public TrackerFilingRecoveryTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ProcessStopAfterReservation_FoundByMarkerLinksWithoutCreate()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Stopped process", "Worker died");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        var clientId = Guid.NewGuid();
        await world.SeedReservedOperationAsync(
            connection, resultId, clientId, hash, world.Clock.GetUtcNow().AddMinutes(-3));
        world.Provider.SeedIssue(new FakeTrackerIssue(
            clientId.ToString(), "ENG-900", "Stopped process", "https://linear.app/team/issue/ENG-900", clientId.ToString()));

        var filed = await world.FileManualAsync(connection, resultId, hash, NewKey());

        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        filed.Text("issue_key").ShouldBe("ENG-900");
        filed.Id("tracker_item_id").ShouldNotBe(Guid.Empty);
        world.Provider.Requests.Where(world.Provider.IsCreate).ShouldBeEmpty();
    }

    [Fact]
    public async Task ProcessStopAfterReservation_WithoutIssueStaysUnknown()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Stopped process", "No issue arrived");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        await world.SeedReservedOperationAsync(
            connection, resultId, Guid.NewGuid(), hash, world.Clock.GetUtcNow().AddMinutes(-3));

        var filed = await world.FileManualAsync(connection, resultId, hash, NewKey());

        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("unknown");
        filed.Text("issue_key").ShouldBeNull();
        filed.Text("tracker_item_id").ShouldBeNull();
        world.Provider.Requests.Where(world.Provider.IsCreate).ShouldBeEmpty();
    }

    [Fact]
    public async Task MarkerLookup_LongProviderTitle_IsStoredCappedAt200()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Long title", "Provider kept a long title");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        var clientId = Guid.NewGuid();
        var longTitle = new string('L', 230);
        await world.SeedReservedOperationAsync(
            connection, resultId, clientId, hash, world.Clock.GetUtcNow().AddMinutes(-3));
        world.Provider.SeedIssue(new FakeTrackerIssue(
            clientId.ToString(), "ENG-901", longTitle, "https://linear.app/team/issue/ENG-901", clientId.ToString()));

        var filed = await world.FileManualAsync(connection, resultId, hash, NewKey());

        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        var stored = await world.ScalarAsync<string>($"""
            select title from public.tracker_item
             where org_id = '{world.Org:D}' and project_id = '{world.Project:D}' and provider_id = '{clientId}'
            """);
        stored.ShouldBe(new string('L', 200));
        world.Provider.Requests.Where(world.Provider.IsCreate).ShouldBeEmpty();
    }

    [Fact]
    public async Task WithdrawBetweenReservationAndDispatch_SendsNothing()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Withdrawn", "Consent withdrawn before dispatch");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        await world.SeedReservedOperationAsync(connection, resultId, Guid.NewGuid(), hash, world.Clock.GetUtcNow());

        var withdrawn = await world.WithdrawAsync(connection);
        withdrawn.Status.ShouldBe(HttpStatusCode.NoContent, withdrawn.ErrorMessage);
        var filed = await world.FileManualAsync(connection, resultId, hash, NewKey());

        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("refused");
        filed.Text("refusal_reason").ShouldBe("token_unavailable");
        world.Provider.Requests.ShouldBeEmpty();
    }

    // The holder makes both requests queue on the consent row; taking the connection first would deadlock them.
    [Fact]
    public async Task CallbackAndWithdrawRace_LeavesWritesOffWithoutADeadlock()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectAsync(TrackerProvider.Linear, write: false);
        await world.SeedSelectionAsync(connection);
        world.Provider.WriteScopes = true;
        var state = await world.StartWriteConsentAsync(connection);
        var exchanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new SemaphoreSlim(0);
        world.Provider.BeforeTokenAnswer = async () =>
        {
            exchanging.TrySetResult();
            await resume.WaitAsync(TestContext.Current.CancellationToken);
        };
        using var second = world.World.Api.CreateClient();

        var callback = world.CallbackAsync("linear", state);
        await exchanging.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Task<ApiAnswer> withdraw;
        await using (var holder = await TenantScope.BeginAsync(
            _fixture.AppConnectionString(world.World.Database), world.Org))
        {
            await holder.ExecuteAsync(
                "select 1 from public.tracker_oauth_state where connection_id = @id for no key update",
                ("id", connection));
            withdraw = RegistryApi.SendAsync(
                second, HttpMethod.Delete,
                $"/v1/projects/{world.Project:D}/tracker-connections/{connection:D}/write-consent",
                world.As(), null, NewKey());
            await Task.Delay(300, TestContext.Current.CancellationToken);
            resume.Release();
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }

        var withdrawn = await withdraw;
        var completed = await callback;

        withdrawn.Status.ShouldBe(HttpStatusCode.NoContent, withdrawn.ErrorMessage);
        ((int)completed.Status).ShouldBeLessThan(500, completed.ErrorMessage);
        var enabled = await world.ScalarAsync<long>($"""
            select count(*) from public.tracker_connection
             where org_id = '{world.Org:D}' and id = '{connection:D}' and create_issue_enabled
            """);
        enabled.ShouldBe(0);
    }

    [Fact]
    public async Task ProviderRefusalWhileAlreadyUnknown_IsStoredAsRefused()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Late refusal", "Another caller timed out");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        world.Provider.CreateStatus = 400;
        using var gate = new ManualResetEventSlim(false);
        world.Provider.CreateGate = gate;

        var pending = world.FileManualAsync(connection, resultId, hash, NewKey());
        await TrackerFilingWorld.UntilAsync(() => world.Provider.Requests.Any(world.Provider.IsCreate));
        var operationId = await world.ScalarAsync<Guid>($"""
            select id from public.tracker_issue_operation
             where org_id = '{world.Org:D}' and project_id = '{world.Project:D}' and state = 'reserved'
            """);
        await world.ExecuteAsync($"""
            update public.tracker_issue_operation
               set state = 'unknown', updated_at = now(), version = version + 1
             where org_id = '{world.Org:D}' and id = '{operationId:D}'
            """);
        gate.Set();
        var filed = await pending;

        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("refused");
        filed.Text("refusal_reason").ShouldBe("provider_refused");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }
}
