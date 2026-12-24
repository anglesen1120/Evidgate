namespace Isolation.Tests.Api;

/// <summary>
/// The generated script routes: generation context, register, list and detail. Org-B callers naming org A's project are
/// refused identically to random ids; under org B's own project, a case or a script of org A or of the sibling project
/// is refused identically to a random id (422 for a case named in a body, 404 for a script named in the path). The
/// register positive control replays the seeded script (200), so the shared world keeps its two scripts.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> GeneratedScriptCases()
    {
        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/context",
            p => [("case", p.ManualRunApprovedCaseId)],
            (id, p) => ScriptContextRequest(p, id),
            (route, w) => OtherCasesUnderOwnProject(route, w, ScriptContextRequest),
            own: p => ScriptContextRequest(p, p.ManualRunApprovedCaseId));

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts",
            p => [("case", p.ManualRunApprovedCaseId)],
            (id, p) => RegisterScriptRequest(p, id),
            (route, w) => OtherCasesUnderOwnProject(route, w, RegisterScriptRequest),
            own: p => RegisterScriptRequest(p, p.ManualRunApprovedCaseId));

        yield return ProjectCase("GET", "/v1/projects/{p}/generated-scripts",
            p => new(HttpMethod.Get, $"/v1/projects/{p}/generated-scripts?limit=1"), list: true, ownControl: true);

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/generated-scripts/{s}",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ScriptDetailRequest(p, id),
            (route, w) =>
            {
                var own = w.Acme2.Projects[0];
                return
                [
                    Pair(route, "org A script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                        ScriptDetailRequest(own, w.Acme.Projects[0].GeneratedScriptIds[0]),
                        ScriptDetailRequest(own, Guid.CreateVersion7())),
                    Pair(route, "sibling project's script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                        ScriptDetailRequest(own, w.Acme2.Projects[1].GeneratedScriptIds[0]),
                        ScriptDetailRequest(own, Guid.CreateVersion7())),
                ];
            },
            own: p => ScriptDetailRequest(p, p.GeneratedScriptIds[0]));
    }

    private static IEnumerable<RouteProbe> OtherCasesUnderOwnProject(
        ApiRoute route, IsolationWorld w, Func<IsolationProject, Guid, ProbeRequest> request)
    {
        var own = w.Acme2.Projects[0];
        return
        [
            Pair(route, "org A case under own project", ProbeExpect.NotSuccess, OrgBAdmin(w),
                request(own, w.Acme.Projects[0].ManualRunApprovedCaseId), request(own, Guid.CreateVersion7())),
            Pair(route, "sibling project's case under own project", ProbeExpect.NotSuccess, OrgBAdmin(w),
                request(own, w.Acme2.Projects[1].ManualRunApprovedCaseId), request(own, Guid.CreateVersion7())),
        ];
    }

    private static ProbeRequest ScriptContextRequest(IsolationProject p, Guid caseId) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/context", GeneratedScriptSeed.ContextBody(caseId));

    private static ProbeRequest RegisterScriptRequest(IsolationProject p, Guid caseId) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts", p.ScriptRegistration.Body(caseId));

    private static ProbeRequest ScriptDetailRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Get, $"/v1/projects/{p.Id}/generated-scripts/{script}");
}
