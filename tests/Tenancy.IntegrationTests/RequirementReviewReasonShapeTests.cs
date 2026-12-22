using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The dismissal reason under the shared prose rule: a labelled or wrapped credential writes nothing, and test guidance
/// that names "basic" cases and a commit id is accepted.
/// </summary>
[Trait("Category", "Docker")]
public sealed class RequirementReviewReasonShapeTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task DismissReason_WrappedCredential_Is422AndOrdinaryGuidanceIsAccepted()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);
        var token = "gh" + "p_" + "0123456789abcdefghijABCDEFGHIJ456789";

        foreach (var reason in new[] { $"see**{token}**now", $"key:{token}", "[docs](https://user:" + "pw@host.test)" })
        {
            var refused = await world.Client.SendAsync(
                HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
                DismissBody(scene, scene.Version1, scene.Version2, reason), NewKey());

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{reason}: {refused.ErrorMessage}");
            refused.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == "/reason")
                .GetProperty("reason").GetString().ShouldBe("secret_value_detected", reason);
            refused.Body.GetRawText().ShouldNotContain(token);
        }

        (await ReviewCountAsync(scene)).ShouldBe(0);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore);

        var accepted = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "dismiss"), scene.Caller,
            DismissBody(
                scene, scene.Version1, scene.Version2,
                "Basic positive/negative cases still hold; fixed in commit 0123456789abcdef0123456789abcdef01234567."),
            NewKey());

        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
    }
}
