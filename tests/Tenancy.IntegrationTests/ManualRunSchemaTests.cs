using System.Globalization;
using System.Net;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database guarantees behind a manual run (migration 0172): the application role cannot edit or delete an
/// appended result, a pinned case, a run or its state, and the triggers refuse the same edits to the owner too;
/// only the release column of an open run and the closed transition may change.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunSchemaTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualRunSchemaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Grants_ApplicationRole_CannotRewriteResultCaseOrRun_AndTriggersRefuseSuperuser()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseId = await world.CreateCaseAsync(world.Item, "Schema case");
        var created = await world.CreateRunAsync(new
        {
            name = "Schema run",
            build_label = "build-3",
            selection = new { case_ids = new[] { caseId } },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Body.GetProperty("run_id").GetGuid();
        var runCaseId = created.Body.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid();

        var appended = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCaseId, status = "passed" },
            NewKey());
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        var resultId = appended.Body.GetProperty("result_id").GetGuid();

        (await AppRefusalAsync(world, $"update public.manual_result set status = 'failed' where id = '{resultId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppRefusalAsync(world, $"delete from public.manual_result where id = '{resultId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppRefusalAsync(world, $"update public.manual_run_case set authoring_version_id = gen_random_uuid() where id = '{runCaseId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppRefusalAsync(world, $"update public.manual_run set state = 'closed', closed_at = now() where id = '{runId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppRefusalAsync(world, $"delete from public.manual_run where id = '{runId:D}'"))
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        (await CaptureSuperuserAsync(world, $"update public.manual_result set status = 'failed' where id = '{resultId:D}'"))
            .ShouldNotBeNull().SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await CaptureSuperuserAsync(world, $"update public.manual_run_case set authoring_version_id = gen_random_uuid() where id = '{runCaseId:D}'"))
            .ShouldNotBeNull().SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await CaptureSuperuserAsync(world, $"update public.manual_run set state = 'closed', closed_at = now() where id = '{runId:D}'"))
            .ShouldBeNull();
        (await CaptureSuperuserAsync(world, $"update public.manual_run set state = 'open', closed_at = null where id = '{runId:D}'"))
            .ShouldNotBeNull().SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        // The closed run's pinned set and its results cannot grow, even for a writer that skips every handler.
        (await CaptureSuperuserAsync(world, $"""
            insert into public.manual_run_case
                (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            select gen_random_uuid(), org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position + 1
              from public.manual_run_case where id = '{runCaseId:D}'
            """)).ShouldNotBeNull().SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        (await CaptureSuperuserAsync(world, $"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            select gen_random_uuid(), org_id, project_id, manual_run_id, manual_run_case_id, seq + 1, status, executed_by
              from public.manual_result where id = '{resultId:D}'
            """)).ShouldNotBeNull().SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        var state = await world.ScalarAsync<string>($"select state from public.manual_run where id = '{runId:D}'");
        state.ShouldBe("closed");
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"run={runId} app-role=42501 superuser=23514 state={state}"));
    }

    // A refused statement aborts its transaction, so every probe of the application role takes its own.
    private async Task<string> AppRefusalAsync(ManualRunWorld world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        return (await scope.CaptureErrorAsync(sql)).SqlState;
    }

    private static async Task<PostgresException?> CaptureSuperuserAsync(ManualRunWorld world, string sql)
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
}
