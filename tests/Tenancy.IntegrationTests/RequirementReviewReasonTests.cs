using System.Net;
using System.Text;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>The dismissal reason: NFC, trimmed, 1..500 code points and never secret-shaped; refusals write nothing.</summary>
[Trait("Category", "Docker")]
public sealed class RequirementReviewReasonTests(PostgresTenancyFixture fixture)
{
    // Token-shaped and worthless, assembled so the repository secret scan does not read it as a key.
    private static readonly string FakeToken = "ghp_" + "0123456789abcdefghijABCDEFGHIJ456789";

    // Forty hex digits: only a rule anchored at both ends sees it, so trailing punctuation is what this row tests.
    private static readonly string FakeHexKey = string.Concat(Enumerable.Repeat("0123456789abcdef", 3))[..40];

    // Sixteen bytes in base64 are 24 characters only with their padding.
    private static readonly string FakeBase64Key = Convert.ToBase64String("0123456789abcdef"u8);

    [Fact]
    public async Task InvalidReasons_Are422AndStoreNothing_500CodePointsNonBmpAndDecomposedAreAccepted()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);

        var invalid = new (string Label, string? Reason, string Expected)[]
        {
            ("blank", "   ", "required"),
            ("empty", string.Empty, "required"),
            ("missing", null, "required"),
            ("501 code points", new string('a', 501), "too_long"),
            // Assembled so the repository secret scan does not read the test as a key.
            ("secret-shaped", "-----BEGIN " + "PRIVATE KEY-----", "secret_value_detected"),
            ("zero width only", "\u200B\u200B", "required"),
            ("hex key ending a sentence", $"checked with {FakeHexKey}.", "secret_value_detected"),
            ("token in backticks", $"checked with `{FakeToken}`", "secret_value_detected"),
            ("token in smart quotes", $"checked with \u201C{FakeToken}\u201D", "secret_value_detected"),
            ("token in bold", $"checked with **{FakeToken}**", "secret_value_detected"),
            ("token after an ellipsis", $"checked with\u2026{FakeToken}\u200B", "secret_value_detected"),
            ("url password in braces", "see {postgres://svc:" + "not-a-real-one@db/app}", "secret_value_detected"),
            ("base64 key then a question mark", $"is {FakeBase64Key}? yes", "secret_value_detected"),
            ("bearer value in braces", $"{{Bearer {FakeToken[4..]}}}", "secret_value_detected"),
            ("blank-looking letters only", "\u3164\u2800", "required"),
        };

        foreach (var (label, reason, expected) in invalid)
        {
            var answer = await world.Client.SendAsync(
                HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
                DismissBody(scene, scene.Version1, scene.Version2, reason), NewKey());
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{label}: {answer.ErrorMessage}");
            var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == "/reason");
            detail.GetProperty("reason").GetString().ShouldBe(expected, label);
        }

        var missingMember = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
            new { pinned_version_id = scene.Version1, expected_version_id = scene.Version2 }, NewKey());
        missingMember.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReviewCountAsync(scene)).ShouldBe(0);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore);
        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version1);

        var decomposed = new StringBuilder();
        var expectedStored = new StringBuilder();
        for (var index = 0; index < 100; index++)
        {
            decomposed.Append("e\u0301");
            expectedStored.Append('\u00E9');
        }

        for (var index = 0; index < 100; index++)
        {
            var nonBmp = char.ConvertFromUtf32(0x1F600);
            decomposed.Append(nonBmp);
            expectedStored.Append(nonBmp);
        }

        // Not a hex digit: a long run of those is a key to the shared rule once the emoji before it is set aside.
        decomposed.Append('z', 300);
        expectedStored.Append('z', 300);

        var accepted = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, decomposed.ToString()), NewKey());
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        accepted.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();

        var stored = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select reason from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        stored.ShouldBe(expectedStored.ToString());
        var codePoints = await world.Fixture.ScalarAsync<int>(
            world.Database,
            $"select char_length(reason) from public.requirement_link_review where link_id = '{scene.CaseLink:D}'");
        codePoints.ShouldBe(500);
        (await ReviewCountAsync(scene)).ShouldBe(1);

        // A content hash and a link with a port are what a reviewer cites; neither is a credential.
        var cited = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
            DismissBody(
                scene, scene.Version1, scene.Version2,
                $"Hash sha256:{FakeHexKey}{FakeHexKey[..24]} unchanged, see http://localhost:4200/projects/{scene.CaseLink:D}/requirements."),
            NewKey());
        cited.Status.ShouldBe(HttpStatusCode.Created, cited.ErrorMessage);
    }
}
