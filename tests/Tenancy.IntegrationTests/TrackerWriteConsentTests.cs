using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.AspNetCore.WebUtilities;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Write consent through the real host and provider stub: the exact scopes asked, the callback that enables writes,
/// and every denial path that must leave writes off.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerWriteConsentTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public TrackerWriteConsentTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Theory]
    [InlineData("jira_cloud", "read:jira-work offline_access", "read:jira-work write:jira-work offline_access")]
    [InlineData("linear", "read", "read,issues:create")]
    public async Task AuthorizeUrl_AsksExactlyTheConnectAndWriteScopes(string wire, string connectScope, string writeScope)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connect = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/tracker-connections/{wire}/authorize", world.As(), null, NewKey());
        connect.Status.ShouldBe(HttpStatusCode.OK, connect.ErrorMessage);
        ScopeOf(connect.Text("authorization_url")!).ShouldBe(connectScope);

        var connection = await world.ConnectAsync(provider, write: false);
        ScopeOf(await ConsentUrlAsync(world, connection)).ShouldBe(writeScope);
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task Callback_EnablesWrites_AndWithdrawReturns204AndTurnsThemOff(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectAsync(provider, write: false);
        (await EnabledCountAsync(world, connection)).ShouldBe(0);

        var enabled = await CompleteWriteAsync(world, provider, connection);
        enabled.Status.ShouldBe(HttpStatusCode.OK, enabled.ErrorMessage);
        enabled.Body.GetProperty("capabilities").GetProperty("create_issue").GetBoolean().ShouldBeTrue();
        (await EnabledCountAsync(world, connection)).ShouldBe(1);

        var withdrawn = await world.WithdrawAsync(connection);
        withdrawn.Status.ShouldBe(HttpStatusCode.NoContent);
        (await EnabledCountAsync(world, connection)).ShouldBe(0);
        (await world.ScalarAsync<string>(
            $"select state from public.tracker_connection where id = '{connection:D}'")).ShouldBe("needs_reauth");
        (await world.ScalarAsync<bool>(
            $"select access_token_cipher is null and refresh_token_cipher is null from public.tracker_connection where id = '{connection:D}'"))
            .ShouldBeTrue();
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task Denied_Narrowed_Replayed_AndAnotherSite_LeaveWritesOff(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();

        await using (var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts))
        {
            var connection = await world.ConnectAsync(provider, write: false);
            var tokens = await TokensAsync(world, connection);
            var state = await world.StartWriteConsentAsync(connection);
            var denied = await world.CallbackAsync(wire, state, providerError: "access_denied");
            denied.Status.ShouldBe(HttpStatusCode.BadRequest);
            (await EnabledCountAsync(world, connection)).ShouldBe(0);
            (await TokensAsync(world, connection)).ShouldBe(tokens);

            var replay = await world.CallbackAsync(wire, state);
            replay.Status.ShouldBe(HttpStatusCode.BadRequest);
            (await EnabledCountAsync(world, connection)).ShouldBe(0);
            (await TokensAsync(world, connection)).ShouldBe(tokens);
        }

        await using (var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts))
        {
            var connection = await world.ConnectAsync(provider, write: false);
            var tokens = await TokensAsync(world, connection);
            world.Provider.WriteScopes = true;
            world.Provider.NarrowWriteScope = true;
            var state = await world.StartWriteConsentAsync(connection);
            var narrowed = await world.CallbackAsync(wire, state);
            narrowed.Status.ShouldBe(HttpStatusCode.BadRequest);
            (await EnabledCountAsync(world, connection)).ShouldBe(0);
            (await TokensAsync(world, connection)).ShouldBe(tokens);
        }

        await using (var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts))
        {
            var connection = await world.ConnectAsync(provider, write: false);
            var tokens = await TokensAsync(world, connection);
            var state = await world.StartWriteConsentAsync(connection);
            var otherUser = await world.World.AddMemberAsync("qa_engineer");
            var foreign = await world.CallbackAsync(wire, state, user: otherUser);
            foreign.Status.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.BadRequest);
            (await EnabledCountAsync(world, connection)).ShouldBe(0);
            (await TokensAsync(world, connection)).ShouldBe(tokens);
        }

        await using (var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts))
        {
            var connection = await world.ConnectAsync(provider, write: false);
            var tokens = await TokensAsync(world, connection);
            world.Provider.WriteScopes = true;
            if (provider == TrackerProvider.Linear)
            {
                world.Provider.LinearWriteAccess = "linear-write-other-" + Guid.NewGuid().ToString("N");
                world.Provider.TeamsByAccess[world.Provider.LinearWriteAccess] = "team-2";
            }
            else
            {
                world.Provider.JiraWriteAccess = "jira-write-other-" + Guid.NewGuid().ToString("N");
                world.Provider.SitesByAccess[world.Provider.JiraWriteAccess] = FakeTrackerProvider.OtherCloudId;
            }

            var state = await world.StartWriteConsentAsync(connection);
            var otherSite = await world.CallbackAsync(wire, state);
            otherSite.Status.ShouldBe(HttpStatusCode.BadRequest);
            (await EnabledCountAsync(world, connection)).ShouldBe(0);
            (await TokensAsync(world, connection)).ShouldBe(tokens);
        }
    }

    [Fact]
    public async Task ReplayedStateOfAnEnabledConsent_StoresNoSecondGrant()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectAsync(TrackerProvider.Linear, write: false);
        var state = await world.StartWriteConsentAsync(connection);
        world.Provider.WriteScopes = true;
        (await world.CallbackAsync("linear", state)).Status.ShouldBe(HttpStatusCode.OK);
        (await EnabledCountAsync(world, connection)).ShouldBe(1);

        var replay = await world.CallbackAsync("linear", state);
        replay.Status.ShouldBe(HttpStatusCode.BadRequest);
        (await EnabledCountAsync(world, connection)).ShouldBe(1);
    }

    private static async Task<string> ConsentUrlAsync(TrackerFilingWorld world, Guid connection)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/tracker-connections/{connection:D}/write-consent",
            world.As(), null, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return answer.Text("authorization_url")!;
    }

    private static async Task<ApiAnswer> CompleteWriteAsync(TrackerFilingWorld world, TrackerProvider provider, Guid connection)
    {
        var state = await world.StartWriteConsentAsync(connection);
        world.Provider.WriteScopes = true;
        return await world.CallbackAsync(TrackerProviders.ToWire(provider), state);
    }

    private static string ScopeOf(string url) => QueryHelpers.ParseQuery(new Uri(url).Query)["scope"].ToString();

    private static Task<string> TokensAsync(TrackerFilingWorld world, Guid connection) =>
        world.ScalarAsync<string>(
            $"select access_token_cipher || '|' || coalesce(refresh_token_cipher, '') from public.tracker_connection where id = '{connection:D}'");

    private static Task<long> EnabledCountAsync(TrackerFilingWorld world, Guid connection) =>
        world.ScalarAsync<long>(
            $"select count(*) from public.tracker_connection where id = '{connection:D}' and create_issue_enabled and state = 'active'");
}
