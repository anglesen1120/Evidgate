using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One tenant scene with a requirement at version 2 and two links stale at version 1.</summary>
internal sealed record RequirementReviewScene(
    RequirementTestWorld World,
    Action<HttpRequestHeaders> Caller,
    RequirementLinkTargets Targets,
    Guid Requirement,
    Guid Version1,
    Guid Version2,
    string ETag2,
    Guid ItemLink,
    Guid CaseLink) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => World.DisposeAsync();
}

internal static class RequirementReviewTestSupport
{
    internal static string RequirementPath(Guid project, Guid requirement) =>
        $"/v1/projects/{project:D}/authoring/requirements/{requirement:D}";

    internal static string LinkPath(RequirementReviewScene scene, Guid link, string action) =>
        RequirementPath(scene.World.Project, scene.Requirement) + $"/links/{link:D}/{action}";

    internal static string LinkPath(Guid project, Guid requirement, Guid link, string action) =>
        RequirementPath(project, requirement) + $"/links/{link:D}/{action}";

    internal static object RelinkBody(RequirementReviewScene scene, Guid pinned, Guid expected) =>
        new { pinned_version_id = pinned, expected_version_id = expected };

    internal static object DismissBody(RequirementReviewScene scene, Guid pinned, Guid expected, string? reason) =>
        new { pinned_version_id = pinned, expected_version_id = expected, reason };

    internal static async Task<RequirementReviewScene> SceneAsync(PostgresTenancyFixture fixture)
    {
        var world = await RequirementTestWorld.StartAsync(fixture);
        var caller = TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org);
        var targets = await RequirementLinkTestData.SeedAsync(world);
        var created = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/requirements", caller,
            new { kind = "user_story", title = "Pay by card", body = RequirementTestWorld.Body }, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var requirement = created.Id("requirement_id");
        var version1 = created.Id("version_id");
        var itemLink = await CreateLinkAsync(world, caller, requirement, new { checklist_item_id = targets.Item, expected_version_id = version1 });
        var caseLink = await CreateLinkAsync(world, caller, requirement, new { manual_test_case_id = targets.ApprovedCase, expected_version_id = version1 });
        var edited = await world.Client.SendAsync(
            HttpMethod.Patch, RequirementPath(world.Project, requirement), caller,
            new { body = "Edited wording for change review." }, NewKey(), created.ETag);
        edited.Status.ShouldBe(HttpStatusCode.OK, edited.ErrorMessage);
        var version2 = await RequirementLinkTestData.HeadVersionIdAsync(world, requirement);

        return new RequirementReviewScene(world, caller, targets, requirement, version1, version2, edited.ETag!, itemLink, caseLink);
    }

    internal static async Task<Guid> CreateLinkAsync(
        RequirementTestWorld world, Action<HttpRequestHeaders> caller, Guid requirement, object body)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, RequirementPath(world.Project, requirement) + "/links", caller, body, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        return answer.Id("link_id");
    }

    internal static async Task<JsonElement> CoverageAsync(RequirementReviewScene scene, Guid? requirement = null)
    {
        var answer = await scene.World.Client.SendAsync(
            HttpMethod.Get, RequirementPath(scene.World.Project, requirement ?? scene.Requirement) + "/coverage", scene.Caller);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return answer.Body;
    }

    /// <summary>One coverage target; every read also pins that <c>state</c> never disagrees with <c>stale</c>.</summary>
    internal static JsonElement Target(JsonElement coverage, Guid link)
    {
        var target = coverage.GetProperty("targets").EnumerateArray().Single(item => item.GetProperty("link_id").GetGuid() == link);
        target.GetProperty("state").GetString()
            .ShouldBe(target.GetProperty("stale").GetBoolean() ? "requirement_changed" : "current");
        return target;
    }

    internal static Task<long> ReviewCountAsync(RequirementReviewScene scene, Guid? link = null)
    {
        var filter = link is { } id ? $" and link_id = '{id:D}'" : string.Empty;
        return scene.World.Fixture.ScalarAsync<long>(
            scene.World.Database,
            $"select count(*) from public.requirement_link_review where org_id = '{scene.World.Org:D}'{filter}");
    }

    internal static Task<long> AuditCountAsync(RequirementReviewScene scene, string? action = null)
    {
        var filter = action is null ? string.Empty : $" and action = '{action}'";
        return scene.World.Fixture.ScalarAsync<long>(
            scene.World.Database,
            $"select count(*) from public.audit_log where org_id = '{scene.World.Org:D}'{filter}");
    }

    internal static Task<long> LinkCountAsync(RequirementReviewScene scene) =>
        scene.World.Fixture.ScalarAsync<long>(
            scene.World.Database,
            $"select count(*) from public.requirement_link where project_id = '{scene.World.Project:D}'");

    internal static Task<Guid> LinkPinAsync(RequirementReviewScene scene, Guid link) =>
        scene.World.Fixture.ScalarAsync<Guid>(
            scene.World.Database,
            $"select requirement_version_id from public.requirement_link where id = '{link:D}'");

    internal static async Task<Action<HttpRequestHeaders>> ViewerAsync(PostgresTenancyFixture fixture, RequirementTestWorld world)
    {
        var user = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        await fixture.ExecuteAsync(world.Database, $"""
            insert into public."user" (id, email) values ('{user}', 'review-{user:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{member}', '{world.Org}', '{user}', 'review-{user:N}@example.test', 'active');
            """);
        var role = await fixture.ScalarAsync<Guid>(
            world.Database, "select id from public.role where org_id is null and code = 'viewer'");
        var granted = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/orgs/{world.Org:D}/memberships/{member:D}/roles",
            TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org), new { role_id = role }, NewKey());
        granted.Status.ShouldBe(HttpStatusCode.OK, granted.ErrorMessage);
        return TenancyApiFactory.Resolved(user: user, orgHeader: world.Org);
    }
}
