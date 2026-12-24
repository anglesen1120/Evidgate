using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>QA boundary test for release component labels counted after Unicode NFC normalization.</summary>
public sealed partial class ReleaseIntegrationTests
{
    [Fact]
    public async Task Create_LabelLength_CountsCodePointsAfterNfc_ForDecomposedAndExpandingInputs()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var decomposed128 = string.Concat(Enumerable.Repeat("e\u0301", 128));
        var composed128 = string.Concat(Enumerable.Repeat("\u00e9", 128));
        var expandingAccepted = new string('a', 125) + "-\u0344";
        var expandingAcceptedExpected = new string('a', 125) + "-\u0308\u0301";
        var expandingTooLong = new string('a', 126) + "-\u0344";
        var decomposedTooLong = string.Concat(Enumerable.Repeat("e\u0301", 128)) + "a";

        var first = await CreateAsync(world, Body("nfc-decomposed", [new("web", label: decomposed128)]));
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var second = await CreateAsync(world, Body("nfc-expanding", [new("web", label: expandingAccepted)]));
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);

        (await GetReleaseAsync(world, first.Id("release_id"))).Body.GetProperty("components")[0]
            .GetProperty("label").GetString().ShouldBe(composed128);
        (await StoredComponentAsync(world, first.Id("release_id"), "label")).ShouldBe(composed128);
        (await GetReleaseAsync(world, second.Id("release_id"))).Body.GetProperty("components")[0]
            .GetProperty("label").GetString().ShouldBe(expandingAcceptedExpected);
        (await StoredComponentAsync(world, second.Id("release_id"), "label")).ShouldBe(expandingAcceptedExpected);

        foreach (var tooLong in new[] { expandingTooLong, decomposedTooLong })
        {
            var refused = await CreateAsync(world, Body("nfc-too-long", [new("web", label: tooLong)]));
            ShouldBeReleaseInvalid(refused, "/components/0/label");
            DetailReason(refused, "/components/0/label").ShouldBe("invalid_value");
        }

        (await ReleaseCountAsync(world)).ShouldBe(2);
    }
}
