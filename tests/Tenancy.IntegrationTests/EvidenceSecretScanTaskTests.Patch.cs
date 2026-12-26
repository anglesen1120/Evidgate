// A stored patch is written by the server for a project, so it has no run and its kind is capture-off for uploads. The
// background scan must still read it, under the kind's cap and the project's rejection switch.
using System.Text;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class EvidenceSecretScanTaskTests
{
    private const string PatchMediaType = "application/json";

    private static byte[] PatchBody(string name) =>
        Encoding.UTF8.GetBytes($"{{\"new_locator\":{{\"name\":\"{name}\",\"strategy\":\"text\"}},\"schema_version\":1}}");

    [Fact]
    public async Task Scan_RunlessPatch_WithoutAProjectRow_IsClean()
    {
        await using var world = await StartAsync();
        var seeded = await SeedAsync(
            world, ArtifactState.Ready, PatchBody("Save the order"), storeBody: true,
            kind: ArtifactKind.Patch, mediaType: PatchMediaType);

        await InvokeAsync(world, seeded.ArtifactId);

        (await ColumnAsync(world, seeded.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Clean);
        (await ColumnAsync(world, seeded.ArtifactId, "state")).ShouldBe(ArtifactState.Ready);
    }

    [Fact]
    public async Task Scan_RunlessPatch_WithAPlantedSecret_IsRejectedWhereTheProjectRejects()
    {
        await using var world = await StartAsync();
        await SeedKindPolicyAsync(
            world, rejectOnSecret: true, maxBytes: 65536, kind: ArtifactKind.Patch, mediaType: PatchMediaType);
        var seeded = await SeedAsync(
            world, ArtifactState.Ready, PatchBody(AwsPrefix + AwsBody), storeBody: true,
            kind: ArtifactKind.Patch, mediaType: PatchMediaType);

        await InvokeAsync(world, seeded.ArtifactId);

        (await ColumnAsync(world, seeded.ArtifactId, "state")).ShouldBe(ArtifactState.PendingDelete);
        (await ColumnAsync(world, seeded.ArtifactId, "failure_code")).ShouldBe(ArtifactFailureCode.SecretRejected);
        (await ColumnAsync(world, seeded.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Flagged);
        (await EventsAsync(world, seeded.ArtifactId)).ShouldBe(
            [(SecretPatternClass.AwsAccessKey, 1, MaskingEventAction.Rejected)]);
    }

    /// <summary>The cap still bounds the read of a kind no upload can use.</summary>
    [Fact]
    public async Task Scan_RunlessPatch_OverItsCap_Throws_AndStaysPending()
    {
        await using var world = await StartAsync();
        var seeded = await SeedAsync(
            world, ArtifactState.Ready, PatchBody(new string('z', 65536)), storeBody: true,
            kind: ArtifactKind.Patch, mediaType: PatchMediaType);

        await Should.ThrowAsync<InvalidOperationException>(() => InvokeAsync(world, seeded.ArtifactId));

        (await ColumnAsync(world, seeded.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Pending);
    }
}
