using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Evidgate.Testing;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The agent token and the CI producer token never cross: each validator refuses the other's token, the same key
/// presented under the wrong use or with claims outside the agent set is not an agent token, and a token signed with
/// the raw CI key carrying agent claims is refused.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentCredentialSeparationTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task CiProducerToken_AndAgentToken_NeverValidateAsEachOther()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, cancellationToken: Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var minted = await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);

        var options = Options.Create(new CiAuthOptions
        {
            SigningKey = Keys.SigningKey,
            Issuer = CiKeyMaterial.Issuer,
            Audience = CiKeyMaterial.Audience,
        });
        var secrets = new CiSecrets(options);
        var ciTokens = new CiProducerTokens(options, secrets, clock);
        var agentTokens = new AgentTokens(options, secrets, clock);

        var ci = ciTokens.Mint(new CiProducerRequest(org, project, Guid.CreateVersion7(), [Permissions.Run.Create]));
        (await agentTokens.ValidateAsync(ci.Token)).ShouldBeNull("a CI producer token is not an agent token");
        (await ciTokens.ValidateAsync(minted.Token)).ShouldBeNull("an agent token is not a CI producer token");

        // A token signed with the raw CI key (not the derived agent key) carrying agent claims is refused.
        var rawKeyForged = Forge(
            Convert.FromBase64String(Keys.SigningKey), org, pool, created.Id, clock.GetUtcNow(),
            ["job:claim", "job:execute"]);
        (await agentTokens.ValidateAsync(rawKeyForged)).ShouldBeNull("the agent key is derived from the CI key, not the same key");

        // A token signed with the derived agent key but claiming codes outside the agent set is refused too.
        var derived = HMACSHA256.HashData(Convert.FromBase64String(Keys.SigningKey), Encoding.UTF8.GetBytes("evidgate:agent-token:v1"));
        var overReaching = Forge(derived, org, pool, created.Id, clock.GetUtcNow(), ["event:write", "policy:write", "job:claim"]);
        (await agentTokens.ValidateAsync(overReaching)).ShouldBeNull("the claim set is bounded to job:claim and job:execute");

        // On the wire: the agent token is refused as an agent, while the CI token authenticates as a service caller.
        using var agentCall = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/projects/{project:D}/manifests", new JsonObject(),
            bearer: minted.Token, cancellationToken: Token);
        var agentText = await agentCall.Content.ReadAsStringAsync(Token);
        agentCall.StatusCode.ShouldBe(HttpStatusCode.Forbidden, agentText);
        agentText.ShouldContain("this route is not open to an agent", Case.Sensitive);

        using var ciCall = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/projects/{project:D}/manifests", new JsonObject(),
            bearer: ci.Token, cancellationToken: Token);
        var ciText = await ciCall.Content.ReadAsStringAsync(Token);
        ciCall.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized, ciText);
        ciText.ShouldNotContain("this route is not open to an agent", Case.Sensitive);

        using var forgedCall = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=1",
            bearer: overReaching, cancellationToken: Token);
        forgedCall.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string Forge(
        byte[] signingKey,
        Guid org,
        Guid pool,
        Guid identity,
        DateTimeOffset now,
        IReadOnlyList<string> permissions)
    {
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = CiKeyMaterial.Issuer,
            Audience = CiKeyMaterial.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(15).UtcDateTime,
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["sub"] = $"agent:{identity:D}",
                ["jti"] = Guid.CreateVersion7().ToString("D"),
                ["token_use"] = AgentTokens.TokenUse,
                ["org_id"] = org.ToString("D"),
                ["pool_id"] = pool.ToString("D"),
                ["service_identity_id"] = identity.ToString("D"),
                ["perm"] = permissions.ToArray(),
            },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256),
        };

        return handler.CreateToken(descriptor);
    }
}
