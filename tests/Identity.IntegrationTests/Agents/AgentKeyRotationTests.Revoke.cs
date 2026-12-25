using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Agents.AgentRotationCalls;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// Revoking through <c>DELETE</c> cuts off one identity without touching its rotation partner: the deleted identity's
/// unexpired token and exchange are refused as revoked on every agent route, while the successor or the old identity
/// in its overlap keeps working.
/// </summary>
public sealed partial class AgentKeyRotationTests
{
    [Fact]
    public async Task DeleteRevoke_RefusesTheTokenMintedBefore_OnEveryAgentRouteAndAtTheExchange()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "revoked agent", cancellationToken: Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var token = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);

        var delete = await DeleteAsync(client, created.Id);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var exchange = await AgentTestHarness.ExchangeAsync(
            client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), cancellationToken: Token);
        var (exchangeStatus, exchangeCode) = await CodeAsync(exchange, Token);
        exchangeStatus.ShouldBe(HttpStatusCode.Unauthorized);
        exchangeCode.ShouldBe(ApiErrorCode.IdentityRevoked);

        var answers = await AgentRouteProbe.CallEveryAgentRouteAsync(client, token.Token, Token);
        answers.Count.ShouldBe(AgentRouteProbe.RouteCount);
        answers.All(answer => answer.Status == HttpStatusCode.Unauthorized && answer.Code == ApiErrorCode.IdentityRevoked)
            .ShouldBeTrue("every agent route must refuse the revoked token as identity_revoked");
    }

    [Fact]
    public async Task DeleteRevoke_OldIdentity_LeavesTheSuccessorWorking_AndRevokingTheSuccessorLeavesTheOldOneWorkingInItsOverlap()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        // First pair: revoking the old identity cuts only its own credentials off.
        var oldOne = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "old one", cancellationToken: Token);
        using var oldOneKey = AgentTestHarness.ImportKey(oldOne.Bundle);
        var (successorOne, _) = await RotateOkAsync(client, oldOne.Id, 60, "revoke-successor-one", Token);
        using var successorOneKey = AgentTestHarness.ImportKey(successorOne.Bundle!);

        (await DeleteAsync(client, oldOne.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var oldOneRefusal = await CodeAsync(
            await AgentTestHarness.ExchangeAsync(
                client, AgentTestHarness.SignAssertion(oldOneKey, oldOne.Id, clock.GetUtcNow()), cancellationToken: Token),
            Token);
        oldOneRefusal.ShouldBe((HttpStatusCode.Unauthorized, ApiErrorCode.IdentityRevoked));

        var successorToken = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(successorOneKey, successorOne.Id, clock.GetUtcNow()), Token);
        var successorAnswers = await AgentRouteProbe.CallEveryAgentRouteAsync(client, successorToken.Token, Token);
        successorAnswers.All(answer => answer.Status != HttpStatusCode.Unauthorized)
            .ShouldBeTrue("revoking the old identity must not refuse the successor");

        // Second pair: revoking the successor leaves the old identity working for the rest of its overlap.
        var oldTwo = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "old two", cancellationToken: Token);
        using var oldTwoKey = AgentTestHarness.ImportKey(oldTwo.Bundle);
        var oldTwoToken = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(oldTwoKey, oldTwo.Id, clock.GetUtcNow()), Token);
        var (successorTwo, _) = await RotateOkAsync(client, oldTwo.Id, 60, "revoke-successor-two", Token);

        (await DeleteAsync(client, successorTwo.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var oldTwoExchange = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(oldTwoKey, oldTwo.Id, clock.GetUtcNow()), Token);
        oldTwoExchange.Token.ShouldNotBeNullOrWhiteSpace("the old identity still exchanges inside its overlap");
        var oldTwoAnswers = await AgentRouteProbe.CallEveryAgentRouteAsync(client, oldTwoToken.Token, Token);
        oldTwoAnswers.All(answer => answer.Status != HttpStatusCode.Unauthorized)
            .ShouldBeTrue("revoking the successor must not refuse the old identity inside its overlap");
    }

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid identityId) =>
        await AgentTestHarness.SendAsync(
            client, HttpMethod.Delete, $"/v1/service-identities/{identityId:D}", cancellationToken: Token);
}
