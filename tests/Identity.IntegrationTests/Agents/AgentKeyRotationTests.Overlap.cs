using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Agents.AgentRotationCalls;

namespace Identity.IntegrationTests.Agents;

/// <summary>The overlap a rotate grants: a day when unsaid, never past the old key's own expiry, never by a typo.</summary>
public sealed partial class AgentKeyRotationTests
{
    [Fact]
    public async Task Overlap_DefaultsToADay_StopsAtTheOldExpiry_AndAMisspeltMemberRotatesNothing()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        Task<Guid> SeedAsync(DateTimeOffset expiresAt) => AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership, AgentTestHarness.FixedNow.AddDays(-1), expiresAt, cancellationToken: Token);
        var longLived = await SeedAsync(AgentTestHarness.FixedNow.AddDays(10));
        var shortLived = await SeedAsync(AgentTestHarness.FixedNow.AddMinutes(10));

        using var typo = new HttpRequestMessage(HttpMethod.Post, $"/v1/service-identities/{longLived:D}/rotate");
        typo.Headers.Add("Idempotency-Key", "rotate-misspelt");
        typo.Content = new StringContent("""{"overlapMinutes":0}""", Encoding.UTF8, "application/json");
        using var refused = await client.SendAsync(typo, Token);
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        CodeOf(await refused.Content.ReadAsStringAsync(Token)).ShouldBe(ApiErrorCode.RequestInvalid);
        (await CountIdentitiesAsync(org)).ShouldBe(2);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(0);

        var (unsaid, _) = await RotateOkAsync(client, longLived, null, "rotate-default-overlap", cancellationToken: Token);
        unsaid.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(1440));

        var (clamped, _) = await RotateOkAsync(client, shortLived, 60, "rotate-near-expiry", cancellationToken: Token);
        clamped.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(10));
    }
}
