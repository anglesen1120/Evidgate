using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance coverage for <c>POST /v1/runs/{r}/rerun</c> and the rerun link columns of <c>GET /v1/runs/{r}</c>
/// against the real host and PostgreSQL: full and failed-subset scope, refusal bodies, idempotency, lock ordering,
/// tenant/project boundaries and statement scaling.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class RerunRunTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;
    private readonly TenancyHostPool _hosts = hosts;

    private static Task<ApiAnswer> RerunAsync(
        World world,
        Guid parentRunId,
        string body = """{"rerun_scope":"full"}""",
        Action<HttpRequestHeaders>? caller = null,
        string? key = null,
        HttpClient? client = null) =>
        (client ?? world.Client).SendRawAsync(
            HttpMethod.Post,
            $"/v1/runs/{parentRunId:D}/rerun",
            caller ?? world.Admin,
            body,
            key ?? NewKey());

    private static async Task<ApiAnswer> GetRunAsync(World world, Guid runId) =>
        await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}", world.Admin);

    private static async Task ShouldBeListedAsync(World world, Guid child, Guid parent, string scope)
    {
        var page = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs?rerun_scope={scope}", world.Admin);
        page.Status.ShouldBe(HttpStatusCode.OK, page.ErrorMessage);
        var item = page.Body.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("run_id").GetGuid().ShouldBe(child);
        item.GetProperty("parent_run_id").GetGuid().ShouldBe(parent);
        item.GetProperty("rerun_scope").GetString().ShouldBe(scope);
    }

    private static async Task<Guid> CreateParentAsync(World world, Guid? manifestId = null)
    {
        var created = await RunCreationTests.CreateRunAsync(world, RunCreationTests.RunBody(manifestId ?? world.ManifestId));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("run_id");
    }

    private async Task ExecuteAsync(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<T> ScalarAsync<T>(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private async Task<List<string>> ColumnAsync(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var values = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private Task InsertPassedAttemptsAsync(World world, Guid runId, bool firstFailed = false) =>
        ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1,
                   case when pe.execution_key = (
                       select execution_key from public.planned_execution
                        where org_id = @org and run_id = @run order by execution_key limit 1)
                        then @first else 'passed' end,
                   case when pe.execution_key = (
                       select execution_key from public.planned_execution
                        where org_id = @org and run_id = @run order by execution_key limit 1)
                        then @first else 'passed' end
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org and pe.run_id = @run
            """,
            ("org", world.Org),
            ("run", runId),
            ("first", firstFailed ? "failed" : "passed"));

    private async Task<Guid> AddRevisionAsync(World world, Guid runId, string outcome = "has_failures")
    {
        var revision = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            select @rev, r.org_id, r.id,
                   coalesce((select max(er.revision_no) from public.evidence_revision er
                              where er.org_id = r.org_id and er.run_id = r.id), 0) + 1,
                   'complete', '{}', @outcome, 0, m.manifest_hash
              from public.run r
              join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
             where r.org_id = @org and r.id = @run
            """,
            ("rev", revision),
            ("org", world.Org),
            ("run", runId),
            ("outcome", outcome));
        return revision;
    }

    private Task PointAtRevisionAsync(World world, Guid runId, Guid revision) =>
        ExecuteAsync(
            world,
            "update public.run set current_evidence_revision_id = @rev where org_id = @org and id = @run",
            ("rev", revision),
            ("org", world.Org),
            ("run", runId));

    private Task SetStateAsync(World world, Guid runId, string state) =>
        ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.run set state = @state where org_id = @org and id = @run;
            set session_replication_role = origin;
            """,
            ("state", state),
            ("org", world.Org),
            ("run", runId));

    private async Task<(long Runs, long Planned, long Slots, long Outbox, long RerunAudits)> SnapshotAsync(World world) =>
        (await ScalarAsync<long>(world, "select count(*) from public.run where org_id = @org", ("org", world.Org)),
         await ScalarAsync<long>(world, "select count(*) from public.planned_execution where org_id = @org", ("org", world.Org)),
         await ScalarAsync<long>(world, "select count(*) from public.producer_slot where org_id = @org", ("org", world.Org)),
         await ScalarAsync<long>(world, "select count(*) from public.outbox where org_id = @org", ("org", world.Org)),
         await ScalarAsync<long>(world, "select count(*) from public.audit_log where org_id = @org and action = 'run.rerun'", ("org", world.Org)));

    [Theory]
    [InlineData("complete")]
    [InlineData("incomplete")]
    [InlineData("canceled")]
    public async Task FullRerun_OfParentInAnyState_CopiesPinsAndAudits(string state)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await InsertPassedAttemptsAsync(world, parent, firstFailed: true);
        var revision = await AddRevisionAsync(world, parent);
        await PointAtRevisionAsync(world, parent, revision);
        await SetStateAsync(world, parent, state);

        var answer = await RerunAsync(world, parent);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        answer.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(parent);
        answer.Body.GetProperty("rerun_scope").GetString().ShouldBe("full");
        answer.Body.GetProperty("state").GetString().ShouldBe("queued");
        answer.Body.GetProperty("unverified_ref").GetBoolean().ShouldBeFalse();
        answer.Body.TryGetProperty("config", out var responseConfig).ShouldBeTrue();
        responseConfig.GetProperty("run_id").GetGuid().ShouldBe(child);

        const string pins = """
            select manifest_id::text || '|' || suite_revision_id::text || '|' || environment_revision_id::text || '|'
                   || coalesce(policy_revision_id::text, '') || '|' || late_window_minutes::text || '|'
                   || ((extract(epoch from (collection_deadline_at - created_at)) * 1000000)::bigint)::text
            from public.run where org_id = @org and id = @run
            """;
        (await ScalarAsync<string>(world, pins, ("org", world.Org), ("run", child)))
            .ShouldBe(await ScalarAsync<string>(world, pins, ("org", world.Org), ("run", parent)));

        var parentConfig = JsonNode.Parse(await ScalarAsync<string>(
            world, "select capture_config::text from public.run where org_id = @org and id = @run",
            ("org", world.Org), ("run", parent)))!.AsObject();
        var childConfig = JsonNode.Parse(await ScalarAsync<string>(
            world, "select capture_config::text from public.run where org_id = @org and id = @run",
            ("org", world.Org), ("run", child)))!.AsObject();
        childConfig["run_id"]!.GetValue<string>().ShouldBe(child.ToString("D"));
        childConfig["run_id"] = parentConfig["run_id"]!.DeepClone();
        JsonNode.DeepEquals(parentConfig, childConfig).ShouldBeTrue("only run_id may differ in the copied config");
        JsonNode.DeepEquals(JsonNode.Parse(responseConfig.GetRawText()), childConfig).ShouldBeTrue();

        var got = await GetRunAsync(world, child);
        got.Status.ShouldBe(HttpStatusCode.OK, got.ErrorMessage);
        got.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(parent);
        got.Body.GetProperty("rerun_scope").GetString().ShouldBe("full");
        await ShouldBeListedAsync(world, child, parent, "full");

        var audit = await ScalarAsync<string>(
            world,
            """
            select actor_type || '|' || actor_id || '|' || (metadata ->> 'parent_run_id') || '|'
                   || (metadata ->> 'rerun_scope') || '|' || coalesce(metadata ->> 'source_evidence_revision_id', '')
              from public.audit_log
             where org_id = @org and action = 'run.rerun' and object_type = 'run' and object_id = @object
            """,
            ("org", world.Org),
            ("object", child.ToString("D")));
        audit.ShouldBe($"user|{world.User:D}|{parent:D}|full|{revision:D}");
    }

    [Fact]
    public async Task FailedSubset_SelectsLatestAdmittedFailures_AndFullRerunOfSubsetIsWholeManifest()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, cases: 4, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await ExecuteAsync(
            world,
            """
            with ranked as (
                select pe.execution_key, pe.case_revision_id, pe.org_id, pe.run_id,
                       row_number() over (order by pe.shard_id, pe.execution_key) - 1 as ord
                  from public.planned_execution pe
                 where pe.org_id = @org and pe.run_id = @run
            ),
            staged as (
                select r.*,
                       case r.ord when 0 then 'failed' when 1 then 'passed' when 2 then 'failed'
                                  when 3 then 'error' when 4 then 'timed_out' when 5 then 'blocked'
                                  else 'passed' end as status
                  from ranked r where r.ord < 7
            )
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), s.org_id, s.run_id, s.execution_key, tr.case_id, 1, s.status, s.status
              from staged s
              join public.test_revision tr on tr.org_id = s.org_id and tr.id = s.case_revision_id
            """,
            ("org", world.Org),
            ("run", parent));
        await ExecuteAsync(
            world,
            """
            with ranked as (
                select pe.execution_key, pe.case_revision_id, pe.org_id, pe.run_id,
                       row_number() over (order by pe.shard_id, pe.execution_key) - 1 as ord
                  from public.planned_execution pe
                 where pe.org_id = @org and pe.run_id = @run
            )
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), r.org_id, r.run_id, r.execution_key, tr.case_id, 2, 'passed', 'passed'
              from ranked r
              join public.test_revision tr on tr.org_id = r.org_id and tr.id = r.case_revision_id
             where r.ord = 2
            """,
            ("org", world.Org),
            ("run", parent));
        var revision = await AddRevisionAsync(world, parent);
        await PointAtRevisionAsync(world, parent, revision);

        var expected = await ColumnAsync(
            world,
            """
            select execution_key from (
                select pe.execution_key, row_number() over (order by pe.shard_id, pe.execution_key) - 1 as ord
                  from public.planned_execution pe where pe.org_id = @org and pe.run_id = @run
            ) ranked where ord in (0, 3, 4, 5) order by execution_key
            """,
            ("org", world.Org),
            ("run", parent));

        var answer = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        answer.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(parent);
        answer.Body.GetProperty("rerun_scope").GetString().ShouldBe("failed_subset");
        (await GetRunAsync(world, child)).Body.GetProperty("rerun_scope").GetString().ShouldBe("failed_subset");
        await ShouldBeListedAsync(world, child, parent, "failed_subset");

        var selected = await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run order by execution_key",
            ("org", world.Org),
            ("run", child));
        selected.ShouldBe(expected);
        (await ScalarAsync<long>(world, "select count(*) from public.planned_execution where org_id = @org and run_id = @run and required", ("org", world.Org), ("run", child)))
            .ShouldBe(4);
        var slots = await ColumnAsync(
            world,
            "select producer_id from public.producer_slot where org_id = @org and run_id = @run order by shard_index",
            ("org", world.Org),
            ("run", child));
        slots.ShouldBe(["shard-1", "shard-2"]);
        (await ScalarAsync<long>(
            world,
            "select count(distinct shard_id) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", child))).ShouldBe(2);

        var full = await RerunAsync(world, child);

        full.Status.ShouldBe(HttpStatusCode.Created, full.ErrorMessage);
        var whole = full.Id("run_id");
        full.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(child);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", whole))).ShouldBe(8);
    }

    [Fact]
    public async Task Refusals_InvalidScopeEmptySubsetAndMissingRevision_Are422AndPersistNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var noRevisionParent = await CreateParentAsync(world);
        var passedParent = await CreateParentAsync(world);
        await InsertPassedAttemptsAsync(world, passedParent);
        await PointAtRevisionAsync(world, passedParent, await AddRevisionAsync(world, passedParent));
        var before = await SnapshotAsync(world);

        foreach (var body in new[] { """{"rerun_scope":"bad"}""", "{}", """{"rerun_scope":"full","selection":[]}""", """{"rerun_scope":5}""" })
        {
            var refused = await RerunAsync(world, noRevisionParent, body);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            refused.ErrorCode.ShouldBe("invalid_scope");
        }

        var noRevision = await RerunAsync(world, noRevisionParent, """{"rerun_scope":"failed_subset"}""");
        noRevision.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        noRevision.ErrorCode.ShouldBe("no_source_revision");

        var empty = await RerunAsync(world, passedParent, """{"rerun_scope":"failed_subset"}""");
        empty.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        empty.ErrorCode.ShouldBe("rerun_scope_empty");

        (await SnapshotAsync(world)).ShouldBe(before);
    }

    [Fact]
    public async Task Idempotency_TwentyParallelRequestsOneKey_OneRunAndScopeOrParentMismatch409()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var key = NewKey();
        var answers = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => RerunAsync(world, parent, key: key)));

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.Created);
        var runIds = answers.Select(answer => answer.Id("run_id")).Distinct().ToArray();
        runIds.Length.ShouldBe(1);
        var rerun = runIds[0];
        (await ScalarAsync<long>(world, "select count(*) from public.run where org_id = @org", ("org", world.Org))).ShouldBe(2);
        (await ScalarAsync<long>(world, "select count(*) from public.producer_slot where org_id = @org and run_id = @run", ("org", world.Org), ("run", rerun)))
            .ShouldBe(2);

        var differentScope = await RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""", key: key);
        differentScope.Status.ShouldBe(HttpStatusCode.Conflict);
        differentScope.ErrorCode.ShouldBe("idempotency_conflict");

        var otherParent = await CreateParentAsync(world);
        var differentParent = await RerunAsync(world, otherParent, key: key);
        differentParent.Status.ShouldBe(HttpStatusCode.Conflict);
        differentParent.ErrorCode.ShouldBe("idempotency_conflict");
        (await ScalarAsync<long>(world, "select count(*) from public.run where org_id = @org", ("org", world.Org))).ShouldBe(3);
    }

    [Fact]
    public async Task RevisionArrivingUnderRowLock_StoredRevisionAndSelectionAgree()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await InsertPassedAttemptsAsync(world, parent, firstFailed: true);
        await PointAtRevisionAsync(world, parent, await AddRevisionAsync(world, parent));
        var changedKey = (await ColumnAsync(
            world,
            """
            select execution_key from (
                select pe.execution_key, row_number() over (order by pe.execution_key) as rn
                  from public.planned_execution pe where pe.org_id = @org and pe.run_id = @run
            ) ranked where rn = 2
            """,
            ("org", world.Org),
            ("run", parent))).Single();
        await ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 2, 'error', 'error'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org and pe.run_id = @run and pe.execution_key = @key
            """,
            ("org", world.Org),
            ("run", parent),
            ("key", changedKey));
        var laterRevision = await AddRevisionAsync(world, parent);

        await using var blocker = await _fixture.OpenSuperuserAsync(world.Database);
        await using var tx = await blocker.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var update = blocker.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = "update public.run set current_evidence_revision_id = @rev where org_id = @org and id = @run";
            update.Parameters.AddWithValue("rev", laterRevision);
            update.Parameters.AddWithValue("org", world.Org);
            update.Parameters.AddWithValue("run", parent);
            await update.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var pending = RerunAsync(world, parent, """{"rerun_scope":"failed_subset"}""");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        pending.IsCompleted.ShouldBeFalse("the rerun must wait on the parent row lock");
        await tx.CommitAsync(TestContext.Current.CancellationToken);

        var answer = await pending;

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var child = answer.Id("run_id");
        (await ScalarAsync<Guid>(world, "select source_evidence_revision_id from public.run where org_id = @org and id = @run",
            ("org", world.Org), ("run", child))).ShouldBe(laterRevision);
        (await ColumnAsync(world, "select execution_key from public.planned_execution where org_id = @org and run_id = @run order by execution_key",
            ("org", world.Org), ("run", child))).ShouldContain(changedKey);
        (await ScalarAsync<long>(world, "select count(*) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org), ("run", child))).ShouldBe(2);
    }

    [Fact]
    public async Task ForeignTenantSiblingProjectAndMemberWithoutCreate_AreRefused()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        var before = await ScalarAsync<long>(world, "select count(*) from public.run where org_id = @org", ("org", world.Org));

        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("rival"));
        var foreign = await RerunAsync(world, parent, caller: TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg));
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe("not_found");

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "other");
        await using var scopedHost = TenancyApiFactory.WithPrincipal(
            _fixture.AppConnectionString(world.Database), world.Org, sibling, RequestPrincipal.Member(world.User));
        using var scoped = scopedHost.CreateClient();
        var crossProject = await RerunAsync(world, parent, caller: world.Admin, client: scoped);
        crossProject.Status.ShouldBe(HttpStatusCode.NotFound);
        crossProject.ErrorCode.ShouldBe("not_found");

        var viewer = await RegistryApi.AddMemberAsync(_fixture, world.Database, world.Org, "viewer");
        var refused = await RerunAsync(
            world, parent, caller: TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org));
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("forbidden");
        (await ScalarAsync<long>(world, "select count(*) from public.run where org_id = @org", ("org", world.Org))).ShouldBe(before);
    }
}
