using System.Globalization;
using System.Net;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Immutability, uniqueness, cross-project composite foreign keys and closed-run result triggers on 0172.</summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunSchemaTests
{
    [Fact]
    public async Task Schema_RefusesImmutableFieldsDuplicatePinsClosedResultsAndCrossProjectFks()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var case1 = await world.CreateCaseAsync(world.Item, "Schema boundary one");
        var case2 = await world.CreateCaseAsync(world.Item, "Schema boundary two");
        var created = await world.CreateRunAsync(new
        {
            name = "Schema boundary run",
            build_label = "v1",
            selection = new { case_ids = new[] { case1, case2 } },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var runCases = created.Body.GetProperty("cases").EnumerateArray().ToArray();
        var runCase1 = runCases.First(c => c.GetProperty("manual_test_case_id").GetGuid() == case1).GetProperty("run_case_id").GetGuid();
        var runCase2 = runCases.First(c => c.GetProperty("manual_test_case_id").GetGuid() == case2).GetProperty("run_case_id").GetGuid();
        var version1 = await world.ScalarAsync<Guid>(
            $"select id from public.authoring_version where org_id = '{world.Org:D}' and project_id = '{world.Project:D}' and entity_kind = 'manual_test_case' and entity_id = '{case1:D}' order by version_no desc limit 1");
        var memberId = await world.ScalarAsync<Guid>(
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{world.Admin:D}'");

        async Task<PostgresException?> ProbeAsync(string sql)
        {
            try
            {
                await world.ExecuteAsync(sql);
                return null;
            }
            catch (PostgresException error)
            {
                return error;
            }
        }

        (await ProbeAsync($"update public.manual_run set name = 'changed' where id = '{runId:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"update public.manual_run set build_label = 'changed' where id = '{runId:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"update public.manual_run set environment_revision_id = '{world.EnvironmentRevision:D}' where id = '{runId:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"delete from public.manual_run where id = '{runId:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"delete from public.manual_run_case where id = '{runCase1:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"update public.manual_run_case set position = 99 where id = '{runCase1:D}'"))!
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        var duplicatePin = await ProbeAsync($"""
            insert into public.manual_run_case
                (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{case1:D}', '{version1:D}', 99)
            """);
        duplicatePin.ShouldNotBeNull();
        duplicatePin.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        duplicatePin.ConstraintName.ShouldBe("manual_run_case_case_key");

        var wrongVersion = await ProbeAsync($"""
            insert into public.manual_run_case
                (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{case2:D}', '{version1:D}', 99)
            """);
        wrongVersion.ShouldNotBeNull();
        wrongVersion.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        wrongVersion.ConstraintName.ShouldBe("manual_run_case_version_fk");

        var siblingRelease = await ProbeAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label, release_id)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'cross release', 'v1', '{world.SiblingRelease:D}')
            """);
        siblingRelease.ShouldNotBeNull();
        siblingRelease.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        siblingRelease.ConstraintName.ShouldBe("manual_run_release_fk");

        var siblingEnv = await ProbeAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label, environment_revision_id)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'cross env', 'v1', '{world.SiblingEnvironmentRevision:D}')
            """);
        siblingEnv.ShouldNotBeNull();
        siblingEnv.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        siblingEnv.ConstraintName.ShouldBe("manual_run_environment_revision_fk");

        var badStatus = await ProbeAsync($"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCase1:D}', 2, 'bogus', '{memberId:D}')
            """);
        badStatus.ShouldNotBeNull();
        badStatus.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        badStatus.ConstraintName.ShouldBe("manual_result_status_check");

        var noteOver = string.Concat(Enumerable.Repeat("\u00e9", 4001));
        var badNote = await ProbeAsync($"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, note, executed_by)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCase1:D}', 2, 'passed', '{noteOver}', '{memberId:D}')
            """);
        badNote.ShouldNotBeNull();
        badNote.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        badNote.ConstraintName.ShouldBe("manual_result_note_check");

        var foreignMember = await ProbeAsync($"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCase2:D}', 2, 'passed', gen_random_uuid())
            """);
        foreignMember.ShouldNotBeNull();
        foreignMember.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        foreignMember.ConstraintName.ShouldBe("manual_result_executed_by_fk");

        var labelOver = new string('a', 129);
        var decomposedLabel = string.Concat(Enumerable.Repeat("e\u0301", 128));
        (await ProbeAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'label over', '{labelOver}')
            """))!.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await ProbeAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'label nfd', '{decomposedLabel}')
            """))!.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        (await ProbeAsync($"update public.manual_run set state = 'closed', closed_at = now() where id = '{runId:D}'"))
            .ShouldBeNull();

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await scope.CaptureErrorAsync($"delete from public.manual_run_case where id = '{runCase1:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
            (await scope.CaptureErrorAsync($"""
                insert into public.manual_run (id, org_id, project_id, name, build_label, state)
                values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'born closed', 'v1', 'closed')
                """))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
            (await scope.CaptureErrorAsync($"update public.manual_run set release_id = '{world.ActiveRelease:D}' where id = '{runId:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            (await scope.CaptureErrorAsync($"update public.manual_run set state = 'open', closed_at = null where id = '{runId:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
            (await scope.CaptureErrorAsync($"""
                insert into public.manual_result
                    (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
                values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCase1:D}', 2, 'passed', '{memberId:D}')
                """))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        var closedResult = await ProbeAsync($"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{runCase1:D}', 2, 'passed', '{memberId:D}')
            """);
        closedResult.ShouldNotBeNull();
        closedResult.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        TestContext.Current.TestOutputHelper?.WriteLine(
            "schema 0172: immutable name/label/env/delete=23514; duplicate pin=23505 manual_run_case_case_key; wrong version=23503; " +
            "sibling release/env=23503; status/note/label checks=23514; app role delete case/insert state/reopen=42501; closed update release/app result/superuser result=23514");
    }
}
