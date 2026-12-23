using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The custom-profile quotas through the routes: a project accepts twenty profiles (retired ones included) and refuses
/// the twenty-first with 422 <c>profile_quota_exceeded</c>, concurrent creates never exceed the cap, and a small
/// configured tenant ceiling caps the whole organization across its projects.
/// </summary>
/// <remarks>
/// The project cap is fixed; the tenant ceiling is configured per host through the tenancy limit option. Every
/// refusal leaves the identity, version and audit counts at the cap and is followed by an accepted save of an existing
/// profile or the accepted count itself as the positive control.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileQuotaTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileQuotaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>Twenty creates succeed, the twenty-first is refused at <c>/content</c>, and an existing profile still saves.</summary>
    [Fact]
    public async Task ProjectCap_TwentyAccepted_TwentyFirstRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var ids = await CreateManyAsync(world, RoleProfileCalls.ProjectCap);
        ids.Count.ShouldBe(20);
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(20);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(20);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Over cap")));

        RoleProfileCalls.ShouldRefuse(refused, "/content", "profile_quota_exceeded");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var save = await RoleProfileCalls.SaveAsync(
            world, ids[0], RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Edited at cap")), RoleProfileCalls.Tag(1));
        save.Status.ShouldBe(HttpStatusCode.Created, "an existing profile may still be saved at the cap");
        save.Body.GetProperty("version_no").GetInt32().ShouldBe(2);
    }

    /// <summary>A retired profile still consumes a slot: retiring one then creating the 21st is refused.</summary>
    [Fact]
    public async Task ProjectCap_CountsRetiredProfiles()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var ids = await CreateManyAsync(world, RoleProfileCalls.ProjectCap);
        var retired = await RoleProfileCalls.SaveAsync(
            world, ids[0], RoleProfileCalls.SaveBody(RoleProfileCalls.Document(), retired: true), RoleProfileCalls.Tag(1));
        retired.Status.ShouldBe(HttpStatusCode.Created, retired.ErrorMessage);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "After retire")));

        RoleProfileCalls.ShouldRefuse(refused, "/content", "profile_quota_exceeded");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        var stored = await RoleProfileCalls.StoredAsync(_fixture, world, ids[1], 1);
        var noop = await RoleProfileCalls.SaveAsync(
            world, ids[1], RoleProfileCalls.SaveBody(stored.Content, retired: false), RoleProfileCalls.Tag(1));
        noop.Status.ShouldBe(HttpStatusCode.OK, "an existing profile's unchanged save still answers 200");
    }

    /// <summary>Four concurrent creates from nineteen existing profiles give exactly one 201 and three refusals.</summary>
    [Fact]
    public async Task ProjectCap_ConcurrentCreates_NeverExceedTwenty()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        await CreateManyAsync(world, RoleProfileCalls.ProjectCap - 1);

        var answers = await RoleProfileCalls.RaceAsync(
            () => RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Race one"))),
            () => RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Race two"))),
            () => RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Race three"))),
            () => RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Race four"))));

        var created = answers.Where(answer => answer.Status == HttpStatusCode.Created).ToList();
        var refused = answers.Where(answer => answer.Status == HttpStatusCode.UnprocessableEntity).ToList();
        created.Count.ShouldBe(1, $"exactly one concurrent create takes the last slot: {string.Join(", ", answers.Select(a => a.Status))}");
        refused.Count.ShouldBe(3, "the other three are refused by the quota");
        foreach (var answer in refused)
        {
            RoleProfileCalls.ShouldRefuse(answer, "/content", "profile_quota_exceeded");
        }

        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(20);
        (await RoleProfileCalls.VersionCountAsync(_fixture, world)).ShouldBe(20);
        (await RoleProfileCalls.AuditCountAsync(_fixture, world)).ShouldBe(20);
    }

    /// <summary>A configured tenant ceiling below the project cap caps the org across its projects.</summary>
    [Fact]
    public async Task TenantCeiling_SmallValue_CapsOrganizationAcrossProjects()
    {
        await using var world = await RoleProfileCalls.StartWithCeilingAsync(_fixture, 2);
        var sibling = await RoleProfileCalls.SiblingProjectAsync(world);
        var first = await RoleProfileCalls.CreatedAsync(world);
        await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refusedSameProject = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "Third in project")));
        RoleProfileCalls.ShouldRefuse(refusedSameProject, "/content", "profile_quota_exceeded");

        var siblingBase = $"/v1/projects/{sibling}/role-profiles";
        var refusedSibling = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Post, siblingBase, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: "First in sibling")).ToJsonString());
        RoleProfileCalls.ShouldRefuse(refusedSibling, "/content", "profile_quota_exceeded");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var save = await RoleProfileCalls.SaveAsync(
            world, first, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Edited under ceiling")), RoleProfileCalls.Tag(1));
        save.Status.ShouldBe(HttpStatusCode.Created, "an existing profile still saves under the ceiling");
    }

    /// <summary>When the ceiling is reached, a clone is refused at <c>/clone_seed</c>; a clone before it is accepted.</summary>
    [Fact]
    public async Task TenantCeiling_CloneRefused_AtCloneSeedPath()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var seed = await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-clone");
        await using var world = await RoleProfileCalls.StartAsync(
            _fixture,
            database: database.Name,
            configuration: new Dictionary<string, string?> { [RoleProfileCalls.TenantCeilingKey] = "2" });

        var first = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var clone = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(seed));
        clone.Status.ShouldBe(HttpStatusCode.Created, "the first clone takes the second slot");
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var refused = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(seed));

        RoleProfileCalls.ShouldRefuse(refused, "/clone_seed", "profile_quota_exceeded");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);
        (await RoleProfileCalls.IdentityCountAsync(_fixture, world)).ShouldBe(2);
    }

    private static async Task<List<Guid>> CreateManyAsync(RoleProfileCalls.World world, int count)
    {
        var ids = new List<Guid>(count);
        for (var index = 0; index < count; index++)
        {
            var created = await RoleProfileCalls.CreateAsync(
                world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document(name: $"Seeded profile {index:D2}")));
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            ids.Add(created.Id());
        }

        return ids;
    }
}
