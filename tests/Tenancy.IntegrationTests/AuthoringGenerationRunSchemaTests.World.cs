using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>Seeded tenants and AI-call rows for the generation schema cases.</summary>
public sealed partial class AuthoringGenerationRunSchemaTests
{
    private const string InsertCall = """
        insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
        values (@id, @org, @project, 'authoring_generation', 'test-model', 'v1', 'ok')
        """;

    private Task<TenantScope> AppAsync(World w) => TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), w.Org);

    private async Task<Guid> NewCallAsync(string database, Guid org, Guid project)
    {
        var id = Guid.CreateVersion7();
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        (await owner.ExecuteAsync(InsertCall, ("id", id), ("org", org), ("project", project))).ShouldBe(1);
        await owner.CommitAsync();
        return id;
    }

    private sealed record World(string Database, Guid Org, Guid OrgB, Guid Project, Guid ProjectB, Guid Sibling, Guid Member, Guid ForeignMember);

    private async Task<World> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var projectB = Guid.CreateVersion7();
        var sibling = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var userB = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var foreignMember = Guid.CreateVersion7();

        await using var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        foreach (var (orgId, memberId, userId) in new[] { (org, member, user), (orgB, foreignMember, userB) })
        {
            await seed.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@org, 'gen', @slug)",
                ("org", orgId), ("slug", Unique.Slug("gen")));
            await seed.ExecuteAsync(
                "insert into public.\"user\" (id, email) values (@user, @email)",
                ("user", userId), ("email", $"gen-{userId:N}@example.test"));
            await seed.ExecuteAsync(
                "insert into public.membership (id, org_id, user_id, invited_email, status) values (@id, @org, @user, @email, 'active')",
                ("id", memberId), ("org", orgId), ("user", userId), ("email", $"gen-{userId:N}@example.test"));
        }

        foreach (var (id, orgId, name, slug, prefix) in new[]
        {
            (project, org, "Shop", "shop", "SHOP"), (sibling, org, "Other", "other", "OTHR"), (projectB, orgB, "Second", "second", "SCND"),
        })
        {
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug, case_prefix) values (@id, @org, @name, @slug, @prefix)",
                ("id", id), ("org", orgId), ("name", name), ("slug", slug), ("prefix", prefix));
        }

        await seed.CommitAsync();
        return new World(database, org, orgB, project, projectB, sibling, member, foreignMember);
    }
}
