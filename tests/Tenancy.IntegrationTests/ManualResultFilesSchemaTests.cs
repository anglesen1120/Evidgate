using System.Globalization;
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database and size guarantees behind manual result files: the application role cannot change or delete a link,
/// the link trigger refuses a closed run or another run case's artifact, and the largest allowed revision
/// (500 cases x 10 files) still fits the 1 MiB results check.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesSchemaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task Link_AppRoleRefusesUpdateDelete_ClosedRunAndForeignRunCase_Raise23514()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (attached, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);
        var (siblingCase, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[1]);
        var (leftover, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);
        var appended = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [attached]);
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        var resultId = appended.Body.GetProperty("result_id").GetGuid();

        await AssertAppRefusalAsync(world, $"update public.manual_result_artifact set result_id = result_id where artifact_id = '{attached:D}'", "42501");
        await AssertAppRefusalAsync(world, $"delete from public.manual_result_artifact where artifact_id = '{attached:D}'", "42501");

        var foreignLink = Guid.CreateVersion7();
        var foreignSql = LinkSql(world, foreignLink, runId, runCases[0], resultId, siblingCase);
        var foreign = await AppErrorAsync(world, foreignSql);
        foreign.SqlState.ShouldBe("23514", "the trigger refuses an artifact of another run case");
        foreign.MessageText.ShouldContain("manual_evidence_foreign");

        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var closedLink = Guid.CreateVersion7();
        var closedSql = LinkSql(world, closedLink, runId, runCases[0], resultId, leftover);
        var refused = await AppErrorAsync(world, closedSql);
        refused.SqlState.ShouldBe("23514", "a link to a closed run is refused by the database");
        refused.MessageText.ShouldContain("manual_run_closed");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_result_artifact where id in ('{foreignLink:D}', '{closedLink:D}')")).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            "app update/delete=42501 foreign-case=23514 closed-run=23514 links-extra=0");
    }

    [Fact]
    public async Task LargestRevision_500CasesTimes10Files_Fits1MiBFrozenResults()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var caseIds = await world.SeedBulkCasesAsync(world.Item, "BIG", 500);
        var created = await world.CreateRunAsync(new { name = "Big run", build_label = "build-big", selection = new { case_ids = caseIds } });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Body.GetProperty("run_id").GetGuid();

        var checksum = "'sha256:' || repeat('a', 64)";
        await world.ExecuteAsync($"""
            insert into public.manual_result (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', c.id, 1, 'passed',
                   (select m.id from public.membership m
                     where m.org_id = '{world.Org:D}' and m.user_id = '{world.Admin:D}' and m.status = 'active' limit 1)
              from public.manual_run_case c
             where c.manual_run_id = '{runId:D}';

            insert into public.artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type, checksum,
               sensitivity, scan_state, state, bytes, file_name)
            select a.id, '{world.Org:D}', '{world.Project:D}', '{runId:D}', a.case_id, 'screenshot',
                   'org/{world.Org:D}/project/{world.Project:D}/input/' || a.id::text, 'image/png', {checksum},
                   'normal', 'pending', 'ready', 1048576, 'capture-with-a-long-name-' || a.n::text || '.png'
              from (select gen_random_uuid() as id, c.id as case_id, g.n
                      from public.manual_run_case c
                     cross join generate_series(1, 10) as g(n)
                     where c.manual_run_id = '{runId:D}') a;

            insert into public.manual_result_artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, result_id, artifact_id, sha256)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', c.id, r.id, a.id, a.checksum
              from public.manual_run_case c
              join public.manual_result r on r.manual_run_case_id = c.id
              join public.artifact a on a.manual_run_case_id = c.id
             where c.manual_run_id = '{runId:D}';
            """);

        var closed = await world.CloseRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        var stored = await world.ScalarAsync<string>(
            $"select results::text from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        var bytes = await world.ScalarAsync<int>(
            $"select octet_length(results::text) from public.manual_evidence_revision where manual_run_id = '{runId:D}'");
        var files = await world.ScalarAsync<long>(
            $"select sum(jsonb_array_length(e -> 'files')) from public.manual_evidence_revision v, jsonb_array_elements(v.results) e where v.manual_run_id = '{runId:D}'");
        bytes.ShouldBeLessThanOrEqualTo(1048576, "500 cases x 10 files must fit the frozen results check");
        stored.Length.ShouldBeGreaterThan(0);
        files.ShouldBe(5000);
        (await world.ScalarAsync<int>(
            $"select canonical_version::int from public.manual_evidence_revision where manual_run_id = '{runId:D}'")).ShouldBe(2);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"cases=500 files={files} results-bytes={bytes} limit=1048576"));
    }

    private static string LinkSql(ManualRunWorld world, Guid linkId, Guid runId, Guid runCaseId, Guid resultId, Guid artifactId)
    {
        var sha = AuthoringInputUploadWorld.Sha(AuthoringInputUploadWorld.Png());
        return $"""
            insert into public.manual_result_artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, result_id, artifact_id, sha256)
            values ('{linkId:D}', '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCaseId:D}',
                    '{resultId:D}', '{artifactId:D}', '{sha}')
            """;
    }

    private async Task AssertAppRefusalAsync(ManualRunWorld world, string sql, string sqlState)
    {
        var error = await AppErrorAsync(world, sql);
        error.SqlState.ShouldBe(sqlState, sql);
    }

    private async Task<PostgresException> AppErrorAsync(ManualRunWorld world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
        return (await scope.CaptureErrorAsync(sql))!;
    }
}
