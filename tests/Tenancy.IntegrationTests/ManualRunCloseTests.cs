using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.ManualRuns;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Releases;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Closing a manual run into an immutable evidence revision (<c>POST /v1/manual-runs/{r}/close</c>): the frozen
/// snapshot and its recomputable hash, replay, bound releases, refusals, the audit row, the outbox wake-up and what
/// the Policy aggregate does with it.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunCloseTests : IClassFixture<TenancyHostPool>
{
    private const string Passed = "passed";
    private const string Failed = "failed";
    private const string Blocked = "blocked";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualRunCloseTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Close_FreezesLatestResults_SortedWithExplicitAbsence_AndHashRecomputes()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, cases, runCases) = await CreateRunAsync(world, 4);
        var passed = await AppendAsync(world, runId, runCases[0], Passed);
        var correctedFirst = await AppendAsync(world, runId, runCases[1], Failed);
        var corrected = await AppendAsync(world, runId, runCases[1], Passed);
        var blocked = await AppendAsync(world, runId, runCases[2], Blocked);

        var closed = await world.CloseRunAsync(runId);

        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("run_id").GetGuid().ShouldBe(runId);
        closed.Body.GetProperty("release_id").ValueKind.ShouldBe(JsonValueKind.Null);
        closed.Body.GetProperty("case_count").GetInt32().ShouldBe(4);
        closed.Body.GetProperty("without_result_count").GetInt32().ShouldBe(1);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var responseHash = closed.Body.GetProperty("content_hash").GetString()!;

        var rows = await StoredRowsAsync(world, runId);
        rows.Count.ShouldBe(4, "every pinned case once");
        rows.Select(r => r.ManualTestCaseId.ToString("D")).ShouldBe(
            rows.Select(r => r.ManualTestCaseId.ToString("D")).Order(StringComparer.Ordinal).ToArray());
        var byCase = rows.ToDictionary(r => r.ManualTestCaseId);
        byCase[cases[0]].ResultId.ShouldBe(passed.Body.GetProperty("result_id").GetGuid());
        byCase[cases[0]].Status.ShouldBe(Passed);
        byCase[cases[1]].ResultId.ShouldBe(corrected.Body.GetProperty("result_id").GetGuid());
        byCase[cases[1]].ResultId.ShouldNotBe(correctedFirst.Body.GetProperty("result_id").GetGuid());
        byCase[cases[2]].ResultId.ShouldBe(blocked.Body.GetProperty("result_id").GetGuid());
        byCase[cases[3]].ResultId.ShouldBeNull();
        byCase[cases[3]].Status.ShouldBeNull();
        byCase[cases[3]].ExecutedAt.ShouldBeNull();
        foreach (var row in rows.Where(r => r.ResultId is not null))
        {
            row.ExecutedAt.ShouldNotBeNull();
            row.ExecutedAt!.Length.ShouldBe(27);
            row.ExecutedAt.EndsWith('Z').ShouldBeTrue();
        }

        byCase[cases[0]].ExecutedAt!.ShouldMatch(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{6}Z$");

        var storedHash = await world.ScalarAsync<string>(
            $"select content_hash from public.manual_evidence_revision where id = '{revisionId:D}'");
        var recomputed = await RecomputeHashAsync(world, runId, rows);
        recomputed.ShouldBe(storedHash, "the hash recomputes from the stored row alone");
        responseHash.ShouldBe(storedHash);

        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("closed");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run r join public.manual_evidence_revision v on v.manual_run_id = r.id where r.id = '{runId:D}' and r.closed_at = v.closed_at and r.release_components_hash is null"))
            .ShouldBe(1);
        (await OutboxCountAsync(world, runId)).ShouldBe(0, "an unbound close announces nothing");
        var audit = await world.ScalarAsync<string>(
            $"select metadata::text from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'");
        using var auditDoc = JsonDocument.Parse(audit);
        auditDoc.RootElement.GetProperty("manual_evidence_revision_id").GetString().ShouldBe(revisionId.ToString("D"));
        auditDoc.RootElement.TryGetProperty("release_id", out _).ShouldBeFalse();

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"run={runId} revision={revisionId} cases=4 absent=1 hash={storedHash}"));
    }

    [Fact]
    public async Task Close_Replay_ReturnsStoredReceipt_AndWritesNothing()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 2);
        var first = await world.CloseRunAsync(runId);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);

        var replay = await world.CloseRunAsync(runId);

        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Body.GetProperty("manual_evidence_revision_id").GetGuid()
            .ShouldBe(first.Body.GetProperty("manual_evidence_revision_id").GetGuid());
        replay.Body.GetProperty("content_hash").GetString().ShouldBe(first.Body.GetProperty("content_hash").GetString());
        replay.Body.GetProperty("case_count").GetInt32().ShouldBe(2);
        replay.Body.GetProperty("without_result_count").GetInt32().ShouldBe(2);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'"))
            .ShouldBe(1, "a replay is not audited");

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"run={runId} replay=200 revisions=1 audits=1"));
    }

    [Fact]
    public async Task Close_ClosedRunWithoutRevision_409()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        // Replica session role skips the deferred trigger so a closed run without a revision can be probed.
        await world.ExecuteAsync(
            $"set session_replication_role = replica; update public.manual_run set state = 'closed', closed_at = now() where id = '{runId:D}'; set session_replication_role = default;");

        var closed = await world.CloseRunAsync(runId);

        closed.Status.ShouldBe(HttpStatusCode.Conflict);
        closed.ErrorCode.ShouldBe("manual_run_closed");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"closed-without-revision={(int)closed.Status} code={closed.ErrorCode}"));
    }

    [Fact]
    public async Task Close_BoundActiveRelease_PinsReleaseHashAndEnqueuesEvent()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        var release = Guid.CreateVersion7();
        var digest = "sha256:" + new string('4', 64);
        await world.ExecuteAsync(
            $"""
            insert into public.release (id, org_id, project_id, name, created_by)
            values ('{release:D}', '{world.Org:D}', '{world.Project:D}', 'pinned-set', 'seed');
            insert into public.release_component (id, org_id, release_id, component_key, label, digest, environment_revision_id) values
              (gen_random_uuid(), '{world.Org:D}', '{release:D}', 'web', 'nightly', null, null),
              (gen_random_uuid(), '{world.Org:D}', '{release:D}', 'api', null, '{digest}', '{world.EnvironmentRevision:D}');
            update public.release set state = 'active' where id = '{release:D}';
            """);
        (await BindAsync(world, runId, release)).Status.ShouldBe(HttpStatusCode.OK);

        var closed = await world.CloseRunAsync(runId);

        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("release_id").GetGuid().ShouldBe(release);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var componentsHash = await world.ScalarAsync<string>(
            $"select release_components_hash from public.manual_evidence_revision where id = '{revisionId:D}'");
        componentsHash.ShouldBe(ReleaseComponentSet.Hash(
        [
            new ReleaseComponentSetMember("api", null, digest, world.EnvironmentRevision),
            new ReleaseComponentSetMember("web", "nightly", null, null),
        ]));
        var rows = await StoredRowsAsync(world, runId);
        (await RecomputeHashAsync(world, runId, rows)).ShouldBe(closed.Body.GetProperty("content_hash").GetString()!);

        (await OutboxCountAsync(world, runId)).ShouldBe(1);
        var payload = await world.ScalarAsync<string>(
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = 'authoring.manual_run.closed' and aggregate_id = '{runId:D}'");
        using var doc = JsonDocument.Parse(payload);
        doc.RootElement.GetProperty("release_id").GetGuid().ShouldBe(release);
        doc.RootElement.GetProperty("manual_run_id").GetGuid().ShouldBe(runId);
        doc.RootElement.GetProperty("manual_evidence_revision_id").GetGuid().ShouldBe(revisionId);
        (await world.ScalarAsync<string>(
            $"select aggregate_type || '|' || idempotency_key from public.outbox where org_id = '{world.Org:D}' and aggregate_id = '{runId:D}'"))
            .ShouldBe($"manual_run|authoring:manual_run:closed:{runId:D}");

        var audit = await world.ScalarAsync<string>(
            $"select metadata::text from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'");
        using var auditDoc = JsonDocument.Parse(audit);
        auditDoc.RootElement.GetProperty("release_id").GetString().ShouldBe(release.ToString("D"));

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"bound run={runId} release={release} components={componentsHash} outbox=1"));
    }

    [Fact]
    public async Task Close_CasesAndResultsInsertedInReverseOrder_HashCoversTheCanonicalOrder()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var cases = (await world.SeedBulkCasesAsync(world.Item, "REV", 3)).OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal).ToArray();
        var runId = Guid.CreateVersion7();
        await world.ExecuteAsync(
            $"insert into public.manual_run (id, org_id, project_id, name, build_label) values ('{runId:D}', '{world.Org:D}', '{world.Project:D}', 'reverse', 'b1')");
        var appended = new List<(Guid Case, Guid Result)>();
        foreach (var (caseId, position) in cases.Select((id, index) => (id, index + 1)))
        {
            var runCase = Guid.CreateVersion7();
            await world.ExecuteAsync(
                $"""
                insert into public.manual_run_case (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
                select '{runCase:D}', v.org_id, v.project_id, '{runId:D}', v.entity_id, v.id, {position}
                  from public.authoring_version v
                 where v.org_id = '{world.Org:D}' and v.entity_id = '{caseId:D}'
                """);
            var result = await AppendAsync(world, runId, runCase, Passed);
            result.Status.ShouldBe(HttpStatusCode.Created, result.ErrorMessage);
            appended.Add((caseId, result.Body.GetProperty("result_id").GetGuid()));
        }

        var closed = await world.CloseRunAsync(runId);

        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var rows = await StoredRowsAsync(world, runId);
        var canonical = appended.OrderBy(a => a.Case.ToString("D"), StringComparer.Ordinal).ToArray();
        rows.Select(r => (r.ManualTestCaseId, r.ResultId!.Value)).ShouldBe(canonical);
        var hash = closed.Body.GetProperty("content_hash").GetString();
        (await RecomputeHashAsync(world, runId, rows)).ShouldBe(hash);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"reverse-inserted run={runId} stored-order=canonical hash={hash}"));
    }

    [Fact]
    public async Task Close_DraftRelease_422_AndForeignOrSiblingReleaseCannotBeBound()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        await world.ExecuteAsync($"update public.manual_run set release_id = '{world.DraftRelease:D}' where id = '{runId:D}'");

        var draft = await world.CloseRunAsync(runId);

        draft.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        draft.ErrorCode.ShouldBe("release_not_active");
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("open");
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);

        var foreign = await Should.ThrowAsync<PostgresException>(
            () => world.ExecuteAsync($"update public.manual_run set release_id = '{world.ForeignRelease:D}' where id = '{runId:D}'"));
        foreign.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        var sibling = await Should.ThrowAsync<PostgresException>(
            () => world.ExecuteAsync($"update public.manual_run set release_id = '{world.SiblingRelease:D}' where id = '{runId:D}'"));
        sibling.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"draft={(int)draft.Status} foreign={foreign.SqlState} sibling={sibling.SqlState} open=true"));
    }

    [Fact]
    public async Task Close_Refusals_ViewerAndService403_UnknownAndForeignRun404_NoKey400_Body422()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        var (foreignRun, _) = await world.SeedRunAsync(world.ForeignOrg, world.ForeignProject, world.ForeignCase);

        var viewer = await world.AddMemberAsync("viewer");
        var denied = await world.CloseRunAsync(runId, viewer);
        denied.Status.ShouldBe(HttpStatusCode.Forbidden);

        var serviceHeaders = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: ["manual_run:write", "authoring:read"]);
        var service = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/close",
            serviceHeaders,
            idempotencyKey: NewKey());
        service.Status.ShouldBe(HttpStatusCode.Forbidden, "a service credential is not a signed-in member");

        var unknown = await world.CloseRunAsync(Guid.CreateVersion7());
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        var foreign = await world.CloseRunAsync(foreignRun);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);

        var noKey = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/close",
            world.As(world.Admin));
        noKey.Status.ShouldBe(HttpStatusCode.BadRequest);

        var unknownMember = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/close",
            world.As(world.Admin),
            new { unexpected = true },
            NewKey());
        unknownMember.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var arrayBody = await world.Client.SendRawAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/close",
            world.As(world.Admin),
            "[]",
            NewKey());
        arrayBody.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("open");
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(0);

        // Positive control: a member holding manual_run:write closes its own run.
        var (allowedRun, _, _) = await CreateRunAsync(world, 1);
        var qa = await world.AddMemberAsync("qa_engineer");
        var allowed = await world.CloseRunAsync(allowedRun, qa);
        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.ErrorMessage);

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"viewer={(int)denied.Status} service={(int)service.Status} unknown={(int)unknown.Status} foreign={(int)foreign.Status} no-key={(int)noKey.Status} member={(int)unknownMember.Status} array={(int)arrayBody.Status} allowed={(int)allowed.Status}"));
    }

    [Fact]
    public async Task Close_AppRole_DeniesRevisionMutation_AndUnmatchedClose()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, cases, _) = await CreateRunAsync(world, 1);
        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var (openRunId, _, _) = await CreateRunAsync(world, 1);
        var (siblingRunId, _) = await world.SeedRunAsync(world.Org, world.SiblingProject, world.SiblingCase);
        var results = JsonSerializer.Serialize(new object[]
        {
            new
            {
                manual_test_case_id = cases[0],
                authoring_version_id = Guid.CreateVersion7(),
                run_case_id = Guid.CreateVersion7(),
                result_id = (Guid?)null,
                status = (string?)null,
                executed_at = (string?)null,
            },
        });

        (await AppRefusalAsync(world, $"update public.manual_evidence_revision set content_hash = 'sha256:' || repeat('e', 64) where id = '{revisionId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppRefusalAsync(world, $"delete from public.manual_evidence_revision where id = '{revisionId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        (await AppCommitRefusalAsync(
            world,
            $"insert into public.manual_evidence_revision (id, org_id, project_id, manual_run_id, results, content_hash) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{openRunId:D}', $json${results}$json$::jsonb, 'sha256:' || repeat('e', 64))"))
            .ShouldBe(PostgresErrorCodes.CheckViolation);

        (await AppRefusalAsync(
            world,
            $"insert into public.manual_evidence_revision (id, org_id, project_id, manual_run_id, results, content_hash) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{siblingRunId:D}', $json${results}$json$::jsonb, 'sha256:' || repeat('e', 64))"))
            .ShouldBe(PostgresErrorCodes.ForeignKeyViolation);

        (await AppCommitRefusalAsync(
            world,
            $"update public.manual_run set state = 'closed', closed_at = now() where id = '{openRunId:D}'"))
            .ShouldBe(PostgresErrorCodes.CheckViolation);

        (await world.ScalarAsync<string>($"select content_hash from public.manual_evidence_revision where id = '{revisionId:D}'")).ShouldStartWith("sha256:");
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{openRunId:D}'")).ShouldBe("open");

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"revision={revisionId} open={openRunId} sibling={siblingRunId} denies=42501,42501,23514,23503,23514"));
    }

    private static Task<ApiAnswer> BindAsync(ManualRunWorld world, Guid runId, Guid releaseId) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/release",
            world.As(world.Admin),
            new { release_id = releaseId },
            NewKey());

    private static Task<ApiAnswer> AppendAsync(ManualRunWorld world, Guid runId, Guid runCaseId, string status) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCaseId, status },
            NewKey());

    private static async Task<(Guid RunId, Guid[] Cases, Guid[] RunCases)> CreateRunAsync(ManualRunWorld world, int count)
    {
        var caseIds = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            caseIds.Add(await world.CreateCaseAsync(world.Item, $"Close case {i}"));
        }

        var created = await world.CreateRunAsync(new
        {
            name = "Close run",
            build_label = "build-close",
            selection = new { case_ids = caseIds.ToArray() },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Body.GetProperty("run_id").GetGuid();
        var runCaseByCase = created.Body.GetProperty("cases").EnumerateArray()
            .ToDictionary(c => c.GetProperty("manual_test_case_id").GetGuid(), c => c.GetProperty("run_case_id").GetGuid());
        return (runId, caseIds.ToArray(), caseIds.Select(id => runCaseByCase[id]).ToArray());
    }
    private static async Task<List<ManualSnapshotRow>> StoredRowsAsync(ManualRunWorld world, Guid runId)
    {
        var stored = await world.ScalarAsync<string>(
            $"select results::text from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        using var doc = JsonDocument.Parse(stored);
        return doc.RootElement.EnumerateArray().Select(e => new ManualSnapshotRow(
            e.GetProperty("manual_test_case_id").GetGuid(),
            e.GetProperty("authoring_version_id").GetGuid(),
            e.GetProperty("run_case_id").GetGuid(),
            e.GetProperty("result_id").ValueKind == JsonValueKind.Null ? null : e.GetProperty("result_id").GetGuid(),
            e.GetProperty("status").ValueKind == JsonValueKind.Null ? null : e.GetProperty("status").GetString(),
            e.GetProperty("executed_at").ValueKind == JsonValueKind.Null ? null : e.GetProperty("executed_at").GetString(),
            e.GetProperty("files").EnumerateArray().Select(f => new ManualSnapshotFile(
                f.GetProperty("artifact_id").GetGuid(),
                f.GetProperty("sha256").GetString()!)).ToList())).ToList();
    }

    private static async Task<string> RecomputeHashAsync(ManualRunWorld world, Guid runId, List<ManualSnapshotRow> rows)
    {
        var releaseText = await world.ScalarAsync<string>(
            $"select coalesce(release_id::text, '') from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        var components = await world.ScalarAsync<string>(
            $"select coalesce(release_components_hash, '') from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        Guid? releaseId = releaseText.Length == 0 ? null : Guid.Parse(releaseText);
        return ManualEvidenceSnapshot.ContentHash(runId, releaseId, components.Length == 0 ? null : components, rows);
    }

    private static Task<long> OutboxCountAsync(ManualRunWorld world, Guid runId) => world.ScalarAsync<long>(
        $"select count(*) from public.outbox where org_id = '{world.Org:D}' and task_type = 'authoring.manual_run.closed' and aggregate_id = '{runId:D}'");

    private async Task<string> AppRefusalAsync(ManualRunWorld world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        return (await scope.CaptureErrorAsync(sql)).SqlState;
    }

    private async Task<string> AppCommitRefusalAsync(ManualRunWorld world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await scope.ExecuteAsync(sql);
        return (await Should.ThrowAsync<PostgresException>(() => scope.CommitAsync())).SqlState;
    }
}
