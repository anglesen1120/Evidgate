using System.Net;
using Evidgate.Modules.Catalog.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Who may list and resolve: a viewer lists but is refused <c>403</c> on resolve, a project-narrowed caller is refused
/// on the other project, a foreign tenant sees <c>404</c>, and no tenant setting reads no rows.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportAuthzTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts);

    [Fact]
    public async Task Viewer_ListsButCannotResolve_AndCannotCreate()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var caseId = (await world.RegisterCasesAsync(("tests/a.py", "case-a")))[0];
        var row = (await world.RowsAsync()).Single();
        var viewer = await world.MemberAsync("viewer");

        var list = await world.ListAsync(viewer);

        CaseImportWorld.ShouldBeStatus(list, HttpStatusCode.OK);
        list.Body.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(row.Id);

        var resolve = await world.ResolveAsync(row.Id, caseId, viewer);

        CaseImportWorld.ShouldBeStatus(resolve, HttpStatusCode.Forbidden);
        var dismiss = await world.DismissAsync(row.Id, viewer);

        CaseImportWorld.ShouldBeStatus(dismiss, HttpStatusCode.Forbidden);
        var create = await world.CreateAsync("suite", "new", caseId, viewer);

        CaseImportWorld.ShouldBeStatus(create, HttpStatusCode.Forbidden);
        (await world.RowsAsync()).Single().State.ShouldBe("unmapped");
    }

    [Fact]
    public async Task ProjectNarrowedCaller_OnAnotherProject_Is403()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var caseId = (await world.RegisterCasesAsync(("tests/a.py", "case-a")))[0];
        var row = (await world.RowsAsync()).Single();
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sib"));
        var maintainer = await world.MemberAsync("test_maintainer");
        var narrowed = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling);

        var list = await world.ListAsync(narrowed);

        CaseImportWorld.ShouldBeStatus(list, HttpStatusCode.Forbidden, "project_scope_mismatch");
        var resolve = await world.ResolveAsync(row.Id, caseId, TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling));

        CaseImportWorld.ShouldBeStatus(resolve, HttpStatusCode.Forbidden, "project_scope_mismatch");
        var create = await world.CreateAsync("suite", "new", caseId, TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling));

        CaseImportWorld.ShouldBeStatus(create, HttpStatusCode.Forbidden, "project_scope_mismatch");
        (await world.ListAsync(maintainer)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ForeignTenant_Gets404OnResolveAndOnListOfAForeignProject()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var row = (await world.RowsAsync()).Single();
        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("rival"));
        var otherProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, Unique.Slug("theirs"));
        var foreign = TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg);

        var resolve = await world.ResolveAsync(row.Id, Guid.CreateVersion7(), foreign);

        CaseImportWorld.ShouldBeStatus(resolve, HttpStatusCode.NotFound);
        var dismiss = await world.DismissAsync(row.Id, foreign);

        CaseImportWorld.ShouldBeStatus(dismiss, HttpStatusCode.NotFound);
        var listOwnOrgForeignProject = await world.ListAsync(world.Admin, project: otherProject);

        CaseImportWorld.ShouldBeStatus(listOwnOrgForeignProject, HttpStatusCode.NotFound);
        var listOurProjectAsOtherOrg = await world.ListAsync(foreign, project: world.Project);

        CaseImportWorld.ShouldBeStatus(listOurProjectAsOtherOrg, HttpStatusCode.NotFound);
        (await world.RowsAsync()).Single().State.ShouldBe("unmapped");
    }

    [Fact]
    public async Task NoTenantSetting_ReadsNoRows()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        (await world.RowsAsync()).Count.ShouldBe(1);

        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand("select count(*) from public.case_import_identity", connection);
        var visible = (long)(await command.ExecuteScalarAsync(Token))!;

        visible.ShouldBe(0);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using var set = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction);
        set.Parameters.AddWithValue("org", world.Org.ToString());
        await set.ExecuteScalarAsync(Token);
        await using var scoped = new NpgsqlCommand("select count(*) from public.case_import_identity", connection, transaction);
        var scopedVisible = (long)(await scoped.ExecuteScalarAsync(Token))!;

        scopedVisible.ShouldBe(1);
    }
}
