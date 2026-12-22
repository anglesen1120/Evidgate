using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Permission and project-scope checks through the routes: a read-only member reads the list, profile, history and
/// templates but is refused a create and a save (403), and a project-scoped credential for another project is refused
/// every route (403), with nothing written.
/// </summary>
/// <remarks>
/// The founder's own calls are the positive controls; the read-only members are seeded with their built-in role as
/// the owner, so the assertions test the permission evaluator against the role rows rather than a grant route.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileAuthorizationTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileAuthorizationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>A member holding <c>authoring:read</c> without <c>project:write</c> reads every read route and is refused create and save.</summary>
    [Theory]
    [InlineData("qa_engineer")]
    [InlineData("viewer")]
    public async Task ReadOnlyRole_ReadsButCannotCreateOrSave(string role)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var member = await RoleProfileCalls.AddMemberAsync(_fixture, world, role);
        var caller = world.CallerFor(member);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        foreach (var url in new[] { world.Profiles, world.ProfileUrl(id), world.VersionsUrl(id), "/v1/role-prompt-templates" })
        {
            var read = await RoleProfileCalls.GetAsync(world, url, caller);
            read.Status.ShouldBe(HttpStatusCode.OK, $"{role} reads {url}: {read.ErrorMessage}");
        }

        var refusedCreate = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), caller: caller);
        refusedCreate.Status.ShouldBe(HttpStatusCode.Forbidden, $"{role} may not create a profile");
        refusedCreate.ErrorCode.ShouldBe("forbidden");

        var refusedClone = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CloneBody(Guid.CreateVersion7()), caller: caller);
        refusedClone.Status.ShouldBe(HttpStatusCode.Forbidden, $"{role} may not clone a template");

        var refusedSave = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Refused")), RoleProfileCalls.Tag(1), caller: caller);
        refusedSave.Status.ShouldBe(HttpStatusCode.Forbidden, $"{role} may not save a profile");
        refusedSave.ErrorCode.ShouldBe("forbidden");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var founderCreate = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        founderCreate.Status.ShouldBe(HttpStatusCode.Created, "the founder's create is the control");
        var founderSave = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Founder")), RoleProfileCalls.Tag(1));
        founderSave.Status.ShouldBe(HttpStatusCode.Created, "the founder's save is the control");
    }

    /// <summary>A project-scoped credential for another project is refused 403 on all six routes.</summary>
    [Fact]
    public async Task ProjectScopedCredential_ForAnotherProject_Is403()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var sibling = await RoleProfileCalls.SiblingProjectAsync(world);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var otherProject = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: sibling,
            servicePermissions: ["authoring:read", "project:write"]);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        var reads = new[]
        {
            await RoleProfileCalls.GetAsync(world, world.Profiles, otherProject),
            await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id), otherProject),
            await RoleProfileCalls.GetAsync(world, world.VersionsUrl(id), otherProject),
            await RoleProfileCalls.GetAsync(world, "/v1/role-prompt-templates", otherProject),
        };
        reads.ShouldAllBe(read => read.Status == HttpStatusCode.Forbidden);

        var create = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), caller: otherProject);
        create.Status.ShouldBe(HttpStatusCode.Forbidden, "a credential scoped to another project may not create");
        create.ErrorCode.ShouldBe("forbidden");

        var clone = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CloneBody(Guid.CreateVersion7()), caller: otherProject);
        clone.Status.ShouldBe(HttpStatusCode.Forbidden, "a credential scoped to another project may not clone");

        var save = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Scoped")), RoleProfileCalls.Tag(1), caller: otherProject);
        save.Status.ShouldBe(HttpStatusCode.Forbidden, "a credential scoped to another project may not save");
        save.ErrorCode.ShouldBe("forbidden");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var ownRead = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        ownRead.Status.ShouldBe(HttpStatusCode.OK, "the founder reads their project's profile");
        var ownCreate = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()));
        ownCreate.Status.ShouldBe(HttpStatusCode.Created, "the founder creates in their project");
    }

    /// <summary>A service principal carrying the member permission claims is refused every role-profile route.</summary>
    [Fact]
    public async Task ServicePrincipal_WithMemberClaims_Is403()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var service = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: ["authoring:read", "project:write"]);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        foreach (var url in new[] { world.Profiles, world.ProfileUrl(id), world.VersionsUrl(id), "/v1/role-prompt-templates" })
        {
            var read = await RoleProfileCalls.GetAsync(world, url, service);
            read.Status.ShouldBe(HttpStatusCode.Forbidden, $"a service principal does not read {url}");
        }

        var create = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), caller: service);
        create.Status.ShouldBe(HttpStatusCode.Forbidden);
        var save = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Service")), RoleProfileCalls.Tag(1), caller: service);
        save.Status.ShouldBe(HttpStatusCode.Forbidden);
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var founder = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id));
        founder.Status.ShouldBe(HttpStatusCode.OK, founder.ErrorMessage);
    }
}
