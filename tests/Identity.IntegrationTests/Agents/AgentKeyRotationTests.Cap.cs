using System.Net;
using System.Text.Json.Nodes;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Agents.AgentRotationCalls;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The active-identity cap counts credential sources, not every identity row: rotating at exactly 200 keeps the count
/// at 200 because the rotated predecessor no longer counts, and a create then still refuses the 201st.
/// </summary>
public sealed partial class AgentKeyRotationTests
{
    [Fact]
    public async Task Rotation_AtExactlyTwoHundredActive_KeepsTheCapAtTwoHundred_AndCreateStillRefusesTheNext()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var rotatableId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-1),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        await AgentTestHarness.SeedActiveIdentitiesAsync(Fixture, org, pool, membership, 199, Token);
        (await CountActiveAsync(org)).ShouldBe(200, "the seed gives the organization exactly 200 active identities");

        var (rotated, _) = await RotateOkAsync(client, rotatableId, 60, "rotate-at-cap", Token);
        rotated.RotatedFromId.ShouldBe(rotatableId);
        var active = await CountActiveAsync(org);
        active.ShouldBe(200, "the rotated predecessor stops counting and the successor replaces it");

        // Free one slot: the create below succeeds only if the rotated predecessor is not counted.
        await AgentTestHarness.ExecuteAsync(
            Fixture,
            "update public.service_identity set revoked_at = @now where id = @id",
            Token, ("now", AgentTestHarness.FixedNow), ("id", rotated.Id));
        await AgentTestHarness.CreateIdentityAsync(client, org, pool, "into the free slot", cancellationToken: Token);

        using var over = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject { ["name"] = "one too many", ["pool_id"] = pool.ToString("D") },
            cancellationToken: Token);
        var body = await over.Content.ReadAsStringAsync(Token);
        over.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
        body.ShouldContain("too_many_identities", Case.Sensitive);
        (await CountActiveAsync(org)).ShouldBe(200, "the refused create wrote no identity row");
    }

    private Task<long> CountActiveAsync(Guid org) => AgentTestHarness.ScalarAsync<long>(
        Fixture,
        """
        select count(*) from public.service_identity
         where org_id = @org and revoked_at is null and rotated_to_id is null and expires_at > @now
        """,
        Token, ("org", org), ("now", AgentTestHarness.FixedNow));
}
