using System.Net;
using System.Security.Cryptography;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>The time limits of a hosted worker's signed assertion at its token exchange.</summary>
[Trait("Category", "Docker")]
public sealed class HostedAssertionLifetimeTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_assertion_outside_its_window_or_living_over_a_minute_buys_nothing()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var now = world.Host.Clock.GetUtcNow();

        foreach (var (name, issuedAt, lifeSeconds) in new[]
                 {
                     ("expired", now.AddMinutes(-2), 60),
                     ("not yet issued", now.AddMinutes(2), 60),
                     ("lives 61 seconds", now, 61),
                 })
        {
            using var response = await world.ExchangeAsync(Assertion(worker, issuedAt, lifeSeconds));
            var refusal = await AgentTestHarness.RefusalAsync(response, Token);
            refusal.Status.ShouldBe(HttpStatusCode.Unauthorized, $"{name}: {refusal.Body}");
            refusal.Code.ShouldBe("unauthenticated", name);
        }

        // Positive control: the same worker and key at the longest life allowed.
        using var accepted = await world.ExchangeAsync(Assertion(worker, now, 60));
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Token));
    }

    private static string Assertion(TestWorker worker, DateTimeOffset issuedAt, int lifeSeconds)
    {
        var claims = AgentTestHarness.Claims(worker.Id, issuedAt);
        claims["aud"] = HostedWorld.Audience;
        claims["exp"] = issuedAt.ToUnixTimeSeconds() + lifeSeconds;
        return AgentTestHarness.RawJwt(
            AgentTestHarness.Es256,
            claims,
            input => worker.Key.SignData(
                input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
}
