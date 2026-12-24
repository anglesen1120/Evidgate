using System.Text.Json.Nodes;

namespace Isolation.Tests.Api;

/// <summary>
/// The CI catalog push route: only a <c>ci_producer</c> with <c>case:write</c> writes, so an org-B member on org A's
/// project and on a random one is refused 403 <c>forbidden</c> with the same body, and org B's <c>ci_producer</c>
/// (which holds no <c>case:write</c>) is refused like a random id; its sibling-project scope answers 403.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> CaseRegistrationCases()
    {
        const string annotationId = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f";

        static ProbeRequest Push(Guid project) => new(
            HttpMethod.Post,
            $"/v1/projects/{project}/case-registrations",
            new JsonObject
            {
                ["commit_sha"] = "aaaaaaa1111111",
                ["files"] = new JsonArray(new JsonObject
                {
                    ["path"] = "tests/probe.spec.ts",
                    ["content"] = $"// evidgate.id: {annotationId}\ntest('x', () => {{}});",
                }),
            });

        yield return Case(
            "POST",
            "/v1/projects/{p}/case-registrations",
            (route, w) =>
            {
                var probes = new List<RouteProbe>();
                probes.AddRange(w.Acme.Projects.Select(p => Pair(
                    route,
                    $"org A project {p.Slug} in {{p}}",
                    ProbeExpect.ForeignOrg,
                    OrgBAdmin(w),
                    Push(p.Id),
                    Push(Guid.CreateVersion7()))));
                probes.Add(new(route, "X-Evidgate-Org: A with an org-A project id", runner => runner.CallerPairAsync(
                    route,
                    "X-Evidgate-Org: A with an org-A project id",
                    ForeignHeaderCaller(w),
                    RandomHeaderCaller(w),
                    Push(w.Acme.Projects[0].Id))));
                return probes;
            },
            (route, w) =>
            [
                new(route, "sibling project api of the token's org", runner => runner.ScopeMismatchAsync(
                    route,
                    "sibling project api of the token's org",
                    OrgBService(w),
                    Push(w.Acme2.Projects[1].Id),
                    requireScopeCode: false)),
                Pair(route, "org A project web in {p}", ProbeExpect.ServiceRefused, OrgBService(w),
                    Push(w.Acme.Projects[0].Id), Push(Guid.CreateVersion7())),
            ]);
    }
}
