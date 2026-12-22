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

    /// <summary>A service principal scoped to another project is refused by the permission ceiling on all six routes.</summary>
    [Fact]
    public async Task ServicePrincipal_ForAnotherProject_IsRefusedByPermissionCeiling()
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

    /// <summary>A member-narrowed caller is refused with <c>project_scope_mismatch</c> on the project routes; the same caller in scope succeeds.</summary>
    [Fact]
    public async Task ProjectNarrowedCaller_ForeignProject_IsProjectScopeMismatch()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var seed = await RoleProfileCalls.SeedTemplateAsync(_fixture, database.Name, "zeta-scope");
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts, database: database.Name);
        var sibling = await RoleProfileCalls.SiblingProjectAsync(world);
        var id = await RoleProfileCalls.CreatedAsync(world);
        var narrowed = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling);
        var inScope = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: world.Project);
        var before = await RoleProfileCalls.CountsAsync(_fixture, world);

        foreach (var url in new[] { world.Profiles, world.ProfileUrl(id), world.VersionsUrl(id) })
        {
            var mismatch = await RoleProfileCalls.GetAsync(world, url, narrowed);
            mismatch.Status.ShouldBe(HttpStatusCode.Forbidden, $"a caller narrowed to another project may not read {url}");
            mismatch.ErrorCode.ShouldBe("project_scope_mismatch");

            var allowed = await RoleProfileCalls.GetAsync(world, url, inScope);
            allowed.Status.ShouldBe(HttpStatusCode.OK, $"the project-scoped founder reads {url}");
        }

        var refusedCreate = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), caller: narrowed);
        refusedCreate.Status.ShouldBe(HttpStatusCode.Forbidden, "a caller narrowed to another project may not create");
        refusedCreate.ErrorCode.ShouldBe("project_scope_mismatch");

        var refusedClone = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CloneBody(Guid.CreateVersion7()), caller: narrowed);
        refusedClone.Status.ShouldBe(HttpStatusCode.Forbidden, "a caller narrowed to another project may not clone");
        refusedClone.ErrorCode.ShouldBe("project_scope_mismatch");

        var refusedSave = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "Scoped")), RoleProfileCalls.Tag(1), caller: narrowed);
        refusedSave.Status.ShouldBe(HttpStatusCode.Forbidden, "a caller narrowed to another project may not save");
        refusedSave.ErrorCode.ShouldBe("project_scope_mismatch");
        await RoleProfileCalls.AssertUnchangedAsync(_fixture, world, before);

        var created = await RoleProfileCalls.CreateAsync(
            world, RoleProfileCalls.CreateBody(RoleProfileCalls.Document()), caller: inScope);
        created.Status.ShouldBe(HttpStatusCode.Created, "the in-scope control creates");
        var cloned = await RoleProfileCalls.CreateAsync(world, RoleProfileCalls.CloneBody(seed), caller: inScope);
        cloned.Status.ShouldBe(HttpStatusCode.Created, "the in-scope control clones");
        var saved = await RoleProfileCalls.SaveAsync(
            world, id, RoleProfileCalls.SaveBody(RoleProfileCalls.Document(name: "In scope")), RoleProfileCalls.Tag(1), caller: inScope);
        saved.Status.ShouldBe(HttpStatusCode.Created, "the in-scope control saves");
    }

    /// <summary>A service principal carrying the member permission claims is refused by the permission ceiling on every route.</summary>
    [Fact]
    public async Task ServicePrincipal_WithMemberClaims_IsRefusedByPermissionCeiling()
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
