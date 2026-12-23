using System.Net;
using System.Text.Json;
using Evidgate.Modules.Orchestrator.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>QA boundary tests for the close route: body shapes, zero-result snapshots, draft refusal and another project's run.</summary>
public sealed partial class ManualRunCloseTests
{
    private static void HasDetail(ApiAnswer answer, string path, string reason) =>
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path
            && detail.GetProperty("reason").GetString() == reason);

    [Fact]
    public async Task Close_EmptyObjectBody_AndZeroResultRun_FreezesExplicitAbsenceForEveryCase()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, cases, _) = await CreateRunAsync(world, 3);
        var path = ManualRunWorld.RunPath(runId) + "/close";

        var closed = await world.Client.SendRawAsync(
            HttpMethod.Post,
            path,
            world.As(world.Admin),
            "{}",
            NewKey());

        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("run_id").GetGuid().ShouldBe(runId);
        closed.Body.GetProperty("release_id").ValueKind.ShouldBe(JsonValueKind.Null);
        closed.Body.GetProperty("case_count").GetInt32().ShouldBe(3);
        closed.Body.GetProperty("without_result_count").GetInt32().ShouldBe(3);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var hash = closed.Body.GetProperty("content_hash").GetString();

        var rows = await StoredRowsAsync(world, runId);
        rows.Count.ShouldBe(3);
        rows.Select(r => r.ManualTestCaseId).ShouldBe(cases.OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToArray());
        foreach (var row in rows)
        {
            row.ResultId.ShouldBeNull();
            row.Status.ShouldBeNull();
            row.ExecutedAt.ShouldBeNull();
            row.AuthoringVersionId.ShouldNotBe(Guid.Empty);
            row.RunCaseId.ShouldNotBe(Guid.Empty);
        }
        (await RecomputeHashAsync(world, runId, rows)).ShouldBe(hash);
        (await world.ScalarAsync<string>($"select content_hash from public.manual_evidence_revision where id = '{revisionId:D}'"))
            .ShouldBe(hash);
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("closed");
        (await world.ScalarAsync<string>(
            $"select v.release_id::text from public.manual_evidence_revision v where v.id = '{revisionId:D}' and v.release_id is null"))
            .ShouldBeNull();
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}' and metadata ->> 'manual_evidence_revision_id' = '{revisionId:D}'"))
            .ShouldBe(1);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Close_BodyShapesAndIdempotencyHeader_AreRefusedWithStructuredCodes_AndWriteNothing()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        var path = ManualRunWorld.RunPath(runId) + "/close";
        var admin = world.As(world.Admin);

        var noKey = await world.Client.SendAsync(HttpMethod.Post, path, admin);
        noKey.Status.ShouldBe(HttpStatusCode.BadRequest);
        noKey.ErrorCode.ShouldBe("request_invalid");
        HasDetail(noKey, "/Idempotency-Key", "required");

        var tooLongKey = await world.Client.SendAsync(
            HttpMethod.Post,
            path,
            admin,
            idempotencyKey: new string('k', 129));
        tooLongKey.Status.ShouldBe(HttpStatusCode.BadRequest);
        tooLongKey.ErrorCode.ShouldBe("request_invalid");
        HasDetail(tooLongKey, "/Idempotency-Key", "too_long");

        (string Body, string Path, string Reason)[] invalid =
        [
            ("null", "", "invalid_type"),
            ("\"x\"", "", "invalid_type"),
            ("1", "", "invalid_type"),
            ("[]", "", "invalid_type"),
            ("{", "", "invalid_json"),
            ("{\"a\":1,\"a\":2}", "", "invalid_json"),
            ("{\"unexpected\":true}", "/unexpected", "unknown_field"),
            ("{\"label\":\"build-1\"}", "/label", "unknown_field"),
        ];
        foreach (var (body, pointer, reason) in invalid)
        {
            var refused = await world.Client.SendRawAsync(HttpMethod.Post, path, admin, body, NewKey());
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
            refused.ErrorCode.ShouldBe("request_invalid", body);
            HasDetail(refused, pointer, reason);
        }

        var tooLarge = await world.Client.SendRawAsync(
            HttpMethod.Post,
            path,
            admin,
            new string('x', 65_536 + 1),
            NewKey());
        tooLarge.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        tooLarge.ErrorCode.ShouldBe("payload_too_large");

        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("open");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run where id = '{runId:D}' and closed_at is null and release_components_hash is null"))
            .ShouldBe(1);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'"))
            .ShouldBe(0);

        // Positive control: the same open, unmodified run closes with a valid key and no body.
        var accepted = await world.Client.SendAsync(HttpMethod.Post, path, admin, idempotencyKey: NewKey());
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Close_DraftReleaseRefusal_WritesNoRevisionAuditOrOutbox_AndRunRemainsOpenForRebind()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, _, _) = await CreateRunAsync(world, 1);
        await world.ExecuteAsync($"update public.manual_run set release_id = '{world.DraftRelease:D}' where id = '{runId:D}'");

        var refused = await world.CloseRunAsync(runId);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("release_not_active");
        (await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'")).ShouldBe("open");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run where id = '{runId:D}' and closed_at is null and release_components_hash is null and release_id = '{world.DraftRelease:D}'"))
            .ShouldBe(1);
        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(0);
        (await OutboxCountAsync(world, runId)).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.manual_run.close' and metadata ->> 'run_id' = '{runId:D}'"))
            .ShouldBe(0);

        // The refusal wrote nothing terminal: the open run can still rebind to an active release and close.
        (await BindAsync(world, runId, world.ActiveRelease)).Status.ShouldBe(HttpStatusCode.OK);
        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("release_id").GetGuid().ShouldBe(world.ActiveRelease);
        (await OutboxCountAsync(world, runId)).ShouldBe(1);
    }

    [Fact]
    public async Task Close_SiblingProjectRun_BindsAndPinsThatProjectsRelease()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.SiblingProject:D}/manual-runs",
            world.As(world.Admin),
            new
            {
                name = "Sibling close",
                build_label = "sib-1",
                selection = new { case_ids = new[] { world.SiblingCase } },
            },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        (await BindAsync(world, runId, world.SiblingRelease)).Status.ShouldBe(HttpStatusCode.OK);
        var closed = await world.CloseRunAsync(runId);

        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("release_id").GetGuid().ShouldBe(world.SiblingRelease);
        var revisionId = closed.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var expected = ReleaseComponentSet.Hash(
        [
            new ReleaseComponentSetMember("api", null, "sha256:" + new string('2', 64), world.SiblingEnvironmentRevision),
        ]);
        (await world.ScalarAsync<Guid>($"select project_id from public.manual_evidence_revision where id = '{revisionId:D}'"))
            .ShouldBe(world.SiblingProject);
        (await world.ScalarAsync<string>($"select release_components_hash from public.manual_evidence_revision where id = '{revisionId:D}'"))
            .ShouldBe(expected);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run where id = '{runId:D}' and project_id = '{world.SiblingProject:D}' and state = 'closed' and release_id = '{world.SiblingRelease:D}' and release_components_hash = '{expected}'"))
            .ShouldBe(1);
        (await OutboxCountAsync(world, runId)).ShouldBe(1);
    }

    [Fact]
    public async Task AppRole_RevisionInsertForAnotherProject_IsRefusedByProjectForeignKeyOrOpenRunTrigger()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (ownRun, _, _) = await CreateRunAsync(world, 1);
        var (siblingRun, _) = await world.SeedRunAsync(world.Org, world.SiblingProject, world.SiblingCase);
        var results = JsonSerializer.Serialize(new object[]
        {
            new
            {
                manual_test_case_id = Guid.CreateVersion7(),
                authoring_version_id = Guid.CreateVersion7(),
                run_case_id = Guid.CreateVersion7(),
                result_id = (Guid?)null,
                status = (string?)null,
                executed_at = (string?)null,
            },
        });

        // A revision row naming another project cannot point at this project's run (composite FK).
        (await AppRefusalAsync(
            world,
            $"insert into public.manual_evidence_revision (id, org_id, project_id, manual_run_id, results, content_hash) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.SiblingProject:D}', '{ownRun:D}', $json${results}$json$::jsonb, 'sha256:' || repeat('e', 64))"))
            .ShouldBe(PostgresErrorCodes.ForeignKeyViolation);

        // Even when the row and run projects agree, an open sibling run cannot receive a revision.
        (await AppCommitRefusalAsync(
            world,
            $"insert into public.manual_evidence_revision (id, org_id, project_id, manual_run_id, results, content_hash) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.SiblingProject:D}', '{siblingRun:D}', $json${results}$json$::jsonb, 'sha256:' || repeat('e', 64))"))
            .ShouldBe(PostgresErrorCodes.CheckViolation);

        (await world.ScalarAsync<long>($"select count(*) from public.manual_evidence_revision where manual_run_id in ('{ownRun:D}', '{siblingRun:D}')"))
            .ShouldBe(0);
    }
}
