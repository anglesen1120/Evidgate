using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Download gating of manual result files: only a clean file is served, whatever the caller may read; a pending,
/// rejected, flagged or expired file answers 409 <c>artifact_state_conflict</c> and writes no sensitivity denial
/// audit, a foreign organization's file is 404, and the metadata view gates the same rows as <c>content_gated</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualEvidenceDownloadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task PendingRejectedFlaggedAndExpiredFiles_GiveNoLinkAndNoDenialAudit()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var viewer = await world.AddMemberAsync("viewer");

        // Pending upload: minted, never completed.
        var pendingMint = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        ((int)pendingMint.Status).ShouldBeInRange(200, 299, pendingMint.ErrorMessage);
        var pending = pendingMint.Id("artifact_id");
        (await world.DownloadAsync(pending)).Status.ShouldBe(HttpStatusCode.Conflict);
        (await world.DownloadAsync(pending)).ErrorCode.ShouldBe("artifact_state_conflict");

        // Rejected upload.
        var rejectedMint = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        var rejected = rejectedMint.Id("artifact_id");
        await world.ExecuteAsync(
            $"update public.artifact set state = 'rejected', failure_code = 'size_mismatch' where id = '{rejected:D}'");
        var rejectedAnswer = await world.DownloadAsync(rejected);
        rejectedAnswer.Status.ShouldBe(HttpStatusCode.Conflict);
        rejectedAnswer.ErrorCode.ShouldBe("artifact_state_conflict");

        // Flagged upload: the scanner found a secret and raised the sensitivity.
        var (flagged, _) = await world.UploadAsync(body);
        await world.ExecuteAsync(
            $"update public.artifact set scan_state = 'flagged', sensitivity = 'sensitive' where id = '{flagged:D}'");
        foreach (var caller in new[] { world.Founder, world.As(viewer) })
        {
            var answer = await world.DownloadAsync(flagged, caller);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            answer.ErrorCode.ShouldBe("artifact_state_conflict");
        }

        (await world.DenialAuditsAsync(flagged)).ShouldBe(0, "the state conflict precedes the sensitivity denial audit");
        (await world.DenialAuditsAsync(pending)).ShouldBe(0);

        // Expired upload: past its retention and moved to deletion.
        var (expired, _) = await world.UploadAsync(body);
        await world.ExecuteAsync(
            $"update public.artifact set state = 'pending_delete', expires_at = now() - interval '1 day', failure_code = 'upload_expired' where id = '{expired:D}'");
        var expiredAnswer = await world.DownloadAsync(expired);
        expiredAnswer.Status.ShouldBe(HttpStatusCode.Conflict);
        expiredAnswer.ErrorCode.ShouldBe("artifact_state_conflict");

        // No download link was issued in any of the refusal answers.
        foreach (var answer in new[] { rejectedAnswer, expiredAnswer })
        {
            answer.Body.TryGetProperty("download_url", out _).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task ForeignOrganizationsFile_IsNotFound()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var foreignAdmin = await RegistryApi.AddMemberAsync(fixture, world.Database, world.ForeignOrg, "tenant_admin");
        var foreignCaller = world.As(foreignAdmin, world.ForeignOrg);
        var (foreign, _) = await world.UploadAsync(
            AuthoringInputUploadWorld.Png(), foreignCaller, world.ForeignRunId, world.ForeignRunCaseId);
        await world.ExecuteAsync($"update public.artifact set scan_state = 'clean' where id = '{foreign:D}'");

        var answer = await world.DownloadAsync(foreign);

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.ErrorCode.ShouldBe("artifact_not_found");
        (await world.DenialAuditsAsync(foreign)).ShouldBe(0);
    }

    [Fact]
    public async Task CleanFile_Downloads_AndMetadataGatesEveryNonCleanFile()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var body = AuthoringInputUploadWorld.Png();
        var (clean, _) = await world.UploadAsync(body);
        await world.ExecuteAsync($"update public.artifact set scan_state = 'clean' where id = '{clean:D}'");

        var download = await world.DownloadAsync(clean);

        download.Status.ShouldBe(HttpStatusCode.OK, download.ErrorMessage);
        download.Body.TryGetProperty("download_url", out var url).ShouldBeTrue();
        url.GetString().ShouldNotBeNullOrWhiteSpace();

        var cleanMetadata = await world.MetadataAsync(clean);
        cleanMetadata.Status.ShouldBe(HttpStatusCode.OK, cleanMetadata.ErrorMessage);
        cleanMetadata.Body.GetProperty("content_gated").GetBoolean().ShouldBeFalse();
        cleanMetadata.Body.GetProperty("bytes").GetInt64().ShouldBe(body.LongLength);

        // A pending file's metadata is gated for the caller who may read sensitive rows.
        var pendingMint = await world.MintAsync(
            world.RunId, world.RunCaseId, ManualEvidenceUploadWorld.Screenshot, ManualEvidenceUploadWorld.PngType, body);
        var pendingMetadata = await world.MetadataAsync(pendingMint.Id("artifact_id"));
        pendingMetadata.Status.ShouldBe(HttpStatusCode.OK, pendingMetadata.ErrorMessage);
        pendingMetadata.Body.GetProperty("content_gated").GetBoolean().ShouldBeTrue();
        pendingMetadata.Body.TryGetProperty("object_key", out _).ShouldBeFalse();

        // A flagged file's metadata is gated as well, and its download stays a conflict.
        var (flagged, _) = await world.UploadAsync(body);
        await world.ExecuteAsync(
            $"update public.artifact set scan_state = 'flagged', sensitivity = 'sensitive' where id = '{flagged:D}'");
        var flaggedMetadata = await world.MetadataAsync(flagged);
        flaggedMetadata.Status.ShouldBe(HttpStatusCode.OK, flaggedMetadata.ErrorMessage);
        flaggedMetadata.Body.GetProperty("content_gated").GetBoolean().ShouldBeTrue();
        (await world.DownloadAsync(flagged)).Status.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task MemberWithoutAuthoringRead_GetsForbiddenForAPendingFile_NotItsScanState()
    {
        await using var world = await ManualEvidenceUploadWorld.StartAsync(fixture, hosts, store);
        var (artifact, _) = await world.UploadAsync(AuthoringInputUploadWorld.Png());
        var user = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        var email = $"artifact-reader-{user:N}@example.test";
        await world.ExecuteAsync(
            $"""
             insert into public."user" (id, email) values ('{user}', '{email}');
             insert into public.membership (id, org_id, user_id, invited_email, status)
             values (gen_random_uuid(), '{world.Org}', '{user}', '{email}', 'active');
             insert into public.role (id, org_id, code, name, is_builtin, kind)
             values ('{role}', '{world.Org}', 'artifact_reader_{role:N}', 'Artifact reader', false, 'member');
             insert into public.role_permission (id, org_id, role_id, permission_code)
             values (gen_random_uuid(), '{world.Org}', '{role}', 'artifact:read');
             insert into public.membership_role (id, org_id, membership_id, role_id)
             select gen_random_uuid(), '{world.Org}', m.id, '{role}'
               from public.membership m
              where m.org_id = '{world.Org}' and m.user_id = '{user}';
             """);

        var answer = await world.DownloadAsync(artifact, world.As(user));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
    }
}
