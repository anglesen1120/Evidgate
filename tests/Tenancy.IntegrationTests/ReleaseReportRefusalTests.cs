using System.Net;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.ManualOutcomeTestData;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Every refusal of a release report answers before anything is queued: the release state, the id count, an unknown,
/// foreign or sibling release with one answer, a caller without <c>decision:read</c>, and the release-only section on
/// scopes that have no components.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReleaseReportRefusalTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseReportRefusalTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task DraftRelease_IsRefusedAndQueuesNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var draft = await ReleaseReportSeed.SeedReleaseAsync(world, ReportTenant.Of(world), "v-draft", ["api"], active: false);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        Refused(await ReleaseReportDriver.CreateReleaseAsync(world, [draft]), "/selected_ids", "release_not_active");
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }

    [Fact]
    public async Task TwoReleaseIds_AreOutOfRangeAndQueueNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var tenant = ReportTenant.Of(world);
        var active = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-active", ["api"]);
        var draft = await ReleaseReportSeed.SeedReleaseAsync(world, tenant, "v-draft", ["api"], active: false);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        Refused(await ReleaseReportDriver.CreateReleaseAsync(world, [active, draft]), "/selected_ids", "out_of_range");
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }

    [Fact]
    public async Task SiblingAndForeignRelease_AnswerLikeARandomIdAndQueueNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        var sibling = await ReleaseReportDriver.CreateReleaseAsync(world, [world.SiblingRelease]);
        var foreign = await ReleaseReportDriver.CreateReleaseAsync(world, [world.ForeignRelease]);
        var random = await ReleaseReportDriver.CreateReleaseAsync(world, [Guid.CreateVersion7()]);

        Refused(sibling, "/selected_ids", "unknown_selection");
        Refused(foreign, "/selected_ids", "unknown_selection");
        Refused(random, "/selected_ids", "unknown_selection");
        CancelRunTestData.Envelope(sibling).ShouldBe(CancelRunTestData.Envelope(random));
        CancelRunTestData.Envelope(foreign).ShouldBe(CancelRunTestData.Envelope(random));
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }

    [Fact]
    public async Task ProjectTokenWithoutDecisionRead_IsForbiddenWithoutAnOracleAndQueuesNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var active = await ReleaseReportSeed.SeedReleaseAsync(world, ReportTenant.Of(world), "v-active", ["api"]);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);
        var token = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: ["authoring:write", "run:read"]);

        var existing = await ReleaseReportDriver.CreateReleaseAsync(world, [active], caller: token);
        var random = await ReleaseReportDriver.CreateReleaseAsync(world, [Guid.CreateVersion7()], caller: token);

        existing.Status.ShouldBe(HttpStatusCode.Forbidden, existing.ErrorMessage);
        existing.ErrorCode.ShouldBe("forbidden");
        random.Status.ShouldBe(HttpStatusCode.Forbidden, random.ErrorMessage);
        random.ErrorCode.ShouldBe("forbidden");
        CancelRunTestData.Envelope(random).ShouldBe(CancelRunTestData.Envelope(existing));
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }

    [Fact]
    public async Task AutomatedResultsOnFeatureNodes_IsUnsupportedAtItsSectionIndexAndQueuesNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        var refused = await ReleaseReportDriver.CreateAsync(
            world,
            new
            {
                scope_kind = ReportScopeKinds.FeatureNodes,
                selected_ids = new[] { world.Node },
                sections = new[] { ReportSectionIds.TestPlan, ReportSectionIds.AutomatedResults },
                language = "en",
            });

        Refused(refused, "/sections/1", "unsupported_section");
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }

    [Fact]
    public async Task AutomatedResultsOnManualRun_IsUnsupportedAtItsSectionIndexAndQueuesNothing()
    {
        await using var world = await ReleaseReportDriver.StartAsync(_fixture, _hosts);
        var caseId = await world.CreateCaseAsync(world.Item, "Closed manual case");
        var (runId, _) = await CreateRunAsync(world, "Closed run", caseId);
        (await world.CloseRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);
        var queued = await ReleaseReportDriver.QueuedCountAsync(world);

        var refused = await ReleaseReportDriver.CreateAsync(
            world,
            new
            {
                scope_kind = ReportScopeKinds.ManualRun,
                selected_ids = new[] { runId },
                sections = new[] { ReportSectionIds.AutomatedResults, ReportSectionIds.Execution },
                language = "en",
            });

        Refused(refused, "/sections/0", "unsupported_section");
        (await ReleaseReportDriver.QueuedCountAsync(world)).ShouldBe(queued);
    }
}
