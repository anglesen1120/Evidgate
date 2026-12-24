using System.Globalization;
using System.Net;
using Evidgate.Modules.Authoring.Application.Reports;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The manual_run report scope and the summary boundary: every refusal reason (two ids, unknown, open run, sibling
/// project, release), pinned content rather than the edited live case, and a foreign or cross-project caller.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualOutcomeReportTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualOutcomeReportTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ManualRunReport_Refusals_AndPinnedContentAfterCaseEdit()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Original title");
        var (runId, _) = await CreateRunAsync(world, "Pinned run", caseA);
        (await world.CloseRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);
        var (openRun, _) = await CreateRunAsync(world, "Still open", caseA);
        var (siblingRun, _) = await world.SeedRunAsync(world.Org, world.SiblingProject, world.SiblingCase);
        var (foreignRun, _) = await world.SeedRunAsync(world.ForeignOrg, world.ForeignProject, world.ForeignCase);
        var outboxBefore = await world.ScalarAsync<long>($"select count(*) from public.outbox where task_type = '{TestReportTasks.TaskType}' and org_id = '{world.Org:D}'");

        Refused(await ReportCreateAsync(world, "manual_run", [runId, Guid.CreateVersion7()], ["execution"]), "/selected_ids", "out_of_range");
        Refused(await ReportCreateAsync(world, "manual_run", [Guid.CreateVersion7()], ["execution"]), "/selected_ids", "unknown_selection");
        Refused(await ReportCreateAsync(world, "manual_run", [openRun], ["execution"]), "/selected_ids", "run_not_closed");
        Refused(await ReportCreateAsync(world, "manual_run", [siblingRun], ["execution"]), "/selected_ids", "unknown_selection");
        Refused(await ReportCreateAsync(world, "manual_run", [foreignRun], ["execution"]), "/selected_ids", "unknown_selection");
        Refused(await ReportCreateAsync(world, "manual_run", [runId], ["execution"], project: world.SiblingProject), "/selected_ids", "unknown_selection");
        Refused(await ReportCreateAsync(world, "release", [world.ActiveRelease], ["execution"]), "/scope_kind", "unsupported_scope");
        (await world.ScalarAsync<long>($"select count(*) from public.outbox where task_type = '{TestReportTasks.TaskType}' and org_id = '{world.Org:D}'")).ShouldBe(outboxBefore);

        await world.ExecuteAsync(string.Create(CultureInfo.InvariantCulture,
            $"update public.manual_test_case set title = 'Edited after the run' where id = '{caseA:D}';"));
        var payload = await BuildReportAsync(world, "manual_run", [runId], ["test_cases"]);
        var cases = Section(payload, "test_cases").GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("cases").EnumerateArray()).ToArray();
        cases.Length.ShouldBe(1);
        cases[0].GetProperty("title").GetString().ShouldBe("Original title");
        cases[0].GetProperty("steps")[0].GetProperty("action").GetString().ShouldBe("Open the screen");
    }

    [Fact]
    public async Task Summary_ForeignOrgAndCrossProjectCredential_Refused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseA = await world.CreateCaseAsync(world.Item, "Summary boundary case");
        var (runId, _) = await CreateRunAsync(world, "Visible run", caseA);
        (await world.CloseRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);
        var (foreignRun, _) = await world.SeedRunAsync(world.ForeignOrg, world.ForeignProject, world.ForeignCase);
        var foreignAdmin = await RegistryApi.AddMemberAsync(_fixture, world.Database, world.ForeignOrg, "tenant_admin");

        var ours = await SummaryAsync(world, runId);
        ours.Status.ShouldBe(HttpStatusCode.OK, ours.ErrorMessage);

        var foreignOnOurs = await SummaryAsync(world, runId, TenancyApiFactory.Resolved(user: foreignAdmin, orgHeader: world.ForeignOrg));
        foreignOnOurs.Status.ShouldBe(HttpStatusCode.NotFound);
        foreignOnOurs.ErrorCode.ShouldBe("not_found");

        var oursOnForeign = await SummaryAsync(world, foreignRun);
        oursOnForeign.Status.ShouldBe(HttpStatusCode.NotFound);
        oursOnForeign.ErrorCode.ShouldBe("not_found");

        var narrowed = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: world.SiblingProject,
            servicePermissions: ["authoring:read"]);
        (await SummaryAsync(world, runId, narrowed)).Status.ShouldBe(HttpStatusCode.Forbidden);
    }
}
