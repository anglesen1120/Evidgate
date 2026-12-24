using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Bind body shape, bind permission roles and the close-first bind race on the run row lock.</summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunReleaseTests
{
    /// <summary>A bind racing a close that already holds the run row waits and then refuses with manual_run_closed.</summary>
    [Fact]
    public async Task Bind_RacingClose_CloseFirstIsRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var runId = (await CreateRunAsync(world)).RunId;

        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var close = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(holder, CloseSql(runId));
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pendingBind = BindAsync(world, runId, world.ActiveRelease);
        await WaitForWaiterBlockedByAsync(world, holderPid);
        await close.CommitAsync(TestContext.Current.CancellationToken);

        var refused = await pendingBind;
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("manual_run_closed");
        var release = await world.ScalarAsync<string>($"select coalesce(release_id::text, '') from public.manual_run where id = '{runId:D}'");
        release.ShouldBe(string.Empty, "the refused bind leaves release_id null");
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("closed");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"bind close-first: bind={(int)refused.Status} release=null state=closed"));
    }

    /// <summary>A bind that already holds the run row lands before a close that arrives while it is in flight.</summary>
    [Fact]
    public async Task Bind_RacingClose_BindFirstLandsBeforeTheClose()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var runId = (await CreateRunAsync(world)).RunId;

        // A lock on the release row stalls the update's foreign key check, so the bind sits holding the run lock.
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var stall = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(holder, $"select 1 from public.release where id = '{world.ActiveRelease:D}' for update");
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pendingBind = BindAsync(world, runId, world.ActiveRelease);
        var bindPid = await WaitForWaiterBlockedByAsync(world, holderPid);
        var pendingClose = world.CloseRunAsync(runId);
        await WaitForWaiterBlockedByAsync(world, bindPid);
        pendingClose.IsCompleted.ShouldBeFalse("the close waits for the bind that holds the run lock");
        await stall.CommitAsync(TestContext.Current.CancellationToken);

        var bound = await pendingBind;
        var closed = await pendingClose;
        bound.Status.ShouldBe(HttpStatusCode.OK, bound.ErrorMessage);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("release_id").GetGuid().ShouldBe(world.ActiveRelease, "the close saw the bind it waited for");
        (await world.ScalarAsync<string>($"select release_id::text from public.manual_run where id = '{runId:D}'"))
            .ShouldBe(world.ActiveRelease.ToString("D"));
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("closed");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"bind-first: close waited, bind={(int)bound.Status} state=closed"));
    }

    /// <summary>Bind refuses unknown, missing and non-uuid bodies; the three write roles bind while viewer and no-role are refused.</summary>
    [Fact]
    public async Task Bind_BodyShapeAndPermissionMatrix()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var runId = (await CreateRunAsync(world)).RunId;
        var path = ManualRunWorld.RunPath(runId) + "/release";

        async Task<ApiAnswer> RawAsync(object body) =>
            await world.Client.SendAsync(HttpMethod.Post, path, world.As(world.Admin), body, NewKey());

        var unknown = await RawAsync(new { release_id = world.ActiveRelease, extra = true });
        unknown.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknown.ErrorCode.ShouldBe("request_invalid");
        unknown.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/extra"
            && detail.GetProperty("reason").GetString() == "unknown_field");

        var missing = await RawAsync(new { });
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        missing.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/release_id"
            && detail.GetProperty("reason").GetString() == "required");

        var badId = await RawAsync(new { release_id = "not-a-uuid" });
        badId.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badId.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/release_id"
            && detail.GetProperty("reason").GetString() == "value_invalid");
        (await world.ScalarAsync<string>($"select coalesce(release_id::text, '') from public.manual_run where id = '{runId:D}'"))
            .ShouldBe(string.Empty);

        foreach (var role in new[] { "qa_engineer", "test_maintainer", "tenant_admin" })
        {
            var user = await world.AddMemberAsync(role);
            var bind = await world.Client.SendAsync(
                HttpMethod.Post,
                path,
                world.As(user),
                new { release_id = world.ActiveRelease },
                NewKey());
            bind.Status.ShouldBe(HttpStatusCode.OK, $"{role} holds manual_run:write: {bind.ErrorMessage}");
            bind.Body.GetProperty("release_id").GetGuid().ShouldBe(world.ActiveRelease);
        }

        var viewer = await world.AddMemberAsync("viewer");
        var viewerBind = await world.Client.SendAsync(
            HttpMethod.Post,
            path,
            world.As(viewer),
            new { release_id = world.ActiveRelease },
            NewKey());
        viewerBind.Status.ShouldBe(HttpStatusCode.Forbidden);

        var noRole = await world.AddMemberAsync(null);
        var noRoleBind = await world.Client.SendAsync(
            HttpMethod.Post,
            path,
            world.As(noRole),
            new { release_id = world.ActiveRelease },
            NewKey());
        noRoleBind.Status.ShouldBe(HttpStatusCode.Forbidden);

        (await world.ScalarAsync<string>($"select release_id::text from public.manual_run where id = '{runId:D}'"))
            .ShouldBe(world.ActiveRelease.ToString("D"));
        TestContext.Current.SendDiagnosticMessage(
            "bind: unknown=422 unknown_field; missing=422 required; bad uuid=422 value_invalid; write roles=200 (rebind replaces); viewer/no_role=403");
    }
}
