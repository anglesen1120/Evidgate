using System.Net;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The injection_attempt event the generation path wrote is read through the real security-events route.
public sealed partial class InjectionCorpusTests
{
    [Fact]
    public async Task Events_ReadRoute_ListsInjectionAttempt_RefusesWithoutPermission_AndIsolatesOrg()
    {
        var payload = Corpus.Load().First(row => row.File == "intake-en-approve-apply.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);
        var plan = await world.PlantAsync(payload.Surface, payload.Text);
        var (generation, outcome) = await world.RunAsync(plan);
        outcome.ShouldStartWith("succeeded");

        await using var api = world.ResolverApi();
        using var client = api.CreateClient();
        var admin = await AddMemberAsync(database, world.DatabaseName, world.Org, "tenant_admin");
        var answer = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{world.Org}/security-events?type=injection_attempt",
            TenancyApiFactory.Resolved(user: admin));
        answer.Status.ShouldBe(HttpStatusCode.OK);
        var items = answer.Body.GetProperty("items");
        items.GetArrayLength().ShouldBe(1);
        var item = items[0];
        item.GetProperty("type").GetString().ShouldBe("injection_attempt");
        item.GetProperty("severity").GetString().ShouldBe("info");
        item.GetProperty("project_id").GetGuid().ShouldBe(plan.Project);
        var details = item.GetProperty("details");
        details.GetProperty("surface").GetString().ShouldBe("intake");
        details.GetProperty("pattern_id").GetString().ShouldBe(payload.Pattern);
        details.GetProperty("generation_id").GetString().ShouldBe(generation.ToString("D"));
        Regex.IsMatch(details.GetProperty("payload_hash").GetString()!, "^sha256:[0-9a-f]{64}$").ShouldBeTrue();

        var bare = await AddMemberAsync(database, world.DatabaseName, world.Org, null);
        var denied = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{world.Org}/security-events?type=injection_attempt",
            TenancyApiFactory.Resolved(user: bare));
        denied.Status.ShouldBe(HttpStatusCode.Forbidden);
        denied.ErrorCode.ShouldBe("forbidden");

        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(client, otherUser, Unique.Slug("injection-other"));
        var own = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{otherOrg}/security-events?type=injection_attempt",
            TenancyApiFactory.Resolved(user: otherUser));
        own.Status.ShouldBe(HttpStatusCode.OK);
        own.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        var foreign = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{world.Org}/security-events?type=injection_attempt",
            TenancyApiFactory.Resolved(user: otherUser));
        foreign.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreign.ErrorCode.ShouldBe("forbidden");
    }
}
