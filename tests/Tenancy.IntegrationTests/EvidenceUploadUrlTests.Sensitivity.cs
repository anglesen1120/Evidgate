using System.Net;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The optional, raise-only <c>sensitivity</c> member of <c>POST /v1/artifacts/upload-url</c>: absent keeps the
/// kind policy's default, <c>sensitive</c> raises a <c>normal</c> policy, any other value is 422 with no row, the
/// stored value is returned and is part of the idempotency payload, and a raised row stays gated on download.
/// </summary>
public sealed partial class EvidenceUploadUrlTests
{
    /// <summary>The stored <c>sensitivity</c> of the row behind an upload-url answer.</summary>
    private Task<string> StoredSensitivityAsync(World world, ApiAnswer answer) =>
        ArtifactColumnAsync(world, answer.Id("artifact_id"), "sensitivity");

    /// <summary>The upload-url body with the optional <c>sensitivity</c> member written verbatim.</summary>
    private static object SensitiveBody(Guid runId, string? sensitivity) =>
        new
        {
            run_id = runId,
            producer_id = ProducerId,
            execution_key = ExecutionKey,
            attempt_no = 1,
            kind = "trace",
            media_type = ZipType,
            bytes = Cap,
            sha256 = Checksum,
            sensitivity,
        };

    [Fact]
    public async Task UploadUrl_SensitivityAbsent_KeepsTheNormalPolicyValue()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");

        var answer = await UploadUrlAsync(world, Body(runId), NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("sensitivity").ShouldBe("normal");
        (await StoredSensitivityAsync(world, answer)).ShouldBe("normal");
    }

    [Fact]
    public async Task UploadUrl_SensitivitySensitive_OverNormalPolicy_RaisesTheStoredValue()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");

        var answer = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("sensitivity").ShouldBe("sensitive");
        (await StoredSensitivityAsync(world, answer)).ShouldBe("sensitive");
    }

    [Fact]
    public async Task UploadUrl_PolicySensitive_MemberAbsent_StaysSensitive()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace", sensitivity: "sensitive");

        var answer = await UploadUrlAsync(world, Body(runId), NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Text("sensitivity").ShouldBe("sensitive");
        (await StoredSensitivityAsync(world, answer)).ShouldBe("sensitive");
    }

    [Fact]
    public async Task UploadUrl_SensitivityNormal_422_NoRow_ThenSensitiveAccepted()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");

        var refused = await UploadUrlAsync(world, SensitiveBody(runId, "normal"), NewKey());

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        (await ArtifactRowsAsync(world)).ShouldBe(0);
        (await SlotBindingAsync(world, runId)).ShouldBeNull();

        var accepted = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), NewKey());

        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        (await ArtifactRowsAsync(world)).ShouldBe(1);
        (await StoredSensitivityAsync(world, accepted)).ShouldBe("sensitive");
    }

    [Fact]
    public async Task UploadUrl_SensitivityRaised_ReaderWithoutReadSensitive_GetsNoDownloadUrl()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");
        var raised = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), NewKey());
        raised.Status.ShouldBe(HttpStatusCode.OK, raised.ErrorMessage);
        var artifactId = raised.Id("artifact_id");
        await MarkReadyAsync(world, artifactId);

        await using var readerHost = _hosts.WithPrincipal(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.Service(projectScope: null, [Permissions.Artifact.Read], credentialId: IngestTestWorld.OtherOwnerId),
            ObjectStorage);
        using var reader = readerHost.CreateClient();
        var denied = await reader.SendAsync(HttpMethod.Get, $"/v1/artifacts/{artifactId:D}/download-url", _ => { });

        denied.Status.ShouldBe(HttpStatusCode.Forbidden);
        denied.ErrorCode.ShouldBe("sensitivity_forbidden");

        await using var sensitiveHost = _hosts.WithPrincipal(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.Service(
                projectScope: null,
                [Permissions.Artifact.Read, Permissions.Artifact.ReadSensitive],
                credentialId: IngestTestWorld.OtherOwnerId),
            ObjectStorage);
        using var sensitiveReader = sensitiveHost.CreateClient();
        var granted = await sensitiveReader.SendAsync(
            HttpMethod.Get, $"/v1/artifacts/{artifactId:D}/download-url", _ => { });

        granted.Status.ShouldBe(HttpStatusCode.OK, granted.ErrorMessage);
    }

    [Fact]
    public async Task UploadUrl_Sensitivity_IdempotentRepeat_ReplaysTheStoredSensitivity()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");
        var key = NewKey();

        var first = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), key);
        var replay = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), key);

        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Id("artifact_id").ShouldBe(first.Id("artifact_id"));
        first.Text("sensitivity").ShouldBe("sensitive");
        replay.Text("sensitivity").ShouldBe("sensitive");
        (await ArtifactRowsAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task UploadUrl_Sensitivity_DifferentValueSameKey_409_AndFirstRowKept()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");
        var key = NewKey();

        var first = await UploadUrlAsync(world, Body(runId), key);
        var conflict = await UploadUrlAsync(world, SensitiveBody(runId, "sensitive"), key);

        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await ArtifactRowsAsync(world)).ShouldBe(1);
        (await StoredSensitivityAsync(world, first)).ShouldBe("normal");
    }

    [Fact]
    public async Task UploadUrl_SensitivitySensitive_AsCiToken_RaisesTheStoredValue()
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world, ExecutionKey);
        await InsertKindPolicyAsync(world, "trace");
        var ciHost = TenancyApiFactory.Ci(_fixture.AppConnectionString(world.Database), ObjectStorage);
        try
        {
            using var anonymous = ciHost.CreateClient();
            var admin = TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org);
            var (secret, _) = await IngestBearer.CreateTokenAsync(anonymous, admin, world.Project, "sensitivity");
            using var ci = await IngestBearer.BearerClientAsync(ciHost, anonymous, secret);

            var refused = await ci.SendAsync(HttpMethod.Post, "/v1/artifacts/upload-url", _ => { }, SensitiveBody(runId, "normal"), NewKey());
            var accepted = await ci.SendAsync(HttpMethod.Post, "/v1/artifacts/upload-url", _ => { }, SensitiveBody(runId, "sensitive"), NewKey());

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            refused.ErrorCode.ShouldBe("request_invalid");
            accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
            accepted.Text("sensitivity").ShouldBe("sensitive");
        }
        finally
        {
            await ciHost.DisposeAsync();
        }

        (await ArtifactRowsAsync(world)).ShouldBe(1);
        var stored = await _fixture.ScalarAsync<string>(
            world.Database, $"select sensitivity from public.artifact where org_id = '{world.Org}'");
        stored.ShouldBe("sensitive");
    }

    /// <summary>Moves a freshly minted row to the only state whose bytes can be served: <c>ready</c> and <c>clean</c>.</summary>
    private async Task MarkReadyAsync(World world, Guid artifactId)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        (await scope.ExecuteAsync(
            "update public.artifact set state = 'ready', scan_state = 'clean' where id = @id and org_id = @org_id",
            ("id", artifactId), ("org_id", world.Org))).ShouldBe(1);
        await scope.CommitAsync();
    }
}
