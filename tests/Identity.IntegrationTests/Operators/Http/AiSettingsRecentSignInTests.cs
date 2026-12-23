using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The fifteen-minute sign-in age over the real console routes: a secret write, the switch stop and the switch
/// restore of an old session are refused before any outside check runs, and a sign-in just inside the window works.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsRecentSignInTests(DatabaseFixture fixture)
{
    private static readonly TimeSpan Old = TimeSpan.FromMinutes(16);
    private static readonly TimeSpan JustInside = TimeSpan.FromMinutes(14) + TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Old_sign_in_is_refused_for_every_secret_write_and_the_switch_before_any_outside_request()
    {
        await using var world = await RecentSignInWorld.CreateAsync(fixture);
        (await RecentSignInWorld.PublishAiAsync(world.Fresh)).Status.ShouldBe(HttpStatusCode.OK);
        foreach (var provider in SignInProvider.All)
        {
            (await SettingsApi.ViewAsync(world.Old, provider.Group)).Status.ShouldBe(HttpStatusCode.OK);
        }

        await world.AgeAsync(world.Old, Old);
        (await RecentSignInWorld.SignedInRecentlyAsync(world.Old)).ShouldBeFalse();
        (await RecentSignInWorld.SignedInRecentlyAsync(world.Fresh)).ShouldBeTrue();
        var before = await world.SnapshotAsync();
        var outsideBefore = world.OutsideRequests();

        var ai = await RecentSignInWorld.PublishAiAsync(world.Old);
        ai.Status.ShouldBe(HttpStatusCode.Forbidden);
        ai.ErrorCode.ShouldBe("sign_in_required");
        foreach (var provider in SignInProvider.All)
        {
            var secret = await world.PublishSignInAsync(world.Old, provider);
            secret.Status.ShouldBe(HttpStatusCode.Forbidden);
            secret.ErrorCode.ShouldBe("sign_in_required");
        }

        var stop = await AiSettingsHttp.SwitchAsync(world.Old, "\"0\"", "disabled", "old stop");
        stop.Status.ShouldBe(HttpStatusCode.Forbidden);
        stop.ErrorCode.ShouldBe("sign_in_required");
        world.OutsideRequests().ShouldBe(outsideBefore, "no key check and no token exchange may run for an old sign-in");
        (await world.SnapshotAsync()).ShouldBe(before);

        var stopped = await AiSettingsHttp.SwitchAsync(world.Fresh, "\"0\"", "disabled", "maintenance");
        stopped.Status.ShouldBe(HttpStatusCode.OK);
        var stoppedAfter = await world.SnapshotAsync();
        var restore = await AiSettingsHttp.SwitchAsync(world.Old, "\"1\"", "shadow", "restore");
        restore.Status.ShouldBe(HttpStatusCode.Forbidden);
        restore.ErrorCode.ShouldBe("sign_in_required");
        (await world.SnapshotAsync()).ShouldBe(stoppedAfter);
        world.OutsideRequests().ShouldBe(outsideBefore);
        var view = await AiSettingsHttp.ViewAiAsync(world.Old);
        view.Status.ShouldBe(HttpStatusCode.OK, "reading is not a secret write");
        AiSettingsHttp.SystemSwitch(view).GetProperty("mode").GetString().ShouldBe("disabled");
    }

    [Fact]
    public async Task Sign_in_just_inside_fifteen_minutes_still_publishes_and_switches_restore()
    {
        await using var world = await RecentSignInWorld.CreateAsync(fixture);
        await world.AgeAsync(world.Old, JustInside);

        (await RecentSignInWorld.SignedInRecentlyAsync(world.Old)).ShouldBeTrue();
        var ai = await RecentSignInWorld.PublishAiAsync(world.Old);
        ai.Status.ShouldBe(HttpStatusCode.OK, ai.Body);
        foreach (var provider in SignInProvider.All)
        {
            var published = await world.PublishSignInAsync(world.Old, provider);
            published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        }

        await world.AgeAsync(world.Old, JustInside);
        var stopped = await AiSettingsHttp.SwitchAsync(world.Old, "\"0\"", "disabled", "maintenance");
        stopped.Status.ShouldBe(HttpStatusCode.OK, stopped.Body);
        await world.AgeAsync(world.Old, JustInside);
        var restored = await AiSettingsHttp.SwitchAsync(world.Old, "\"1\"", "shadow", "restore");
        restored.Status.ShouldBe(HttpStatusCode.OK, restored.Body);
        world.Endpoint.Calls.Count(call => call.ClientId == world.PublishedClientId(SignInProvider.Google))
            .ShouldBeGreaterThan(0, "the just-inside sign-in reached the token endpoint");
    }

    [Fact]
    public async Task Psql_stop_needs_no_sign_in_and_a_stale_restore_after_it_is_412_and_stays_disabled()
    {
        await using var world = await RecentSignInWorld.CreateAsync(fixture, apply: true);
        var tenant = await AiSettingsGateway.SeedTenantAsync(world.Host);
        (await AiSettingsHttp.ViewAiAsync(world.Old)).Status.ShouldBe(HttpStatusCode.OK);
        (await RecentSignInWorld.PublishAiAsync(world.Fresh)).Status.ShouldBe(HttpStatusCode.OK);
        (await AiSettingsGateway.InvokeAdmittedAsync(world.Host, tenant, AiSettingsDefaults.BaselineSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        await world.AgeAsync(world.Old, Old);

        await world.Host.ExecuteSuperuserSqlAsync(
            """
            set role evidgate_platform_operator;
            select evidgate.healing_switch_set_system('disabled', 'psql stop', @set_by);
            reset role;
            """,
            ("set_by", await world.Host.OperatorIdAsync(world.Fresh.Subject)));
        var stopped = AiSettingsHttp.SystemSwitch(await AiSettingsHttp.ViewAiAsync(world.Old));
        stopped.GetProperty("mode").GetString().ShouldBe("disabled");
        stopped.GetProperty("etag").GetString().ShouldBe("\"1\"");
        (await AiSettingsGateway.CheckAccessAsync(world.Host, tenant)).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        var calls = world.Handler.GatewayCalls.Count;
        (await AiSettingsGateway.InvokeAsync(world.Host, tenant, AiSettingsDefaults.BaselineSmall))
            .Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        world.Handler.GatewayCalls.Count.ShouldBe(calls);

        var stale = await AiSettingsHttp.SwitchAsync(world.Fresh, "\"0\"", "enabled", "stale restore");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        var old = await AiSettingsHttp.SwitchAsync(world.Old, "\"1\"", "enabled", "old restore");
        old.Status.ShouldBe(HttpStatusCode.Forbidden);
        old.ErrorCode.ShouldBe("sign_in_required");
        AiSettingsHttp.SystemSwitch(await AiSettingsHttp.ViewAiAsync(world.Old))
            .GetProperty("mode").GetString().ShouldBe("disabled", "neither refused restore enabled healing");
        world.Handler.GatewayCalls.Count.ShouldBe(calls);

        var restored = await AiSettingsHttp.SwitchAsync(world.Fresh, "\"1\"", "shadow", "restore");
        restored.Status.ShouldBe(HttpStatusCode.OK, restored.Body);
        (await AiSettingsGateway.InvokeAdmittedAsync(world.Host, tenant, AiSettingsDefaults.BaselineSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
    }
}
