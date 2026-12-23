using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Tenant and project isolation through the routes: a foreign org's project, a sibling project of the same org and an
/// unknown profile id or version all answer 404 for list, create, read, save and history, so another scope's row is
/// never confirmed to exist.
/// </summary>
/// <remarks>
/// The foreign org is created by the same user, who is a member of both orgs; the 404 is still the answer because the
/// requested project belongs to another org than the caller's scope. Positive controls read and write the caller's own
/// project routes.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileIsolationTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileIsolationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>Every project-scoped route answers 404 for another org's project, and nothing is written.</summary>
    [Fact]
    public async Task ForeignOrgProject_Is404_OnEveryRoute()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var otherOrg = await RegistryApi.CreateOrgAsync(world.Client, world.User, Unique.Slug("globex"));
        var otherProject = await RegistryApi.CreateProjectAsync(world.Client, world.User, otherOrg, Unique.Slug("billing"));
        var foreignBase = $"/v1/projects/{otherProject}/role-profiles";
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var list = await RoleProfileCalls.GetAsync(world, foreignBase);
        list.Status.ShouldBe(HttpStatusCode.NotFound, "another org's project list is not visible");
        var createViaPath = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Post, foreignBase, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()).ToJsonString());
        createViaPath.Status.ShouldBe(HttpStatusCode.NotFound, "a create into another org's project is 404");
        var randomProfile = Guid.CreateVersion7();
        var read = await RoleProfileCalls.GetAsync(world, $"{foreignBase}/{randomProfile}");
        read.Status.ShouldBe(HttpStatusCode.NotFound);
        var save = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Put, $"{foreignBase}/{randomProfile}",
            RoleProfileCalls.SaveBody(RoleProfileCalls.Document()).ToJsonString(), RoleProfileCalls.Tag(1));
        save.Status.ShouldBe(HttpStatusCode.NotFound);
        var versions = await RoleProfileCalls.GetAsync(world, $"{foreignBase}/{randomProfile}/versions");
        versions.Status.ShouldBe(HttpStatusCode.NotFound);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var ownList = await RoleProfileCalls.GetAsync(world, world.Profiles);
        ownList.Status.ShouldBe(HttpStatusCode.OK, ownList.ErrorMessage);
        var ownCreate = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        ownCreate.Status.ShouldBe(HttpStatusCode.Created, ownCreate.ErrorMessage);
    }

    /// <summary>A sibling project of the same org cannot read, save or list another project's profile (404).</summary>
    [Fact]
    public async Task SiblingProject_Sees404_ForAnotherProjectsProfile()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var sibling = await RoleProfileCalls.SiblingProjectAsync(world);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);
        var siblingBase = $"/v1/projects/{sibling}/role-profiles";

        var list = await RoleProfileCalls.GetAsync(world, siblingBase);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        RoleProfileCalls.Items(list).ShouldBeEmpty("a sibling project lists none of another project's profiles");

        var read = await RoleProfileCalls.GetAsync(world, $"{siblingBase}/{id}");
        read.Status.ShouldBe(HttpStatusCode.NotFound, "the profile belongs to the other project");
        var exact = await RoleProfileCalls.GetAsync(world, $"{siblingBase}/{id}?version_no=1");
        exact.Status.ShouldBe(HttpStatusCode.NotFound);
        var save = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Put, $"{siblingBase}/{id}",
            RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Cross project")).ToJsonString(), RoleProfileCalls.Tag(1));
        save.Status.ShouldBe(HttpStatusCode.NotFound);
        var versions = await RoleProfileCalls.GetAsync(world, $"{siblingBase}/{id}/versions");
        versions.Status.ShouldBe(HttpStatusCode.NotFound);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var ownRead = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        ownRead.Status.ShouldBe(HttpStatusCode.OK, ownRead.ErrorMessage);
        var siblingCreate = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Post, siblingBase, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()).ToJsonString());
        siblingCreate.Status.ShouldBe(HttpStatusCode.Created, "the sibling is a valid project for its own profiles");
    }

    /// <summary>An unknown profile id or version is 404 on every route that takes it; a known one is 200.</summary>
    [Fact]
    public async Task UnknownProfileOrVersion_Is404()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var missing = Guid.CreateVersion7();
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var readMissing = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(missing));
        readMissing.Status.ShouldBe(HttpStatusCode.NotFound);
        var saveMissing = await RoleProfileCalls.SendAsync(
            world.Client, world.As, HttpMethod.Put, world.ProfileUrl(missing),
            RoleProfileCalls.SaveBody(RoleProfileCalls.Document()).ToJsonString(), RoleProfileCalls.Tag(1));
        saveMissing.Status.ShouldBe(HttpStatusCode.NotFound);
        var versionsMissing = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(missing));
        versionsMissing.Status.ShouldBe(HttpStatusCode.NotFound);
        var versionMissing = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=99");
        versionMissing.Status.ShouldBe(HttpStatusCode.NotFound);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var known = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        known.Status.ShouldBe(HttpStatusCode.OK, known.ErrorMessage);
        var knownVersion = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=1");
        knownVersion.Status.ShouldBe(HttpStatusCode.OK, knownVersion.ErrorMessage);
        var history = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(id));
        history.Status.ShouldBe(HttpStatusCode.OK, history.ErrorMessage);
    }

    /// <summary>The profile route is not reachable under a project path that is not a uuid.</summary>
    [Fact]
    public async Task NonUuidProjectSegment_IsRefused()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var list = await RoleProfileCalls.GetAsync(world, "/v1/projects/not-a-uuid/role-profiles");

        new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound }.ShouldContain(list.Status);
        var own = await RoleProfileCalls.GetAsync(world, world.Profiles);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
    }
}
