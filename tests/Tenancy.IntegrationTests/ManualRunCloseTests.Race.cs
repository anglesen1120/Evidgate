using System.Data.Common;
using System.Globalization;
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Races around the close route: append and bind in both lock orders, two parallel closes (one revision, one event,
/// no accepted result outside the snapshot), an outbox failure rolling the whole close back, and a constant statement
/// count between 1 and 500 pinned cases.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunCloseTests
{
    [Fact]
    public async Task Close_RacingAppend_AppendFirst_IsIncludedInSnapshot()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, runCases) = await CreateRunAsync(world, 1);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var stall = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(
            holder, $"select 1 from public.membership where org_id = '{world.Org:D}' and user_id = '{world.Admin:D}' for update");
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pendingAppend = AppendAsync(world, runId, runCases[0], Passed);
        var appendPid = await WaitForWaiterBlockedByAsync(world, holderPid);
        var pendingClose = world.CloseRunAsync(runId);
        await WaitForWaiterBlockedByAsync(world, appendPid);
        pendingClose.IsCompleted.ShouldBeFalse("the close waits for the append that holds the run lock");
        await stall.CommitAsync(TestContext.Current.CancellationToken);

        var appended = await pendingAppend;
        var closed = await pendingClose;
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var resultId = appended.Body.GetProperty("result_id").GetGuid();
        (await StoredRowsAsync(world, runId)).Single().ResultId.ShouldBe(resultId);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_id = '{runId:D}'")).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"append-first: append={(int)appended.Status} close={(int)closed.Status} result-in-snapshot=true"));
    }

    [Fact]
    public async Task Close_RacingAppend_CloseFirst_IsRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, runCases) = await CreateRunAsync(world, 1);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var close = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(holder, CloseSql(runId));
        var holderRevision = await PostgresTenancyFixture.ScalarAsync<Guid>(
            holder, $"select id from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var pendingAppend = AppendAsync(world, runId, runCases[0], Passed);
        await WaitForWaiterBlockedByAsync(world, holderPid);
        await close.CommitAsync(TestContext.Current.CancellationToken);

        var refused = await pendingAppend;
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("manual_run_closed");
        var receipt = await world.CloseRunAsync(runId);
        receipt.Status.ShouldBe(HttpStatusCode.OK, receipt.ErrorMessage);
        receipt.Body.GetProperty("manual_evidence_revision_id").GetGuid().ShouldBe(holderRevision);
        (await StoredRowsAsync(world, runId)).Single().ResultId.ShouldBeNull();
        (await world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"close-first: append={(int)refused.Status} receipt={(int)receipt.Status} revisions=1 results=0"));
    }

    [Fact]
    public async Task Close_RacingBind_BindFirst_PinsRelease()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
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
        closed.Body.GetProperty("release_id").GetGuid().ShouldBe(world.ActiveRelease);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var componentsHash = await world.ScalarAsync<string>(
            $"select release_components_hash from public.manual_evidence_revision where id = '{revisionId:D}'");
        componentsHash.ShouldStartWith("sha256:");
        (await OutboxCountAsync(world, runId)).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"bind-first: bind={(int)bound.Status} close={(int)closed.Status} release={world.ActiveRelease} components={componentsHash}"));
    }

    [Fact]
    public async Task Close_RacingBind_CloseFirst_BindRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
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
        var receipt = await world.CloseRunAsync(runId);
        receipt.Status.ShouldBe(HttpStatusCode.OK, receipt.ErrorMessage);
        receipt.Body.GetProperty("release_id").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        (await world.ScalarAsync<string>($"select coalesce(release_id::text, '') from public.manual_run where id = '{runId:D}'")).ShouldBe(string.Empty);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"close-first bind: bind={(int)refused.Status} close={(int)receipt.Status} release=null outbox=0"));
    }

    [Fact]
    public async Task Close_Parallel_TwoCloses_OneRevisionOneEvent()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        (await BindAsync(world, runId, world.ActiveRelease)).Status.ShouldBe(HttpStatusCode.OK);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var stall = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await PostgresTenancyFixture.ExecuteAsync(holder, $"select 1 from public.manual_run where id = '{runId:D}' for update");
        var holderPid = await PostgresTenancyFixture.ScalarAsync<int>(holder, "select pg_backend_pid()");
        var firstClose = world.CloseRunAsync(runId);
        var firstPid = await WaitForWaiterBlockedByAsync(world, holderPid);
        var secondClose = world.CloseRunAsync(runId);
        await WaitForWaiterBlockedByAsync(world, firstPid);
        await stall.CommitAsync(TestContext.Current.CancellationToken);

        var answers = await Task.WhenAll(firstClose, secondClose);

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.OK);
        var first = answers[0].Body.GetProperty("manual_evidence_revision_id").GetGuid();
        answers[1].Body.GetProperty("manual_evidence_revision_id").GetGuid().ShouldBe(first);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(1);
        (await OutboxCountAsync(world, runId)).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'"))
            .ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"parallel closes: revisions=1 outbox=1 audits=1 revision={first}"));
    }

    [Fact]
    public async Task Close_OutboxInsertFailure_RollsBackEverything()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        (await BindAsync(world, runId, world.ActiveRelease)).Status.ShouldBe(HttpStatusCode.OK);
        // The database is shared with classes that run in parallel, so the failure is scoped to this world's tenant.
        await world.ExecuteAsync($$"""
            create or replace function public.s765_reject_manual_close_outbox() returns trigger language plpgsql as $f$
            begin
                raise exception 'injected outbox failure' using errcode = 'P0001';
            end
            $f$;
            create trigger s765_reject_manual_close_outbox before insert on public.outbox
                for each row when (new.task_type = 'authoring.manual_run.closed' and new.org_id = '{{world.Org:D}}'::uuid)
                execute function public.s765_reject_manual_close_outbox();
            """);

        ApiAnswer failed;
        try
        {
            failed = await world.CloseRunAsync(runId);
        }
        finally
        {
            await world.ExecuteAsync(
                "drop trigger if exists s765_reject_manual_close_outbox on public.outbox; drop function if exists public.s765_reject_manual_close_outbox();");
        }

        failed.Status.ShouldBe(HttpStatusCode.InternalServerError);
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("open");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run where id = '{runId:D}' and closed_at is null and release_components_hash is null")).ShouldBe(1);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'"))
            .ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"outbox failure: status={(int)failed.Status} open=true revisions=0 outbox=0 audits=0"));
    }

    [Fact]
    public async Task Close_StatementCount_IsConstantAcrossCaseCounts()
    {
        var counter = new StatementCounter();
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts, services =>
            services.AddSingleton<ITenantDb>(sp =>
                new CountingTenantDb(new TenantDb(sp.GetRequiredService<ITenantScopeAccessor>()), counter)));
        var small = await SeedRunWithCasesAsync(world, "SMALL", 1);
        var large = await SeedRunWithCasesAsync(world, "LARGE", 500);

        var beforeSmall = counter.Statements;
        var smallClosed = await world.CloseRunAsync(small);
        var smallCount = counter.Statements - beforeSmall;
        var beforeLarge = counter.Statements;
        var largeClosed = await world.CloseRunAsync(large);
        var largeCount = counter.Statements - beforeLarge;

        smallClosed.Status.ShouldBe(HttpStatusCode.OK, smallClosed.ErrorMessage);
        largeClosed.Status.ShouldBe(HttpStatusCode.OK, largeClosed.ErrorMessage);
        smallClosed.Body.GetProperty("case_count").GetInt32().ShouldBe(1);
        largeClosed.Body.GetProperty("case_count").GetInt32().ShouldBe(500);
        smallCount.ShouldBeGreaterThan(0, "the counted commands came through the decorated ITenantDb");
        largeCount.ShouldBe(smallCount);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"statements 1-case={smallCount} 500-case={largeCount}"));
    }

    // 0176 closes a run only together with the revision that freezes it, so a statistical close writes both.
    private static string CloseSql(Guid runId) => string.Create(
        CultureInfo.InvariantCulture,
        $$"""
        with revision as (
            insert into public.manual_evidence_revision
                (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash)
            select gen_random_uuid(), r.org_id, r.project_id, r.id, r.release_id,
                   case when r.release_id is null then null else 'sha256:' || repeat('d', 64) end,
                   '[{"manual_test_case_id":"018f0000-0000-7000-8000-000000000001","authoring_version_id":"018f0000-0000-7000-8000-000000000002","run_case_id":"018f0000-0000-7000-8000-000000000003","result_id":null,"status":null,"executed_at":null,"files":[]}]'::jsonb,
                   'sha256:' || repeat('c', 64)
              from public.manual_run r
             where r.id = '{{runId:D}}'
            returning org_id, manual_run_id, closed_at, release_components_hash)
        update public.manual_run r
           set state = 'closed', closed_at = v.closed_at, release_components_hash = v.release_components_hash
          from revision v
         where r.org_id = v.org_id and r.id = v.manual_run_id
        """);

    private static async Task<Guid> SeedRunWithCasesAsync(ManualRunWorld world, string prefix, int count)
    {
        await world.SeedBulkCasesAsync(world.Item, prefix, count);
        var runId = Guid.CreateVersion7();
        await world.ExecuteAsync(
            $"""
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values ('{runId:D}', '{world.Org:D}', '{world.Project:D}', '{prefix}', 'bulk');
            insert into public.manual_run_case (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            select gen_random_uuid(), c.org_id, c.project_id, '{runId:D}', c.id, v.id,
                   row_number() over (order by c.id)
              from public.manual_test_case c
              join lateral (
                    select av.id from public.authoring_version av
                     where av.org_id = c.org_id and av.project_id = c.project_id and av.entity_id = c.id
                     order by av.version_no desc limit 1) v on true
             where c.org_id = '{world.Org:D}' and c.project_id = '{world.Project:D}' and c.code like '{prefix}-%';
            """);
        return runId;
    }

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

    /// <summary>Shared count of commands issued through the decorated <see cref="ITenantDb"/>.</summary>
    private sealed class StatementCounter
    {
        internal int Statements { get; set; }
    }

    /// <summary>A delegating <see cref="ITenantDb"/> counting every command issued through it.</summary>
    private sealed class CountingTenantDb(ITenantDb inner, StatementCounter counter) : ITenantDb
    {
        public DbConnection Connection => inner.Connection;

        public DbTransaction Transaction => inner.Transaction;

        public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            counter.Statements++;
            return inner.QueryAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            counter.Statements++;
            return inner.QuerySingleOrDefaultAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<int> ExecuteAsync(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            counter.Statements++;
            return inner.ExecuteAsync(sql, parameters, cancellationToken);
        }

        public Task<T?> ScalarAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            counter.Statements++;
            return inner.ScalarAsync<T>(sql, parameters, cancellationToken);
        }
    }
}
