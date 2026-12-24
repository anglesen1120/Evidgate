using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The exchange route's refusals and its one-use rule: every failure made without the identity's private key answers
/// the same 401 body byte for byte, a spent assertion id mints nothing more, and concurrent exchanges of one
/// assertion mint exactly one token.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentExchangeRefusalTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    public static TheoryData<string> Refusals =>
    [
        "other-key",
        "alg-none",
        "hs256-public-key",
        "es384",
        "jwk-header",
        "wrong-audience",
        "lifetime-61",
        "iat-future",
        "expired",
        "wrong-subject",
        "unknown-identity",
        "body-over-limit",
        "assertion-over-limit",
        "encrypted-shape",
        "not-json",
        "missing-assertion",
    ];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task EveryRefusalMadeWithoutTheKey_IsTheSameBody(string kind)
    {
        var world = await ArrangeAsync();
        await using var host = AgentTestHarness.Host(Fixture, Keys, world.Org, world.Project, world.Admin, world.Clock);
        using var client = host.CreateClient();

        using var canonical = await ExchangeRawAsync(client, "missing-assertion", world, world.Created, world.Key);
        var expected = await AgentTestHarness.RefusalAsync(canonical, Token);
        expected.Status.ShouldBe(HttpStatusCode.Unauthorized);
        expected.Code.ShouldBe("unauthenticated");

        using var response = await ExchangeRawAsync(client, kind, world, world.Created, world.Key);
        var actual = await AgentTestHarness.RefusalAsync(response, Token);

        actual.Status.ShouldBe(HttpStatusCode.Unauthorized, kind);
        actual.Code.ShouldBe("unauthenticated", kind);
        using var body = JsonDocument.Parse(actual.Body);
        body.RootElement.GetProperty("error").GetProperty("message").GetString()
            .ShouldBe("the agent credential is not accepted", kind);
        actual.Body.ShouldBe(expected.Body, $"{kind}: every refusal made without the key must be indistinguishable");
    }

    [Fact]
    public async Task SameAssertionIdTwice_MintsOneToken()
    {
        var world = await ArrangeAsync();
        await using var host = AgentTestHarness.Host(Fixture, Keys, world.Org, world.Project, world.Admin, world.Clock);
        using var client = host.CreateClient();

        var jti = "jti-one-use-" + Guid.NewGuid().ToString("N");
        var firstAssertion = AgentTestHarness.SignAssertion(world.Key, world.Created.Id, world.Clock.GetUtcNow(), jti);
        var first = await AgentTestHarness.TokenAsync(client, firstAssertion, Token);
        first.Token.ShouldNotBeNullOrWhiteSpace();

        // Replaying the exact same assertion bytes spends the same one-use proof.
        using var replay = await AgentTestHarness.ExchangeAsync(client, firstAssertion, cancellationToken: Token);
        var replayRefusal = await AgentTestHarness.RefusalAsync(replay, Token);
        replayRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        replayRefusal.Code.ShouldBe("unauthenticated");

        // A fresh assertion (new iat/exp window, same jti) is still the same one-use proof.
        world.Clock.Advance(TimeSpan.FromSeconds(5));
        var secondAssertion = AgentTestHarness.SignAssertion(world.Key, world.Created.Id, world.Clock.GetUtcNow(), jti);
        using var second = await AgentTestHarness.ExchangeAsync(client, secondAssertion, cancellationToken: Token);
        var refusal = await AgentTestHarness.RefusalAsync(second, Token);
        refusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refusal.Code.ShouldBe("unauthenticated");
    }

    [Fact]
    public async Task TenConcurrentExchangesOfOneAssertion_MintExactlyOneToken()
    {
        var world = await ArrangeAsync();
        await using var host = AgentTestHarness.Host(Fixture, Keys, world.Org, world.Project, world.Admin, world.Clock);
        using var client = host.CreateClient();

        var assertion = AgentTestHarness.SignAssertion(world.Key, world.Created.Id, world.Clock.GetUtcNow());
        var attempts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var response = await AgentTestHarness.ExchangeAsync(client, assertion, cancellationToken: Token);
            var body = await response.Content.ReadAsStringAsync(Token);
            return (response.StatusCode, body);
        }));

        attempts.Count(attempt => attempt.StatusCode == HttpStatusCode.OK).ShouldBe(1, "one assertion id mints one token");
        attempts.Where(attempt => attempt.StatusCode != HttpStatusCode.OK).ShouldAllBe(attempt =>
            attempt.StatusCode == HttpStatusCode.Unauthorized && attempt.body.Contains("\"unauthenticated\"", StringComparison.Ordinal));
    }

    private async Task<World> ArrangeAsync()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();
        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, cancellationToken: Token);

        return new World(org, project, admin, pool, clock, created, AgentTestHarness.ImportKey(created.Bundle));
    }

    private static async Task<HttpResponseMessage> ExchangeRawAsync(
        HttpClient client,
        string kind,
        World world,
        ServiceIdentityCreatedResponse created,
        ECDsa key)
    {
        var now = AgentTestHarness.FixedNow;
        if (kind is "body-over-limit" or "not-json" or "missing-assertion")
        {
            var raw = kind switch
            {
                "not-json" => "this is not a json body",
                "missing-assertion" => "{}",
                _ => new JsonObject
                {
                    ["assertion"] = AgentTestHarness.SignAssertion(key, created.Id, now) + new string('a', 4096),
                }.ToJsonString(),
            };

            return await AgentTestHarness.SendAsync(
                client, HttpMethod.Post, "/v1/agents/token", raw,
                requestId: AgentTestHarness.RefusalRequestId, cancellationToken: CancellationToken.None);
        }

        var assertion = kind switch
        {
            "other-key" => AgentTestHarness.SignAssertion(FreshKey(), created.Id, now),
            "alg-none" => AgentTestHarness.RawJwt(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alg"] = "none", ["typ"] = "JWT" },
                AgentTestHarness.Claims(created.Id, now)),
            "hs256-public-key" => AgentTestHarness.RawJwt(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alg"] = "HS256", ["typ"] = "JWT" },
                AgentTestHarness.Claims(created.Id, now),
                input => HMACSHA256.HashData(key.ExportSubjectPublicKeyInfo(), input)),
            "es384" => AgentTestHarness.RawJwt(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alg"] = "ES384", ["typ"] = "JWT" },
                AgentTestHarness.Claims(created.Id, now),
                input => key.SignData(input, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            "jwk-header" => AgentTestHarness.RawJwt(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["alg"] = "ES256",
                    ["typ"] = "JWT",
                    ["jwk"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["kty"] = "EC", ["crv"] = "P-256" },
                },
                AgentTestHarness.Claims(created.Id, now),
                input => key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            "wrong-audience" => Signed(key, WithClaim(created.Id, now, "aud", "urn:evidgate:agents:other")),
            "lifetime-61" => Signed(key, WithClaim(created.Id, now, "exp", now.ToUnixTimeSeconds() + 61)),
            "iat-future" => Signed(key, FutureIssued(created.Id, now)),
            "expired" => Signed(key, ExpiredClaims(created.Id, now)),
            "wrong-subject" => Signed(key, WithClaim(created.Id, now, "sub", Guid.CreateVersion7().ToString("D"))),
            "unknown-identity" => AgentTestHarness.SignAssertion(key, Guid.CreateVersion7(), now),
            // Correctly signed and inside the body limit: only the assertion length refuses it.
            "assertion-over-limit" => Signed(key, WithClaim(created.Id, now, "pad", new string('a', 2048))),
            // Five segments with an ES256 header: it parses as an encrypted token, which carries no claims.
            "encrypted-shape" => AgentTestHarness.RawJwt(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alg"] = "ES256", ["enc"] = "A256GCM" },
                AgentTestHarness.Claims(created.Id, now)).Split('.')[0] + ".AAAA.AAAA.AAAA.AAAA",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown refusal case"),
        };

        return await AgentTestHarness.ExchangeAsync(
            client, assertion, requestId: AgentTestHarness.RefusalRequestId, cancellationToken: CancellationToken.None);
    }

    private static string Signed(ECDsa key, Dictionary<string, object?> claims) =>
        AgentTestHarness.RawJwt(
            AgentTestHarness.Es256, claims,
            input => key.SignData(input, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private static Dictionary<string, object?> WithClaim(Guid identityId, DateTimeOffset now, string name, object value)
    {
        var claims = AgentTestHarness.Claims(identityId, now);
        claims[name] = value;
        return claims;
    }

    private static Dictionary<string, object?> FutureIssued(Guid identityId, DateTimeOffset now)
    {
        var claims = AgentTestHarness.Claims(identityId, now);
        var issued = now.AddSeconds(60).ToUnixTimeSeconds();
        claims["iat"] = issued;
        claims["exp"] = issued + 60;
        return claims;
    }

    private static Dictionary<string, object?> ExpiredClaims(Guid identityId, DateTimeOffset now)
    {
        var claims = AgentTestHarness.Claims(identityId, now.AddSeconds(-180));
        return claims;
    }

    private static ECDsa FreshKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key;
    }

    private sealed record World(
        Guid Org,
        Guid Project,
        Guid Admin,
        Guid Pool,
        Microsoft.Extensions.Time.Testing.FakeTimeProvider Clock,
        ServiceIdentityCreatedResponse Created,
        ECDsa Key);
}
