using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

public sealed partial class RerunRunTests
{
    [Fact]
    public async Task FailedSubset_KeepsParentShardAndRequired_AndRegistersOnlyTheSelectedShard()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var chosen = (await ColumnAsync(
            world,
            """
            select execution_key from public.planned_execution
             where org_id = @org and run_id = @run and shard_id = 'shard-2'
             order by execution_key limit 1
            """,
            ("org", world.Org),
            ("run", parent))).Single();
        await ExecuteAsync(
            world,
            "update public.planned_execution set required = false where org_id = @org and run_id = @run and execution_key = @key",
            ("org", world.Org),
            ("run", parent),
            ("key", chosen));
        await InsertPassedAttemptsAsync(world, parent);
        await ExecuteAsync(
            world,
            """
            update public.case_attempt
               set raw_status = 'failed', normalized_status = 'failed'
             where org_id = @org and run_id = @run and execution_key = @key and attempt_no = 1
            """,
            ("org", world.Org),
            ("run", parent),
            ("key", chosen));
        await PointAtRevisionAsync(world, parent, await AddRevisionAsync(world, parent));

        var answer = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        (await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", child))).ShouldBe([chosen]);
        const string shape = """
            select execution_key || '|' || case_revision_id::text || '|' || variant_hash || '|' || target_env
                   || '|' || shard_id || '|' || required::text
              from public.planned_execution
             where org_id = @org and run_id = @run and execution_key = @key
            """;
        (await ScalarAsync<string>(world, shape, ("org", world.Org), ("run", child), ("key", chosen)))
            .ShouldBe(await ScalarAsync<string>(world, shape, ("org", world.Org), ("run", parent), ("key", chosen)));
        (await ColumnAsync(
            world,
            "select shard_index::text || '|' || producer_id from public.producer_slot where org_id = @org and run_id = @run order by shard_index",
            ("org", world.Org),
            ("run", child))).ShouldBe(["2|shard-2"]);
    }

    [Fact]
    public async Task NoRevisionParent_FullRerunsAndFailedSubsetRefusesWithoutMutation()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await SetStateAsync(world, parent, "canceled");

        var full = await RerunAsync(world, parent);

        full.Status.ShouldBe(HttpStatusCode.Created, full.ErrorMessage);
        var child = full.Id("run_id");
        full.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(parent);
        full.Body.GetProperty("rerun_scope").GetString().ShouldBe("full");
        (await ScalarAsync<string>(
            world,
            "select coalesce(source_evidence_revision_id::text, '') from public.run where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", child))).ShouldBeEmpty();
        (await ScalarAsync<string>(
            world,
            "select coalesce(metadata ->> 'source_evidence_revision_id', '<absent>') from public.audit_log "
            + "where org_id = @org and action = 'run.rerun' and object_type = 'run' and object_id = @object",
            ("org", world.Org),
            ("object", child.ToString("D")))).ShouldBe("<absent>");
        (await ScalarAsync<string>(
            world,
            "select state from public.run where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", parent))).ShouldBe("canceled");
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", parent))).ShouldBe(4);

        var before = await SnapshotAsync(world);
        var refused = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("no_source_revision");
        (await SnapshotAsync(world)).ShouldBe(before);
    }

    [Fact]
    public async Task FailedSubset_AdmitsOnlyAttemptsBeforeTheRevision_AndPassedThenFailedWins()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var keys = await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run order by execution_key",
            ("org", world.Org),
            ("run", parent));
        keys.Count.ShouldBe(4);
        await InsertAttemptRowsAsync(
            world,
            parent,
            (keys[0], 1, "passed"),
            (keys[0], 2, "failed"),
            (keys[1], 1, "failed"),
            (keys[1], 2, "passed"),
            (keys[2], 1, "passed"),
            (keys[3], 1, "passed"));
        var revision = await AddRevisionAsync(world, parent);
        await PointAtRevisionAsync(world, parent, revision);
        await InsertLateFailedAttemptsAsync(world, parent, revision, (keys[1], 3), (keys[3], 2));

        var answer = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        (await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run order by execution_key",
            ("org", world.Org),
            ("run", child))).ShouldBe([keys[0]]);
        (await ScalarAsync<Guid>(
            world,
            "select source_evidence_revision_id from public.run where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", child))).ShouldBe(revision);
    }

    [Fact]
    public async Task FailedSubsetOfAFailedSubset_KeepsTheChainAndTheChildRevision()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var firstKey = (await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run order by execution_key limit 1",
            ("org", world.Org),
            ("run", parent))).Single();
        await InsertPassedAttemptsAsync(world, parent, firstFailed: true);
        await PointAtRevisionAsync(world, parent, await AddRevisionAsync(world, parent));
        var first = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var child = first.Id("run_id");
        (await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", child))).ShouldBe([firstKey]);

        await InsertAttemptRowsAsync(world, child, (firstKey, 1, "failed"));
        var secondRevision = await AddRevisionAsync(world, child);
        await PointAtRevisionAsync(world, child, secondRevision);

        var second = await RerunAsync(world, child, """{"rerun_scope":"failed_subset"}""");

        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        var grandchild = second.Id("run_id");
        second.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(child);
        (await ScalarAsync<Guid>(
            world,
            "select source_evidence_revision_id from public.run where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", grandchild))).ShouldBe(secondRevision);
        const string shape = "select shard_id || '|' || required::text from public.planned_execution where org_id = @org and run_id = @run and execution_key = @key";
        (await ScalarAsync<string>(world, shape, ("org", world.Org), ("run", grandchild), ("key", firstKey)))
            .ShouldBe(await ScalarAsync<string>(world, shape, ("org", world.Org), ("run", child), ("key", firstKey)));
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", grandchild))).ShouldBe(1);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.producer_slot where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", grandchild))).ShouldBe(1);
    }

    [Fact]
    public async Task UnknownParent_Is404NotFound_AndPersistsNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var before = await SnapshotAsync(world);

        var answer = await RerunAsync(world, Guid.CreateVersion7());

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.ErrorCode.ShouldBe("not_found");
        (await SnapshotAsync(world)).ShouldBe(before);
    }

    [Fact]
    public async Task InvalidScopeShapes_EmptyNullCaseAndUnknownMembers_Are422AndPersistNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var before = await SnapshotAsync(world);
        var bodies = new[]
        {
            string.Empty,
            """{"rerun_scope":null}""",
            """{"rerun_scope":"FULL"}""",
            """{"rerun_scope":true}""",
            """{"rerun_scope":"failed_subset","extra":true}""",
        };

        foreach (var body in bodies)
        {
            var refused = await RerunAsync(world, parent, body);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
            refused.ErrorCode.ShouldBe("invalid_scope", body);
        }

        (await SnapshotAsync(world)).ShouldBe(before);
    }

    [Fact]
    public async Task Idempotency_WhitespaceInsignificantBody_ReplaysTheOriginalRun()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var key = NewKey();

        var first = await RerunAsync(world, parent, """{"rerun_scope":"full"}""", key: key);
        var replay = await RerunAsync(world, parent, """ { "rerun_scope" : "full" } """, key: key);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id("run_id").ShouldBe(first.Id("run_id"));
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.run where org_id = @org",
            ("org", world.Org))).ShouldBe(2);
    }

    private Task InsertAttemptRowsAsync(
        World world,
        Guid runId,
        params (string Key, int AttemptNo, string Status)[] rows)
    {
        var values = string.Join(", ", rows.Select((_, i) => $"(@k{i}, @a{i}, @s{i})"));
        var parameters = rows.SelectMany((row, i) => new (string Name, object Value)[]
        {
            ($"k{i}", row.Key),
            ($"a{i}", row.AttemptNo),
            ($"s{i}", row.Status),
        }).ToArray();
        return ExecuteAsync(
            world,
            $$"""
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, v.execution_key, tr.case_id, v.attempt_no, v.status, v.status
              from (values {{values}}) as v(execution_key, attempt_no, status)
              join public.planned_execution pe
                on pe.org_id = @org and pe.run_id = @run and pe.execution_key = v.execution_key
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
            """,
            [("org", world.Org), ("run", runId), .. parameters]);
    }

    private Task InsertLateFailedAttemptsAsync(
        World world,
        Guid runId,
        Guid revision,
        params (string Key, int AttemptNo)[] rows)
    {
        var values = string.Join(", ", rows.Select((_, i) => $"(@k{i}, @a{i})"));
        var parameters = rows.SelectMany((row, i) => new (string Name, object Value)[]
        {
            ($"k{i}", row.Key),
            ($"a{i}", row.AttemptNo),
        }).ToArray();
        return ExecuteAsync(
            world,
            $$"""
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, created_at)
            select gen_random_uuid(), pe.org_id, pe.run_id, v.execution_key, tr.case_id, v.attempt_no,
                   'failed', 'failed', er.created_at + interval '1 second'
              from (values {{values}}) as v(execution_key, attempt_no)
              join public.planned_execution pe
                on pe.org_id = @org and pe.run_id = @run and pe.execution_key = v.execution_key
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
              join public.evidence_revision er
                on er.org_id = @org and er.run_id = @run and er.id = @rev
            """,
            [("org", world.Org), ("run", runId), ("rev", revision), .. parameters]);
    }
}
