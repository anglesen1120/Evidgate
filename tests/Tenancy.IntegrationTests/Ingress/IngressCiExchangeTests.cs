using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A burst of refused CI exchanges from one address is turned away while a real ingest token from another
/// address is still exchanged.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressCiExchangeTests(PostgresTenancyFixture fixture)
{
    private const int Limit = 3;

    [Fact]
    public async Task FailureBurst_FromOneAddress_Is429_WhileAValidExchangeFromAnotherSucceeds()
    {
        // Each scene has its own client address; both share the database that holds the exchange budget.
        var budgets = new IngressBudgets(CiExchange: Limit);
        await using var attacker = await IngressAbuseScene.StartAsync(fixture, budgets);
        await using var pipeline = await IngressAbuseScene.StartAsync(fixture, budgets);
        attacker.Address.ShouldNotBe(pipeline.Address);
        var org = await pipeline.CreateOrgAsync();
        var (secret, _) = await IngestBearer.CreateTokenAsync(
            pipeline.Anonymous,
            IngressAbuseScene.Member(org.Owner, org.Id),
            org.Projects[0],
            Unique.Slug("pipeline"));

        for (var attempt = 1; attempt <= Limit; attempt++)
        {
            var refused = await IngestBearer.ExchangeAsync(attacker.Anonymous, "not-a-token");
            refused.Status.ShouldBe(HttpStatusCode.Unauthorized, refused.ErrorMessage);
        }

        attacker.ShouldBeRateLimited(await IngestBearer.ExchangeAsync(attacker.Anonymous, "not-a-token"));

        var valid = await IngestBearer.ExchangeAsync(pipeline.Anonymous, secret);
        valid.Status.ShouldBe(HttpStatusCode.OK, valid.ErrorMessage);

        // The budget belongs to the address: the same token is turned away from the spent one.
        attacker.ShouldBeRateLimited(await IngestBearer.ExchangeAsync(attacker.Anonymous, secret), secret);
    }
}
