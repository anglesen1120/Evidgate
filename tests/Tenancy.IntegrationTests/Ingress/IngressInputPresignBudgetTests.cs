using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The member upload route spends the same presign budgets as the project-token one: the share is the member's
/// own, and a refused request leaves no row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressInputPresignBudgetTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task MemberUploadUrl_OverTheCallerShare_Is429_AndAnotherMembersShareIsUntouched()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(
            fixture,
            store,
            extraConfiguration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Api:Ingress:CallerPresignPermits"] = "1",
                ["EVIDGATE:Api:Ingress:PresignWindowSeconds"] =
                    IngressBudgets.WindowSeconds.ToString(CultureInfo.InvariantCulture),
            });
        var member = await RegistryApi.AddMemberAsync(fixture, world.Database, world.Org, null);
        var body = AuthoringInputUploadWorld.Png();

        var first = await world.MintAsync(AuthoringInputUploadWorld.Image, AuthoringInputUploadWorld.PngType, body);
        ((int)first.Status).ShouldBeInRange(200, 299, first.ErrorMessage);
        var second = await world.MintAsync(AuthoringInputUploadWorld.Image, AuthoringInputUploadWorld.PngType, body);

        second.Status.ShouldBe(HttpStatusCode.TooManyRequests, second.ErrorMessage);
        second.ErrorCode.ShouldBe("rate_limited");
        second.Headers.GetValues("Retry-After").Single().ShouldNotBeNullOrWhiteSpace();

        // Refused by permission, not by the founder's exhausted share.
        var other = await world.MintAsync(
            AuthoringInputUploadWorld.Image, AuthoringInputUploadWorld.PngType, body, caller: world.As(member));
        other.Status.ShouldBe(HttpStatusCode.Forbidden, other.ErrorMessage);
        (await world.RowsAsync()).ShouldBe(1);
    }
}
