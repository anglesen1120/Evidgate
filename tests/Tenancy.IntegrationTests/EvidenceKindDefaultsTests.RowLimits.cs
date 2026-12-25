using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// What a project row cannot do: switch on a kind nobody uploads, or lower what a kind holds back.
public sealed partial class EvidenceKindDefaultsTests
{
    /// <summary>A row's <c>capture_enabled = false</c> refuses the kind even though the kind has a default.</summary>
    [Theory]
    [InlineData("trace", ZipType)]
    [InlineData("a11y_snapshot", JsonType)]
    public async Task UploadUrl_RowCaptureDisabled_BeatsTheDefault_422KindDisabled(string kind, string mediaType)
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await InsertKindPolicyAsync(world, kind, maxBytes: 1024, mediaTypes: [mediaType], captureEnabled: false);

        var answer = await UploadUrlAsync(world, Body(runId, kind, mediaType, 1024), NewKey());

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("kind_disabled");
        (await ArtifactRowsAsync(world)).ShouldBe(0);
        (await SlotBindingAsync(world, runId)).ShouldBeNull();
    }

    /// <summary>
    /// The sensitivity a minted artifact inherits: the kind's default with no row (<c>trace</c> is
    /// <c>sensitive</c>), the row's <c>default_sensitivity</c> once the project has one.
    /// </summary>
    [Fact]
    public async Task UploadUrl_Sensitivity_IsTheKindDefault_UntilARowSuppliesOne()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);

        var byDefault = await UploadUrlAsync(world, Body(runId, "trace", ZipType, 1024), NewKey());
        byDefault.Status.ShouldBe(HttpStatusCode.OK, byDefault.ErrorMessage);
        (await ArtifactColumnAsync(world, byDefault.Id("artifact_id"), "sensitivity")).ShouldBe("sensitive");

        await InsertKindPolicyAsync(world, "trace", maxBytes: 1024, mediaTypes: [ZipType], sensitivity: "normal");

        var byRow = await UploadUrlAsync(world, Body(runId, "trace", ZipType, 1024), NewKey());
        byRow.Status.ShouldBe(HttpStatusCode.OK, byRow.ErrorMessage);
        (await ArtifactColumnAsync(world, byRow.Id("artifact_id"), "sensitivity")).ShouldBe("normal");
    }

    /// <summary>
    /// A row may lower an outline's cap but never its sensitivity and never its media type: the stored row is
    /// <c>sensitive</c> though the project says <c>normal</c>, and a type only the row lists is refused.
    /// </summary>
    [Fact]
    public async Task UploadUrl_A11ySnapshot_ARowCannotLowerTheSensitivityOrAddAMediaType()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await InsertKindPolicyAsync(
            world, "a11y_snapshot", maxBytes: 1024 * 1024, mediaTypes: [JsonType, "text/plain"], sensitivity: "normal");

        var accepted = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", JsonType, 1024), NewKey());
        var otherType = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", "text/plain", 1024), NewKey());
        var overCap = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", JsonType, (256 * 1024) + 1), NewKey());

        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        (await ArtifactColumnAsync(world, accepted.Id("artifact_id"), "sensitivity")).ShouldBe("sensitive");
        otherType.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        otherType.ErrorCode.ShouldBe("media_type_not_allowed");
        overCap.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await ArtifactRowsAsync(world)).ShouldBe(1);
    }

    /// <summary>A project that switched traces off sends no outline either, until it says so for the outline itself.</summary>
    [Fact]
    public async Task UploadUrl_A11ySnapshot_WithoutARowFollowsTheTraceSwitch()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await InsertKindPolicyAsync(world, "trace", maxBytes: 1024, mediaTypes: [ZipType], captureEnabled: false);

        var withoutRow = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", JsonType, 1024), NewKey());
        await InsertKindPolicyAsync(world, "a11y_snapshot", maxBytes: 1024, mediaTypes: [JsonType]);
        var withRow = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", JsonType, 1024), NewKey());

        withoutRow.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        withoutRow.ErrorCode.ShouldBe("kind_disabled");
        withRow.Status.ShouldBe(HttpStatusCode.OK, withRow.ErrorMessage);
    }

    /// <summary>Only the server writes a <c>patch</c>: a producer's upload is refused with or without a row.</summary>
    [Fact]
    public async Task UploadUrl_Patch_IsKindDisabled_WithAndWithoutARow()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);

        var withoutRow = await UploadUrlAsync(world, Body(runId, "patch", "text/x-diff", 1024), NewKey());
        await InsertKindPolicyAsync(world, "patch", maxBytes: 65536, mediaTypes: ["text/x-diff"]);
        var withRow = await UploadUrlAsync(world, Body(runId, "patch", "text/x-diff", 1024), NewKey());

        foreach (var answer in new[] { withoutRow, withRow })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("kind_disabled");
        }

        (await ArtifactRowsAsync(world)).ShouldBe(0);
        (await SlotBindingAsync(world, runId)).ShouldBeNull();

        // The same caller and run do upload another kind, so the refusal is the kind's.
        var control = await UploadUrlAsync(world, Body(runId, "a11y_snapshot", JsonType, 1024), NewKey());
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);
    }
}
