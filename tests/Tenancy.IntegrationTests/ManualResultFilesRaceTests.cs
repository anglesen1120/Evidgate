using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An append carrying files races the close in both lock orders: when the append wins, the frozen revision names its
/// result and files; when the close wins, the append is refused <c>manual_run_closed</c> and nothing is written.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesRaceTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task AppendWithFile_RacingClose_AppendFirst_IsInFrozenRevisionWithFiles()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var (artifact, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);

        var (holderPid, release) = await HoldRunLockAsync(world, runId);
        var pendingAppend = ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [artifact]);
        await WaitForLockWaitersAsync(world, holderPid, 1);
        var pendingClose = world.CloseRunAsync(runId);
        await WaitForLockWaitersAsync(world, holderPid, 2);
        pendingClose.IsCompleted.ShouldBeFalse("the close waits behind the append that queued first");
        await release();

        var appended = await pendingAppend;
        var closed = await pendingClose;
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var resultId = appended.Body.GetProperty("result_id").GetGuid();
        var stored = await world.ScalarAsync<string>(
            $"select results::text from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        using var doc = System.Text.Json.JsonDocument.Parse(stored);
        var row = doc.RootElement.EnumerateArray().Single();
        row.GetProperty("result_id").GetGuid().ShouldBe(resultId);
        row.GetProperty("files").EnumerateArray().Single().GetProperty("artifact_id").GetGuid().ShouldBe(artifact);
        (await world.ScalarAsync<int>(
            $"select canonical_version::int from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(2);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"append-first: append={(int)appended.Status} close={(int)closed.Status} files-in-revision=1"));
    }

    [Fact]
    public async Task AppendWithFile_RacingClose_CloseFirst_IsRefused_NoResultNoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var (artifact, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);

        var (holderPid, release) = await HoldRunLockAsync(world, runId);
        var pendingClose = world.CloseRunAsync(runId);
        await WaitForLockWaitersAsync(world, holderPid, 1);
        var pendingAppend = ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [artifact]);
        await WaitForLockWaitersAsync(world, holderPid, 2);
        await release();

        var closed = await pendingClose;
        var refused = await pendingAppend;
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("manual_run_closed");
        (await world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_result_artifact where manual_run_id = '{runId:D}'")).ShouldBe(0);
        var stored = await world.ScalarAsync<string>(
            $"select results::text from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        stored.ShouldContain("\"files\": []");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"close-first: close={(int)closed.Status} append={(int)refused.Status} results=0 links=0"));
    }

    private async Task<(int Pid, Func<Task> Release)> HoldRunLockAsync(ManualRunWorld world, Guid runId)
    {
        var holder = await fixture.OpenSuperuserAsync(world.Database);
        var transaction = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(
            holder, $"select 1 from public.manual_run where id = '{runId:D}' for update");
        var pid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        Func<Task> release = async () =>
        {
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
            await transaction.DisposeAsync();
            await holder.DisposeAsync();
        };
        return (pid, release);
    }

    private async Task WaitForLockWaitersAsync(ManualRunWorld world, int blockerPid, int expected)
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var count = await fixture.ScalarAsync<int>(
                world.Database,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"with recursive w(pid) as (select {blockerPid} union select a.pid from pg_stat_activity a join w on w.pid = any(pg_blocking_pids(a.pid)) where a.datname = current_database()) select count(*)::int - 1 from w"));
            if (count >= expected)
            {
                return;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        throw new InvalidOperationException("the expected lock waiter never appeared on the run row");
    }
}
