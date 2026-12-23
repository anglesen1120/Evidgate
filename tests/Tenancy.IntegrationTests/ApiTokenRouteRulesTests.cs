using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Tokens;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Pure verdicts of <see cref="ApiTokenRouteRules.Refuse"/> for own, foreign and excluded routes.
/// </summary>
public sealed class ApiTokenRouteRulesTests
{
    private const string PermissionDenied = ApiErrorCode.PermissionDenied;
    private const string TokenScopeMismatch = ApiErrorCode.TokenScopeMismatch;

    [Fact]
    public void OwnProjectRead_AndMarkedByTagRead_AreAdmitted()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var foreignOrg = Guid.CreateVersion7();

        Admitted(Read(projectSegment: project.ToString("D")), org, project);
        Admitted(new ApiTokenRoute(true, true, null, null), org, project);
        Admitted(new ApiTokenRoute(true, true, org.ToString("D"), null), org, project);
        Admitted(new ApiTokenRoute(true, true, org.ToString("D"), project.ToString("D")), org, project);

        // Positive control for the foreign-org refusal below: the same shape naming the own org passes.
        Refused(new ApiTokenRoute(true, true, foreignOrg.ToString("D"), null), org, project, ApiErrorCode.NotFound, 404);
    }

    [Fact]
    public void UnmarkedReadWithoutProject_IsClosed_AndTheMarkedShapeIsAdmitted()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Refused(new ApiTokenRoute(true, null, null, null), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(true, null, org.ToString("D"), null), org, project, PermissionDenied, 403);

        Admitted(new ApiTokenRoute(true, true, null, null), org, project);
    }

    [Fact]
    public void DeniedMark_ClosesReads_EvenWithOwnProjectOrMarkedShape()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Refused(new ApiTokenRoute(true, false, null, project.ToString("D")), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(true, false, null, null), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(true, false, org.ToString("D"), project.ToString("D")), org, project, PermissionDenied, 403);

        Admitted(new ApiTokenRoute(true, true, null, project.ToString("D")), org, project);
    }

    [Fact]
    public void NonReadRoute_IsClosed_EvenWhenMarkedAllowedOrProjectMatches()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Refused(new ApiTokenRoute(false, true, null, project.ToString("D")), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(false, null, null, project.ToString("D")), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(false, true, null, null), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(false, null, org.ToString("D"), project.ToString("D")), org, project, PermissionDenied, 403);

        Admitted(new ApiTokenRoute(true, null, null, project.ToString("D")), org, project);
    }

    [Fact]
    public void WriteMarkedRoute_IsAdmitted_OnlyWithItsOwnProjectNamedAndNotDenied()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Admitted(Write(project.ToString("D"), org.ToString("D"), mark: null), org, project);
        Admitted(Write(project.ToString("D"), org.ToString("D"), mark: true), org, project);

        Refused(Write(project.ToString("D"), org.ToString("D"), mark: false), org, project, PermissionDenied, 403);
        Refused(Write(null, org.ToString("D"), mark: null), org, project, PermissionDenied, 403);
        Refused(Write(null, null, mark: null), org, project, PermissionDenied, 403);
        Refused(Write(null, null, mark: true), org, project, PermissionDenied, 403);
    }

    [Fact]
    public void WriteMarkedRoute_StillAppliesOrgAndProjectScope()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var foreignOrg = Guid.CreateVersion7();
        var foreignProject = Guid.CreateVersion7();

        Refused(Write(foreignProject.ToString("D"), org.ToString("D")), org, project, TokenScopeMismatch, 403);
        Refused(
            Write(foreignProject.ToString("D"), org.ToString("D")),
            org,
            project,
            ApiErrorCode.NotFound,
            404,
            routeProjectVisible: false);
        Refused(Write(project.ToString("D"), foreignOrg.ToString("D")), org, project, ApiErrorCode.NotFound, 404);

        // Positive control: the same shape naming the own org and project passes.
        Admitted(Write(project.ToString("D"), org.ToString("D")), org, project);
    }

    [Fact]
    public void UnmarkedWriteRoute_IsClosed_EvenWithAllowApiTokenMetadata()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Refused(new ApiTokenRoute(false, true, null, project.ToString("D")), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(false, null, null, project.ToString("D")), org, project, PermissionDenied, 403);
        Refused(new ApiTokenRoute(false, false, null, project.ToString("D")), org, project, PermissionDenied, 403);
    }

    [Fact]
    public void AnotherOrg_IsNotFound_ForVisibleAndInvisibleProjectsAndMalformedSegments()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var foreignOrg = Guid.CreateVersion7();
        var foreignProject = Guid.CreateVersion7();

        var visible = Refused(new ApiTokenRoute(true, true, foreignOrg.ToString("D"), null), org, project, ApiErrorCode.NotFound, 404);
        var invisible = Refused(new ApiTokenRoute(true, false, foreignOrg.ToString("D"), null), org, project, ApiErrorCode.NotFound, 404);
        var foreignOrgForeignProject = Refused(
            new ApiTokenRoute(true, null, foreignOrg.ToString("D"), foreignProject.ToString("D")),
            org,
            project,
            ApiErrorCode.NotFound,
            404);
        var malformedOrg = Refused(new ApiTokenRoute(true, true, "not-a-guid", null), org, project, ApiErrorCode.NotFound, 404);

        invisible.ShouldBe(visible, "the 404 body must not reveal whether the org exists");
        foreignOrgForeignProject.ShouldBe(visible, "the org check precedes the project check");
        malformedOrg.ShouldBe(visible, "a malformed org segment answers as an unknown org");

        Admitted(new ApiTokenRoute(true, true, org.ToString("D"), project.ToString("D")), org, project);
    }

    [Fact]
    public void ForeignProject_IsTokenScopeMismatchWhenVisible_AndNotFoundWhenInvisible()
    {
        var (org, project) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var foreignProject = Guid.CreateVersion7().ToString("D");
        var foreignOrg = Guid.CreateVersion7().ToString("D");

        var visible = Refused(
            new ApiTokenRoute(true, null, null, foreignProject),
            org,
            project,
            TokenScopeMismatch,
            403,
            routeProjectVisible: true);
        var invisible = Refused(
            new ApiTokenRoute(true, null, null, foreignProject),
            org,
            project,
            ApiErrorCode.NotFound,
            404,
            routeProjectVisible: false);
        var unknown = Refused(
            new ApiTokenRoute(true, null, foreignOrg, foreignProject),
            org,
            project,
            ApiErrorCode.NotFound,
            404,
            routeProjectVisible: true);
        var malformedProject = Refused(
            new ApiTokenRoute(true, null, null, "not-a-guid"),
            org,
            project,
            ApiErrorCode.NotFound,
            404,
            routeProjectVisible: false);

        invisible.ShouldBe(unknown, "a hidden project and a foreign org must answer the same 404 body");
        malformedProject.ShouldBe(invisible, "a malformed project segment is not a visible project");

        Admitted(new ApiTokenRoute(true, null, null, project.ToString("D")), org, project);
    }

    private static ApiTokenRoute Read(string? projectSegment) =>
        new(IsRead: true, Mark: null, OrgSegment: null, ProjectSegment: projectSegment);

    private static ApiTokenRoute Write(string? projectSegment, string? orgSegment, bool? mark = null) =>
        new(IsRead: false, Mark: mark, OrgSegment: orgSegment, ProjectSegment: projectSegment, WriteMarked: true);

    private static void Admitted(ApiTokenRoute route, Guid org, Guid project)
    {
        var refusal = ApiTokenRouteRules.Refuse(route, org, project, routeProjectVisible: true);
        refusal.ShouldBeNull(
            $"expected the route ({route.IsRead}, {route.Mark}, {route.OrgSegment}, {route.ProjectSegment}) to be admitted");
    }

    private static Error Refused(
        ApiTokenRoute route,
        Guid org,
        Guid project,
        string code,
        int status,
        bool routeProjectVisible = true)
    {
        var refusal = ApiTokenRouteRules.Refuse(route, org, project, routeProjectVisible);
        refusal.ShouldNotBeNull(
            $"expected the route ({route.IsRead}, {route.Mark}, {route.OrgSegment}, {route.ProjectSegment}) to be refused");
        refusal!.Code.ShouldBe(code);
        refusal.Status.ShouldBe(status);
        return refusal;
    }
}
