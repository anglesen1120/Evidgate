using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Fx = Tenancy.IntegrationTests.AuthoringExtractionFixtures;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Every refusal on the member upload routes names its reason, and nothing survives it: a refused mint writes no
/// row, and a refused complete leaves the row rejected with its failure code and no object at the final key.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadPolicyTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private const long MaxDocumentBytes = 25L * 1024 * 1024;

    private const long MaxImageBytes = 10L * 1024 * 1024;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // One array: a second build stamps new zip entry times, which the signed checksum then refuses.
    private static readonly byte[] Docx = Fx.Docx("The checkout total is shown in the header.");

    [Fact]
    public async Task TooLarge_AtMint_IsRefused413_AndNoRowIsStored()
    {
        await using var world = await StartAsync();
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(
            AuthoringInputUploadWorld.Document,
            AuthoringInputUploadWorld.DocxType,
            [],
            declaredBytes: MaxDocumentBytes + 1);

        mint.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        mint.ErrorCode.ShouldBe("payload_too_large");
        (await world.RowsAsync()).ShouldBe(before);

        var image = await world.MintAsync(
            AuthoringInputUploadWorld.Image,
            AuthoringInputUploadWorld.PngType,
            [],
            declaredBytes: MaxImageBytes + 1);
        image.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        image.ErrorCode.ShouldBe("payload_too_large");
        (await world.RowsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task TooLarge_AtComplete_IsRejected_AndObjectIsGone()
    {
        await using var world = await StartAsync();
        var body = Docx;
        var minted = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();

        await fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public.artifact_kind_policy
                 (id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled)
             values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', 'requirement_document',
                     {body.LongLength - 1}, array['{AuthoringInputUploadWorld.DocxType}','{AuthoringInputUploadWorld.PdfType}'],
                     'sensitive', true);
             """);

        var complete = await world.CompleteAsync(artifact);

        await AssertRejectedAsync(world, artifact, complete, "too_large");
    }

    [Fact]
    public async Task CaptureDisabledAtComplete_RequirementInputRefused422_NoFinalObject()
    {
        await using var world = await StartAsync();
        var body = Docx;
        var minted = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();

        // Requirement-input rows have no run capture document, so the policy's capture switch is still re-checked.
        await fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public.artifact_kind_policy
                 (id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled)
             values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', 'requirement_document',
                     {MaxDocumentBytes},
                     array['{AuthoringInputUploadWorld.DocxType}','{AuthoringInputUploadWorld.PdfType}'],
                     'sensitive', false);
             """);

        var complete = await world.CompleteAsync(artifact);

        complete.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        complete.ErrorCode.ShouldBe("kind_disabled");
        (await world.ColumnAsync(artifact, "state")).ShouldBe("pending_upload");
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse("a disabled kind must not be promoted");
        (await store.ExistsAsync(world.StagingKey(artifact))).ShouldBeTrue("the refusal happens before any storage call");
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(0);
    }

    [Fact]
    public async Task WrongKind_IsRefused422_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var before = await world.RowsAsync();

        var mint = await world.MintAsync("not_a_kind", AuthoringInputUploadWorld.DocxType, Docx);

        mint.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        mint.ErrorCode.ShouldBe("kind_unknown");
        (await world.RowsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task DisallowedMediaType_IsRefused422_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var before = await world.RowsAsync();

        var image = await world.MintAsync(AuthoringInputUploadWorld.Image, AuthoringInputUploadWorld.PdfType, Docx);

        image.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        image.ErrorCode.ShouldBe("media_type_not_allowed");
        (await world.RowsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task ContentNotMatchingDeclaredType_IsRejected_AndObjectIsGone()
    {
        await using var world = await StartAsync();
        var body = Fx.Pdf(["The cart badge shows the item count."]);
        var minted = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();

        var complete = await world.CompleteAsync(artifact);

        await AssertRejectedAsync(world, artifact, complete, "media_type_mismatch");
    }

    [Fact]
    public async Task WrongHash_IsRejected_AndObjectIsGone()
    {
        await using var world = await StartAsync();
        var declared = Docx;
        var other = (byte[])declared.Clone();
        other[^1] ^= 1;
        other.LongLength.ShouldBe(declared.LongLength);
        other.ShouldNotBe(declared);
        var minted = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, declared);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        await store.PutAsync(world.StagingKey(artifact), other);

        var complete = await world.CompleteAsync(artifact);

        await AssertRejectedAsync(world, artifact, complete, "checksum_mismatch");
    }

    [Fact]
    public async Task ZeroBytes_IsRefused422_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, [], declaredBytes: 0);

        mint.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        mint.ErrorCode.ShouldBe("size_out_of_range");
        (await world.RowsAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task UploadPolicy_ReturnsBothKindsWithTheirDefaultLimits()
    {
        await using var world = await StartAsync();

        var answer = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/inputs/upload-policy", world.Founder);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var kinds = answer.Body.GetProperty("kinds").EnumerateArray().Select(kind => kind.Clone()).ToArray();
        kinds.Length.ShouldBe(2);
        kinds[0].GetProperty("kind").GetString().ShouldBe(AuthoringInputUploadWorld.Document);
        kinds[0].GetProperty("enabled").GetBoolean().ShouldBeTrue();
        kinds[0].GetProperty("max_bytes").GetInt64().ShouldBe(MaxDocumentBytes);
        kinds[0].GetProperty("media_types").EnumerateArray().Select(type => type.GetString()).ShouldBe(
            [AuthoringInputUploadWorld.DocxType, AuthoringInputUploadWorld.PdfType]);
        kinds[1].GetProperty("kind").GetString().ShouldBe(AuthoringInputUploadWorld.Image);
        kinds[1].GetProperty("enabled").GetBoolean().ShouldBeTrue();
        kinds[1].GetProperty("max_bytes").GetInt64().ShouldBe(MaxImageBytes);
        kinds[1].GetProperty("media_types").EnumerateArray().Select(type => type.GetString()).ShouldBe(
            [AuthoringInputUploadWorld.PngType, "image/jpeg", "image/webp"]);
    }

    [Fact]
    public async Task QuotaReached_IsRefused429_AndStoresNothing()
    {
        await using var world = await StartAsync();
        var period = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        await fixture.ExecuteAsync(
            world.Database,
            $"""
             insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit)
             values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', '{period}',
                     'artifact_gb_month', 1, 1);
             """);
        var before = await world.RowsAsync();

        var mint = await world.MintAsync(AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, Docx);

        mint.Status.ShouldBe(HttpStatusCode.TooManyRequests);
        mint.ErrorCode.ShouldBe("quota_exceeded");
        (await world.RowsAsync()).ShouldBe(before);
    }

    private Task<AuthoringInputUploadWorld> StartAsync() => AuthoringInputUploadWorld.StartAsync(fixture, store);

    /// <summary>The complete answered 200 with a rejection, the row carries the code, and no final object exists.</summary>
    private async Task AssertRejectedAsync(
        AuthoringInputUploadWorld world, Guid artifact, ApiAnswer complete, string failureCode)
    {
        complete.Status.ShouldBe(HttpStatusCode.OK, complete.ErrorMessage);
        complete.Text("state").ShouldBe("rejected");
        complete.Text("failure_code").ShouldBe(failureCode);
        (await world.ColumnAsync(artifact, "state")).ShouldBe("rejected");
        (await world.ColumnAsync(artifact, "failure_code")).ShouldBe(failureCode);
        (await store.ExistsAsync(world.InputKey(artifact))).ShouldBeFalse("a rejected upload never reaches its final key");
        (await store.ExistsAsync(world.StagingKey(artifact))).ShouldBeTrue(
            "a rejected completion leaves the staging object for the orphan sweeper");
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(1);
    }
}
