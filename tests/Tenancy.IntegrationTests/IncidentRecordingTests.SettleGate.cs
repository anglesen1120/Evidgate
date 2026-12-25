using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The gate a reader asks before acting on an incident's context: captured, and every linked file still ready.
public sealed partial class IncidentRecordingTests
{
    [Fact]
    public async Task Gate_Usable_TrueWhenCapturedWithEveryLinkedFileReady_BeforeAndAfterSettling()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 1);
        var incident = recorded.Incidents[0];
        var attempt = recorded.Attempts[0];
        await SeedReadyArtifactAsync(world, 0, attempt, "trace");
        await SeedReadyArtifactAsync(world, 0, attempt, "dom_snapshot");
        var a11y = await SeedUploadedArtifactAsync(world, 0, "a11y_snapshot");
        (await CaptureAsync(world, incident)).ShouldBe(1);

        (await GateUsableAsync(world, world.Project, incident)).ShouldBeTrue(
            "the linked files are ready even though one kind was not captured yet");

        await SetArtifactStateAsync(world, a11y, "ready");
        await SetIncompleteWindowAsync(world, open: false);
        (await SettleRunAsync(world)).ShouldBe(1);

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("complete");
        (await GateUsableAsync(world, world.Project, incident)).ShouldBeTrue("the settled links stayed ready");
    }

    [Fact]
    public async Task Gate_Usable_FalseWhenALinkedFileIsNoLongerReady()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 2);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 2);
        var trace0 = await SeedReadyArtifactAsync(world, 0, recorded.Attempts[0], "trace");
        (await CaptureAsync(world, recorded.Incidents[0])).ShouldBe(1);
        var a11y1 = await SeedReadyArtifactAsync(world, 1, recorded.Attempts[1], "a11y_snapshot");
        (await CaptureAsync(world, recorded.Incidents[1])).ShouldBe(1);

        (await GateUsableAsync(world, world.Project, recorded.Incidents[0])).ShouldBeTrue();
        (await GateUsableAsync(world, world.Project, recorded.Incidents[1])).ShouldBeTrue();

        await SetArtifactStateAsync(world, trace0, "rejected");
        await SetArtifactStateAsync(world, a11y1, "pending_delete");

        (await GateUsableAsync(world, world.Project, recorded.Incidents[0])).ShouldBeFalse(
            "a rejected linked file is no longer usable");
        (await GateUsableAsync(world, world.Project, recorded.Incidents[1])).ShouldBeFalse(
            "a linked file pending deletion is no longer usable");
    }

    [Fact]
    public async Task Gate_Usable_FalseForUncapturedIncident_BeforeAndAfterSettling()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await InsertAgedUncapturedIncidentAsync(world, 0, minutesOld: 120);
        await SetIncompleteWindowAsync(world, open: false);

        (await GateUsableAsync(world, world.Project, incident)).ShouldBeFalse("nothing was captured");

        (await SettleRunAsync(world)).ShouldBe(1);

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        (await GateUsableAsync(world, world.Project, incident)).ShouldBeFalse(
            "a close without a capture provides no context to act on");
    }

    [Fact]
    public async Task Gate_Usable_FalseForAnotherProjectOrOrganisation()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 1);
        var incident = recorded.Incidents[0];
        await SeedReadyArtifactAsync(world, 0, recorded.Attempts[0], "trace");
        (await CaptureAsync(world, incident)).ShouldBe(1);
        (await GateUsableAsync(world, world.Project, incident)).ShouldBeTrue();

        var otherProject = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            world.Database,
            $"insert into public.project (id, org_id, name, slug) values ('{otherProject:D}', '{world.Org:D}', "
            + $"'other', 'other-{otherProject.ToString("N")[..8]}')");
        (await GateUsableAsync(world, otherProject, incident)).ShouldBeFalse("the incident belongs to another project");

        var foreignOrg = await CreateOrgAsync(world.Client, Guid.CreateVersion7(), Unique.Slug("gate-foreign"));
        (await GateUsableAsAsync(world, foreignOrg, world.Project, incident)).ShouldBeFalse(
            "the incident belongs to another organisation");
    }

    private static Task<bool> GateUsableAsync(World world, Guid projectId, Guid incidentId) =>
        GateUsableAsAsync(world, world.Org, projectId, incidentId);

    private static async Task<bool> GateUsableAsAsync(World world, Guid org, Guid projectId, Guid incidentId)
    {
        await using var caller = await ContractScope.BeginAsync(world.Api, org, readOnly: true);
        return await caller.Resolve<IIncidentContextGate>().UsableAsync(projectId, incidentId, Ct);
    }
}
