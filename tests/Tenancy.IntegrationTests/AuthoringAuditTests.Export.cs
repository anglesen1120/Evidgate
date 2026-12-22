using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The export route's audit row: one successful export appends exactly one <c>authoring.export</c> row naming the
/// project (or subtree node), the format and the exported row count — never a title or a cell value — while a refused
/// export appends none, and a read-only viewer can still export.
/// </summary>
public sealed partial class AuthoringAuditTests
{
    [Fact]
    public async Task Export_WritesOneAuditRow_PerSuccessfulDownload()
    {
        await using var world = await StartAsync();
        var title = "Exported title " + Guid.NewGuid().ToString("N");
        var node = await CreateAsync(world, world.Nodes, new { kind = "module", title }, "node_id");
        var viewer = await AddMemberAsync(world, "viewer");
        var asViewer = TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org);
        var before = await AuditCountAsync(world);

        var whole = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/export?format=json", asViewer);

        whole.Status.ShouldBe(HttpStatusCode.OK, $"a read-only member must still export: {whole.ErrorMessage}");
        var count = whole.Body.GetProperty("rows").GetArrayLength();
        count.ShouldBeGreaterThan(0, "the export carries the project's rows");
        (await AuditCountAsync(world)).ShouldBe(before + 1, "one export appends exactly one audit row");

        var wholeRow = await _fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select action || '|' || coalesce(object_type, '-') || '|' || coalesce(object_id, '-') || '|'
                   || actor_type || '|' || actor_id || '|' || coalesce(metadata ->> 'format', '-')
                   || '|' || coalesce(metadata ->> 'count', '-')
              from public.audit_log where org_id = '{world.Org}' order by seq desc limit 1
            """);
        wholeRow.ShouldBe($"authoring.export|project|{world.Project:D}|user|{viewer:D}|json|{count}");

        var subtree = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.Project}/authoring/export?format=json&node_id={node:D}",
            asViewer);
        subtree.Status.ShouldBe(HttpStatusCode.OK, subtree.ErrorMessage);
        var subtreeCount = subtree.Body.GetProperty("rows").GetArrayLength();

        (await AuditCountAsync(world)).ShouldBe(before + 2, "a subtree export appends its own one row");
        var subtreeRow = await _fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select action || '|' || coalesce(object_type, '-') || '|' || coalesce(object_id, '-') || '|'
                   || actor_type || '|' || actor_id || '|' || coalesce(metadata ->> 'format', '-')
                   || '|' || coalesce(metadata ->> 'count', '-')
              from public.audit_log where org_id = '{world.Org}' order by seq desc limit 1
            """);
        subtreeRow.ShouldBe($"authoring.export|feature_node|{node:D}|user|{viewer:D}|json|{subtreeCount}");

        (await _fixture.ScalarAsync<string>(
                world.Database,
                $"select coalesce(metadata::text, '') from public.audit_log where org_id = '{world.Org}' order by seq desc limit 2"))
            .ShouldNotContain(title, Case.Sensitive, "an export audit row never carries a title");
    }

    [Fact]
    public async Task RefusedExport_WritesNoAuditRow()
    {
        await using var world = await StartAsync();
        var stranger = await AddMemberAsync(world, roleCode: null);
        var asStranger = TenancyApiFactory.Resolved(user: stranger, orgHeader: world.Org);
        var before = await AuditCountAsync(world);

        var forbidden = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/export?format=csv", asStranger);
        forbidden.Status.ShouldBe(HttpStatusCode.Forbidden);

        var missingProject = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{Guid.CreateVersion7():D}/authoring/export?format=json", world.As);
        missingProject.Status.ShouldBe(HttpStatusCode.NotFound);

        var missingNode = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.Project}/authoring/export?format=json&node_id={Guid.CreateVersion7():D}",
            world.As);
        missingNode.Status.ShouldBe(HttpStatusCode.NotFound);

        var badFormat = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/export?format=xml", world.As);
        badFormat.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        (await AuditCountAsync(world)).ShouldBe(before, "a refused export appends no audit row");

        // The positive control: the same route and caller, with the format the route supports, succeeds and audits once.
        var served = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/authoring/export?format=json", world.As);
        served.Status.ShouldBe(HttpStatusCode.OK, served.ErrorMessage);
        (await AuditCountAsync(world)).ShouldBe(before + 1, "only the accepted export appends its one row");
    }

    private async Task<Guid> AddMemberAsync(World world, string? roleCode)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();

        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public."user" (id, email) values ('{user}', 'member-{user:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership}', '{world.Org}', '{user}', 'member-{user:N}@example.test', 'active')
            """);

        if (roleCode is not null)
        {
            var role = await _fixture.ScalarAsync<Guid>(
                world.Database, $"select id from public.role where code = '{roleCode}' and org_id is null");
            var granted = await world.Client.SendAsync(
                HttpMethod.Post, $"/v1/orgs/{world.Org}/memberships/{membership}/roles", world.As, new { role_id = role }, NewKey());

            granted.Status.ShouldBe(HttpStatusCode.OK, granted.ErrorMessage);
        }

        return user;
    }
}
