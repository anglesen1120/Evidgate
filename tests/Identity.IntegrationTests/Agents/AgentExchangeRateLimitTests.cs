using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The agent token exchange spends the CI-exchange rate limiter both by client address and by identity id: a
/// spent budget answers 429 rate_limited with Retry-After, while a caller holding an independent key is admitted.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentExchangeRateLimitTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private const int Limit = 3;
    private const string SocketHeader = "X-Test-Socket-Ip";
    private const string Surface = "ci_exchange";
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task AddressBudget_ThrottlesTheExchange_AndAnotherAddressIsAdmitted()
    {
        var world = await ArrangeAsync();
        await using var host = world.Host;
        using var firstKey = world.FirstKey;
        using var secondKey = world.SecondKey;
        using var client = host.CreateClient();
        var addressA = UniqueAddress();
        var addressB = UniqueAddress();
        while (addressB.Equals(addressA))
        {
            addressB = UniqueAddress();
        }

        await ClearWindowsAsync(
            AddressKey(addressA),
            AddressKey(addressB),
            IdentityKey(addressA, world.First.Id),
            IdentityKey(addressB, world.First.Id));

        for (var attempt = 0; attempt < Limit; attempt++)
        {
            using var admitted = await PostExchangeAsync(client, addressA, "{}");
            admitted.StatusCode.ShouldBe(
                HttpStatusCode.Unauthorized, $"attempt {attempt + 1} is inside address A's budget");
        }

        using var refused = await PostExchangeAsync(
            client,
            addressA,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
            });
        await AssertRateLimitedAsync(refused);

        using var fromB = await PostExchangeAsync(
            client,
            addressB,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
            });
        var fromBBody = await fromB.Content.ReadAsStringAsync(Token);
        fromB.StatusCode.ShouldBe(HttpStatusCode.OK, $"address B holds its own budget: {fromBBody}");

        using var stillRefused = await PostExchangeAsync(
            client,
            addressA,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
            });
        await AssertRateLimitedAsync(stillRefused);
    }

    [Fact]
    public async Task IdentityBudget_ThrottlesTheExchange_AfterTheAddressBudgetIsCleared()
    {
        var world = await ArrangeAsync();
        await using var host = world.Host;
        using var firstKey = world.FirstKey;
        using var secondKey = world.SecondKey;
        using var client = host.CreateClient();
        var address = UniqueAddress();
        var firstIdentityKey = IdentityKey(address, world.First.Id);
        var secondIdentityKey = IdentityKey(address, world.Second.Id);
        await ClearWindowsAsync(AddressKey(address), firstIdentityKey, secondIdentityKey);

        for (var attempt = 0; attempt < Limit; attempt++)
        {
            using var admitted = await PostExchangeAsync(
                client,
                address,
                new JsonObject
                {
                    ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
                });
            var admittedBody = await admitted.Content.ReadAsStringAsync(Token);
            admitted.StatusCode.ShouldBe(
                HttpStatusCode.OK, $"attempt {attempt + 1} is inside both budgets: {admittedBody}");
        }

        using var bothSpent = await PostExchangeAsync(
            client,
            address,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
            });
        await AssertRateLimitedAsync(bothSpent);

        // Clear only the address window: the first identity's own budget still refuses the same identity.
        await ClearWindowsAsync(AddressKey(address));
        using var identityRefused = await PostExchangeAsync(
            client,
            address,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(firstKey, world.First.Id, world.Clock.GetUtcNow()),
            });
        await AssertRateLimitedAsync(identityRefused);

        // A second identity from the same address is still admitted: the remaining refusal is by identity id.
        using var secondAdmitted = await PostExchangeAsync(
            client,
            address,
            new JsonObject
            {
                ["assertion"] = AgentTestHarness.SignAssertion(secondKey, world.Second.Id, world.Clock.GetUtcNow()),
            });
        var secondBody = await secondAdmitted.Content.ReadAsStringAsync(Token);
        secondAdmitted.StatusCode.ShouldBe(HttpStatusCode.OK, $"a distinct identity id holds its own budget: {secondBody}");
    }

    private async Task<World> ArrangeAsync()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        var host = AgentTestHarness.Host(
            Fixture,
            Keys,
            org,
            project,
            admin,
            clock,
            settings: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = Limit.ToString(CultureInfo.InvariantCulture),
                ["EVIDGATE:Identity:RateLimits:CiExchangeWindowSeconds"] = "3600",
                ["EVIDGATE:Identity:RateLimits:CiExchangeMaxKeys"] = "50000",
            },
            configureServices: services =>
                services.AddSingleton<IStartupFilter>(new SocketAddressStartupFilter()));
        using var client = host.CreateClient();
        var first = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "first", cancellationToken: Token);
        var second = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "second", cancellationToken: Token);

        return new World(
            host,
            clock,
            first,
            second,
            AgentTestHarness.ImportKey(first.Bundle),
            AgentTestHarness.ImportKey(second.Bundle));
    }

    private static async Task<HttpResponseMessage> PostExchangeAsync(HttpClient client, IPAddress address, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/agents/token");
        request.Headers.TryAddWithoutValidation(SocketHeader, address.ToString());
        request.Content = body is string raw
            ? new StringContent(raw, Encoding.UTF8, "application/json")
            : new StringContent(JsonSerializer.Serialize(body, AgentTestHarness.Json), Encoding.UTF8, "application/json");
        return await client.SendAsync(request, Token);
    }

    private static async Task AssertRateLimitedAsync(HttpResponseMessage response)
    {
        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(HttpStatusCode.TooManyRequests);
        refusal.Code.ShouldBe("rate_limited");
        using var body = JsonDocument.Parse(refusal.Body);
        body.RootElement.GetProperty("error").GetProperty("retryable").GetBoolean().ShouldBeTrue();
        response.Headers.RetryAfter.ShouldNotBeNull();
        var retryAfter = response.Headers.GetValues("Retry-After").Single();
        int.TryParse(retryAfter, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            .ShouldBeTrue("Retry-After is an integer number of seconds");
        seconds.ShouldBeGreaterThan(0);
    }

    private async Task ClearWindowsAsync(params string[] keys)
    {
        foreach (var key in keys)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            await AgentTestHarness.ExecuteAsync(
                Fixture,
                "delete from public.rate_limit_window where surface = @surface and key_hash = @hash",
                Token,
                ("surface", Surface),
                ("hash", hash));
        }
    }

    private static string AddressKey(IPAddress address) => "agent-ip:" + address;

    private static string IdentityKey(IPAddress address, Guid identityId) => $"agent:{address}:{identityId:D}";

    private static IPAddress UniqueAddress()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return new IPAddress(new byte[] { 10, bytes[0], bytes[1], bytes[2] });
    }

    private sealed class SocketAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(SocketHeader, out var header)
                    && IPAddress.TryParse(header.ToString(), out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                await nextMiddleware().ConfigureAwait(false);
            });
            next(app);
        };
    }

    private sealed record World(
        CiProducerJwtFactory Host,
        FakeTimeProvider Clock,
        ServiceIdentityCreatedResponse First,
        ServiceIdentityCreatedResponse Second,
        ECDsa FirstKey,
        ECDsa SecondKey);
}
