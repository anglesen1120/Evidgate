using System.Globalization;
using System.Net;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Binding a manual run to a release (<c>POST /v1/manual-runs/{r}/release</c>): an active release binds and may be
/// replaced while open, a draft answers 422, a foreign or sibling release answers 404, a viewer is refused, and a
/// closed run answers 409 — including a close and an append racing on the run row in both lock orders.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunReleaseTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualRunReleaseTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Bind_ActiveRelease_BindsAndRebindingOverwrites()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var runId = (await CreateRunAsync(world)).RunId;

        var bound = await BindAsync(world, runId, world.ActiveRelease);
        bound.Status.ShouldBe(HttpStatusCode.OK, bound.ErrorMessage);
        bound.Body.GetProperty("release_id").GetGuid().ShouldBe(world.ActiveRelease);

        var other = await CreateSecondActiveReleaseAsync(world);
        var rebound = await BindAsync(world, runId, other);
        rebound.Status.ShouldBe(HttpStatusCode.OK, rebound.ErrorMessage);

        var detail = await world.GetRunAsync(runId);
        detail.Body.GetProperty("release_id").GetGuid().ShouldBe(other);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"run={runId} rebound={other}"));
    }

    [Fact]
    public async Task Bind_DraftRelease_422_And_ForeignSiblingMissingRelease_404()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var runId = (await CreateRunAsync(world)).RunId;

        var draft = await BindAsync(world, runId, world.DraftRelease);
        draft.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        draft.ErrorCode.ShouldBe("release_not_active");

        var foreign = await BindAsync(world, runId, world.ForeignRelease);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        var sibling = await BindAsync(world, runId, world.SiblingRelease);
        sibling.Status.ShouldBe(HttpStatusCode.NotFound);
        var missing = await BindAsync(world, runId, Guid.CreateVersion7());
        missing.Status.ShouldBe(HttpStatusCode.NotFound);

        var viewer = await world.AddMemberAsync("viewer");
        var denied = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/release",
            world.As(viewer),
            new { release_id = world.ActiveRelease },
            NewKey());
        denied.Status.ShouldBe(HttpStatusCode.Forbidden);

        var bound = await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run where id = '{runId:D}' and release_id is not null");
        bound.ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"draft={(int)draft.Status} foreign={(int)foreign.Status} sibling={(int)sibling.Status} denied={(int)denied.Status} release=null"));
    }

    [Fact]
    public async Task Bind_AndAppend_OnClosedRun_409()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world);
        await world.ExecuteAsync(CloseSql(runId));

        var appended = await AppendAsync(world, runId, runCase);
        appended.Status.ShouldBe(HttpStatusCode.Conflict);
        appended.ErrorCode.ShouldBe("manual_run_closed");

        var bound = await BindAsync(world, runId, world.ActiveRelease);
        bound.Status.ShouldBe(HttpStatusCode.Conflict);
        bound.ErrorCode.ShouldBe("manual_run_closed");

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"closed append={(int)appended.Status} bind={(int)bound.Status}"));
    }

    [Fact]
    public async Task Append_RacingClose_CloseFirstIsRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCaseId) = await CreateRunAsync(world);

        // The close takes the row lock and holds it; the append waits on it and then reads the closed state.
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var close = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(holder, CloseSql(runId));
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pending = AppendAsync(world, runId, runCaseId);
        await WaitForWaiterBlockedByAsync(world, holderPid);
        await close.CommitAsync(TestContext.Current.CancellationToken);

        var refused = await pending;
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("manual_run_closed");
        (await ResultCountAsync(world, runId)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"close-first: append={(int)refused.Status} rows=0"));
    }

    [Fact]
    public async Task Append_RacingClose_AppendFirstLandsBeforeTheClose()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCaseId) = await CreateRunAsync(world);

        // A lock on the caller's membership row stalls the insert's foreign key check, so the append sits holding the
        // run lock while the close arrives. Only this world's append ever waits on that row.
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var stall = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(
            holder, $"select 1 from public.membership where org_id = '{world.Org:D}' and user_id = '{world.Admin:D}' for update");
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pendingAppend = AppendAsync(world, runId, runCaseId);
        var appendPid = await WaitForWaiterBlockedByAsync(world, holderPid);
        var pendingClose = world.ExecuteAsync(CloseSql(runId));
        await WaitForWaiterBlockedByAsync(world, appendPid);
        pendingClose.IsCompleted.ShouldBeFalse("the close waits for the append that holds the run lock");
        await stall.CommitAsync(TestContext.Current.CancellationToken);

        var appended = await pendingAppend;
        await pendingClose;
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        (await ResultCountAsync(world, runId)).ShouldBe(1);
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("closed");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"append-first: close waited, append={(int)appended.Status} rows=1 state=closed"));
    }

    // 0176 closes a run only together with the revision that freezes it: one statement writes both, at one instant.
    private static string CloseSql(Guid runId) => string.Create(
        CultureInfo.InvariantCulture,
        $$"""
        with revision as (
            insert into public.manual_evidence_revision
                (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash)
            select gen_random_uuid(), r.org_id, r.project_id, r.id, r.release_id,
                   case when r.release_id is null then null else 'sha256:' || repeat('d', 64) end,
                   '[{"manual_test_case_id":"018f0000-0000-7000-8000-000000000001","authoring_version_id":"018f0000-0000-7000-8000-000000000002","run_case_id":"018f0000-0000-7000-8000-000000000003","result_id":null,"status":null,"executed_at":null}]'::jsonb,
                   'sha256:' || repeat('c', 64)
              from public.manual_run r
             where r.id = '{{runId:D}}'
            returning org_id, manual_run_id, closed_at, release_components_hash)
        update public.manual_run r
           set state = 'closed', closed_at = v.closed_at, release_components_hash = v.release_components_hash
          from revision v
         where r.org_id = v.org_id and r.id = v.manual_run_id
        """);

    private static Task<long> ResultCountAsync(ManualRunWorld world, Guid runId) => world.ScalarAsync<long>(
        string.Create(CultureInfo.InvariantCulture, $"select count(*) from public.manual_result where manual_run_id = '{runId:D}'"));

    // The database is shared with other test classes, so only the backend blocked by a named one counts.
    private async Task<int> WaitForWaiterBlockedByAsync(ManualRunWorld world, int blockerPid)
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var waiter = await _fixture.ScalarAsync<int>(
                world.Database,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"select coalesce(min(a.pid), 0) from pg_stat_activity a where a.datname = current_database() and a.wait_event_type = 'Lock' and {blockerPid} = any(pg_blocking_pids(a.pid))"));
            if (waiter != 0)
            {
                return waiter;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        throw new InvalidOperationException("nothing ever waited on the holder's lock");
    }

    private static async Task<Guid> CreateSecondActiveReleaseAsync(ManualRunWorld world)
    {
        var id = Guid.CreateVersion7();
        await world.ExecuteAsync(
            $"insert into public.release (id, org_id, project_id, name, created_by) values ('{id:D}', '{world.Org:D}', '{world.Project:D}', 'v1.2.0', 'seed');"
            + " insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id) values"
            + $" ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{id:D}', 'api', 'sha256:' || repeat('4', 64), '{world.EnvironmentRevision:D}');"
            + $" update public.release set state = 'active' where id = '{id:D}';");
        return id;
    }

    private static async Task<(Guid RunId, Guid RunCaseId)> CreateRunAsync(ManualRunWorld world)
    {
        var caseId = await world.CreateCaseAsync(world.Item, "Release case");
        var created = await world.CreateRunAsync(new
        {
            name = "Release run",
            build_label = "build-2",
            selection = new { case_ids = new[] { caseId } },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return (
            created.Body.GetProperty("run_id").GetGuid(),
            created.Body.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid());
    }

    private static Task<ApiAnswer> BindAsync(ManualRunWorld world, Guid runId, Guid releaseId) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/release",
            world.As(world.Admin),
            new { release_id = releaseId },
            NewKey());

    private static Task<ApiAnswer> AppendAsync(ManualRunWorld world, Guid runId, Guid runCaseId) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCaseId, status = "passed" },
            NewKey());
}
