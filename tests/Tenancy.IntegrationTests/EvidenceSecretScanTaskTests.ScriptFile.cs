// A generated script's page file has no run, so the scan resolves its policy from the row's own project. A clean
// outline becomes downloadable; one carrying a secret is flagged, or rejected, and no link is ever issued for it.
using System.Net;
using System.Text;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class EvidenceSecretScanTaskTests
{
    [Fact]
    public async Task Scan_ScriptOutlines_ServesTheCleanOneAndNeverTheOneCarryingASecret()
    {
        await using var upload = await ManualEvidenceUploadWorld.StartAsync(_fixture, hosts, _store);
        // The upload world owns the host; this view of it is not disposed.
        var world = new World(upload.Api, upload.Database, upload.Org, upload.Project, upload.RunId);
        var script = await ScriptFileSeed.SeedScriptAsync(_fixture, upload.Database, upload.Org, upload.Project);
        var clean = await SeedUnscannedOutlineAsync(world, script, "Checkout");
        var planted = await SeedUnscannedOutlineAsync(world, script, AwsPrefix + AwsBody);
        // Page files are sensitive, which the organisation admin may not read.
        var reader = upload.As(await upload.AddMemberAsync("test_maintainer"));
        (await upload.DownloadAsync(clean.ArtifactId, reader)).ErrorCode.ShouldBe(
            "artifact_state_conflict", "an unscanned page file is not served");

        await InvokeAsync(world, clean.ArtifactId);
        await InvokeAsync(world, planted.ArtifactId);

        (await ColumnAsync(world, clean.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Clean);
        var served = await upload.DownloadAsync(clean.ArtifactId, reader);
        served.Status.ShouldBe(HttpStatusCode.OK, served.ErrorMessage);
        (await ColumnAsync(world, planted.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Flagged);
        (await EventsAsync(world, planted.ArtifactId)).ShouldBe(
            [(SecretPatternClass.AwsAccessKey, 1, MaskingEventAction.Flagged)]);
        var refused = await upload.DownloadAsync(planted.ArtifactId, reader);
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("artifact_state_conflict");
        (await upload.DenialAuditsAsync(planted.ArtifactId)).ShouldBe(0);
    }

    [Fact]
    public async Task Scan_ScriptOutlineWithASecret_IsRejectedWhereTheProjectRejects()
    {
        await using var world = await StartAsync();
        await SeedKindPolicyAsync(
            world, rejectOnSecret: true, maxBytes: 65536, kind: ArtifactKind.A11ySnapshot,
            mediaType: ScriptFileSeed.JsonType);
        var script = await ScriptFileSeed.SeedScriptAsync(_fixture, world.Database, world.Org, world.Project);
        var planted = await SeedUnscannedOutlineAsync(world, script, AwsPrefix + AwsBody);

        await InvokeAsync(world, planted.ArtifactId);

        (await ColumnAsync(world, planted.ArtifactId, "state")).ShouldBe(ArtifactState.PendingDelete);
        (await ColumnAsync(world, planted.ArtifactId, "failure_code")).ShouldBe(ArtifactFailureCode.SecretRejected);
        (await ColumnAsync(world, planted.ArtifactId, "scan_state")).ShouldBe(ArtifactScanState.Flagged);
    }

    /// <summary>One ready, unscanned outline of the script, holding one node with the given accessible name.</summary>
    private async Task<Seeded> SeedUnscannedOutlineAsync(World world, Guid script, string name)
    {
        var seeded = await ScriptFileSeed.SeedFileAsync(
            _fixture,
            world.Database,
            _store,
            world.Org,
            world.Project,
            script,
            new ScriptFileOptions
            {
                ScanState = ArtifactScanState.Pending,
                Body = Encoding.UTF8.GetBytes($"{{\"role\":\"textbox\",\"name\":\"{name}\"}}"),
            });
        return new Seeded(seeded.ArtifactId, seeded.ObjectKey);
    }
}
