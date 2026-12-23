using System.Net;
using Evidgate.Testing;
using Identity.IntegrationTests.MagicLink.Http;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Defaults;

/// <summary>
/// AC3's sign-in half: the magic-link routes read only the organization's own stored switch. A disabled
/// organization still refuses with the non-enumerating 202 and no mail while the platform default is true, and
/// an enabled organization still signs in while the platform default is false.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkDefaultSignInTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Disabled_organization_refuses_even_when_the_platform_default_is_true()
    {
        using var operatorHost = MagicLinkDefaultHttp.StartOperatorHost(Fixture);
        var (actor, operatorClient) = await MagicLinkDefaultHttp.SignInOperatorAsync(operatorHost);
        using var operatorClientScope = operatorClient;
        var published = await PublishDefaultAsync(actor, true);
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkDefaultSetting.StoredDefaultAsync(Fixture)).ShouldBeTrue();

        var address = "member-disabled-default@example.test";
        var user = await SeedUserAsync(address);
        var org = await SeedOrgAsync(magicLinkEnabled: false);
        await SeedMembershipAsync(org, user);
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();

        using var refused = await RequestAsync(client, address);
        refused.StatusCode.ShouldBe(HttpStatusCode.Accepted, "the refusal stays non-enumerating");
        mail.Messages.ShouldBeEmpty("the organization switched the link off; the platform default does not open it");
    }

    [Fact]
    public async Task Enabled_organization_still_signs_in_while_the_platform_default_is_false()
    {
        using var operatorHost = MagicLinkDefaultHttp.StartOperatorHost(Fixture);
        var (actor, operatorClient) = await MagicLinkDefaultHttp.SignInOperatorAsync(operatorHost);
        using var operatorClientScope = operatorClient;
        var published = await PublishDefaultAsync(actor, false);
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkDefaultSetting.StoredDefaultAsync(Fixture)).ShouldBeFalse();

        var address = "member-enabled-default@example.test";
        var (userId, _) = await SeedActiveMemberAsync(address);
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();

        var (token, cookie) = await RequestLinkAsync(client, mail, address);
        using var verified = await VerifyAsync(client, token, cookie);
        verified.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SessionCountAsync(userId)).ShouldBe(1);
    }

    private static Task<SettingsAnswer> PublishDefaultAsync(SettingsActor actor, bool enabled) =>
        MagicLinkDefaultSetting.PublishAsync(actor, enabled);
}
