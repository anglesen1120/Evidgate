using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>A seam that reports itself unavailable, as a deployment without a working mail sender does.</summary>
internal sealed class UnavailableMagicLinkMail : IMagicLinkMail
{
    /// <inheritdoc />
    public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken) => ValueTask.FromResult(false);

    /// <inheritdoc />
    public void Post(MagicLinkMail mail) => throw new InvalidOperationException("an unavailable seam must not be called");
}

/// <summary>
/// <c>GET /v1/auth/providers</c> tells the sign-in page whether the e-mail link can be requested at all: true
/// when the request route would not answer 503 for configuration, false for each missing piece on its own.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkProvidersSignalTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    private const string ProvidersPath = "/v1/auth/providers";

    [Fact]
    public async Task Configured_Mail_Link_Reports_MagicLink_True()
    {
        using var host = MagicLinkHttpHost.Start(Fixture, mail: new CapturingMagicLinkMail());
        using var client = host.CreateClient();

        using var response = await client.GetAsync(ProvidersPath, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkFlagAsync(response)).ShouldBeTrue("the request route answers 202 when configured");
    }

    [Fact]
    public async Task Missing_Pepper_Seam_Availability_Or_Public_Base_Reports_MagicLink_False()
    {
        using var noPepperHost = MagicLinkHttpHost.Start(Fixture, withPepper: false, mail: new CapturingMagicLinkMail());
        using var noPepper = noPepperHost.CreateClient();
        using var noSeamHost = MagicLinkHttpHost.Start(Fixture, mail: null);
        using var noSeam = noSeamHost.CreateClient();
        using var unavailableHost = MagicLinkHttpHost.Start(Fixture, mail: new UnavailableMagicLinkMail());
        using var unavailable = unavailableHost.CreateClient();
        using var noBaseHost = MagicLinkHttpHost.Start(Fixture, mail: new CapturingMagicLinkMail(), withPublicBaseUrl: false);
        using var noBase = noBaseHost.CreateClient();

        foreach (var (name, client) in new[]
                 {
                     ("no-pepper", noPepper),
                     ("no-seam", noSeam),
                     ("unavailable-seam", unavailable),
                     ("no-public-base", noBase),
                 })
        {
            using var response = await client.GetAsync(ProvidersPath, TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, name);
            (await MagicLinkFlagAsync(response)).ShouldBeFalse(name);
        }
    }

    private static async Task<bool> MagicLinkFlagAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("magic_link").GetBoolean();
    }
}
