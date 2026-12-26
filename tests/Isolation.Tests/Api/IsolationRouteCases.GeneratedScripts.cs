namespace Isolation.Tests.Api;

/// <summary>
/// The generated script routes: generation context, register, list, detail, content, approve, stability check,
/// activate and retire, plus the project testability read. Org-B callers naming org A's project are refused identically to random ids;
/// under org B's own project, a case or a script of org A or of the sibling project is refused identically to a random
/// id (422 for a case named in a body, 404 for a script named in the path). The register positive control replays the
/// seeded script (200), so the shared world keeps its seeded scripts; the approve control runs on the one bound-step
/// script, the stability check on a draft script (200) and the activate and retire controls on a draft (409).
/// The page file routes: list and complete have own controls (complete replays a seeded ready file); upload-url has
/// none, because the host configures no object storage.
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

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/generated-scripts/{s}/content",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ScriptContentRequest(p, id),
            ScriptUnderOwnProject(ScriptContentRequest),
            own: p => ScriptContentRequest(p, p.GeneratedScriptIds[0]));

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/generated-scripts/{s}/revision",
            p => [("generated script", p.ApprovedScriptId)],
            (id, p) => ScriptRevisionRequest(p, id),
            ScriptUnderOwnProject(ScriptRevisionRequest),
            own: p => ScriptRevisionRequest(p, p.ApprovedScriptId));

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/approve",
            p => [("generated script", p.ApprovableScriptId)],
            (id, p) => ApproveScriptRequest(p, id, p.ApprovableContentHash),
            ApproveUnderOwnProject,
            own: p => ApproveScriptRequest(p, p.ApprovableScriptId, p.ApprovableContentHash),
            ownStatus: 201);

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/stability-check",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ScriptStabilityCheckRequest(p, id),
            ScriptUnderOwnProject(ScriptStabilityCheckRequest),
            own: p => ScriptStabilityCheckRequest(p, p.GeneratedScriptIds[0]));

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/activate",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ActivateScriptRequest(p, id),
            ScriptUnderOwnProject(ActivateScriptRequest),
            own: p => ActivateScriptRequest(p, p.GeneratedScriptIds[0]),
            ownStatus: 409);

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/retire",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => RetireScriptRequest(p, id),
            ScriptUnderOwnProject(RetireScriptRequest),
            own: p => RetireScriptRequest(p, p.GeneratedScriptIds[0]),
            ownStatus: 409);

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ScriptFileUploadRequest(p, id),
            ScriptUnderOwnProject(ScriptFileUploadRequest));

        yield return ObjectCaseWith("POST", "/v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete",
            p => [("script file", p.ScriptFileArtifactId)],
            (id, p) => CompleteScriptFileRequest(p, p.GeneratedScriptIds[0], id),
            ScriptFilesUnderOwnProject,
            own: p => CompleteScriptFileRequest(p, p.GeneratedScriptIds[0], p.ScriptFileArtifactId),
            foreignExpect: ProbeExpect.ArtifactNotFound);

        yield return ObjectCaseWith("GET", "/v1/projects/{p}/generated-scripts/{s}/artifacts",
            p => [("generated script", p.GeneratedScriptIds[0])],
            (id, p) => ScriptFileListRequest(p, id),
            ScriptUnderOwnProject(ScriptFileListRequest),
            own: p => ScriptFileListRequest(p, p.GeneratedScriptIds[0]));

        yield return ProjectCase("GET", "/v1/projects/{p}/testability",
            p => new(HttpMethod.Get, $"/v1/projects/{p}/testability"), ownControl: true);
    }

    private static IEnumerable<RouteProbe> ScriptFilesUnderOwnProject(ApiRoute route, IsolationWorld w)
    {
        var own = w.Acme2.Projects[0];
        var orgA = w.Acme.Projects[0];
        var sibling = w.Acme2.Projects[1];
        var random = CompleteScriptFileRequest(own, Guid.CreateVersion7(), Guid.CreateVersion7());
        return
        [
            Pair(route, "org A script file under own project", ProbeExpect.ArtifactNotFound, OrgBAdmin(w),
                CompleteScriptFileRequest(own, orgA.GeneratedScriptIds[0], orgA.ScriptFileArtifactId), random),
            Pair(route, "sibling project's script file under own project", ProbeExpect.ArtifactNotFound, OrgBAdmin(w),
                CompleteScriptFileRequest(own, sibling.GeneratedScriptIds[0], sibling.ScriptFileArtifactId), random),
        ];
    }

    private static ProbeRequest ScriptFileUploadRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/artifacts/upload-url",
            new System.Text.Json.Nodes.JsonObject
            {
                ["kind"] = "a11y_snapshot",
                ["media_type"] = "application/json",
                ["bytes"] = 1024,
                ["sha256"] = "sha256:" + new string('e', 64),
                ["step_nos"] = new System.Text.Json.Nodes.JsonArray { 1 },
            });

    private static ProbeRequest CompleteScriptFileRequest(IsolationProject p, Guid script, Guid artifact) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/artifacts/{artifact}/complete");

    private static ProbeRequest ScriptFileListRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Get, $"/v1/projects/{p.Id}/generated-scripts/{script}/artifacts");

    private static IEnumerable<RouteProbe> ApproveUnderOwnProject(ApiRoute route, IsolationWorld w)
    {
        var own = w.Acme2.Projects[0];
        var orgA = w.Acme.Projects[0];
        var sibling = w.Acme2.Projects[1];
        return
        [
            Pair(route, "org A script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                ApproveScriptRequest(own, orgA.ApprovableScriptId, orgA.ApprovableContentHash),
                ApproveScriptRequest(own, Guid.CreateVersion7(), own.ApprovableContentHash)),
            Pair(route, "sibling project's script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                ApproveScriptRequest(own, sibling.ApprovableScriptId, sibling.ApprovableContentHash),
                ApproveScriptRequest(own, Guid.CreateVersion7(), own.ApprovableContentHash)),
        ];
    }

    /// <summary>A script id of org A, and of org B's sibling project, under org B's own project: both answer 404 like a random id.</summary>
    private static Func<ApiRoute, IsolationWorld, IEnumerable<RouteProbe>> ScriptUnderOwnProject(
        Func<IsolationProject, Guid, ProbeRequest> request) =>
        (route, w) =>
        {
            var own = w.Acme2.Projects[0];
            return
            [
                Pair(route, "org A script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                    request(own, w.Acme.Projects[0].GeneratedScriptIds[0]),
                    request(own, Guid.CreateVersion7())),
                Pair(route, "sibling project's script under own project", ProbeExpect.NotFound, OrgBAdmin(w),
                    request(own, w.Acme2.Projects[1].GeneratedScriptIds[0]),
                    request(own, Guid.CreateVersion7())),
            ];
        };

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

    private static ProbeRequest ScriptContentRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Get, $"/v1/projects/{p.Id}/generated-scripts/{script}/content");

    private static ProbeRequest ScriptRevisionRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Get, $"/v1/projects/{p.Id}/generated-scripts/{script}/revision");

    private static ProbeRequest ApproveScriptRequest(IsolationProject p, Guid script, string contentHash) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/approve",
            new System.Text.Json.Nodes.JsonObject { ["content_hash"] = contentHash }, IfMatch: "\"1\"");

    private static ProbeRequest ScriptStabilityCheckRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/stability-check",
            new System.Text.Json.Nodes.JsonObject());

    private static ProbeRequest ActivateScriptRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/activate",
            new System.Text.Json.Nodes.JsonObject(), IfMatch: "\"1\"");

    private static ProbeRequest RetireScriptRequest(IsolationProject p, Guid script) =>
        new(HttpMethod.Post, $"/v1/projects/{p.Id}/generated-scripts/{script}/retire",
            new System.Text.Json.Nodes.JsonObject { ["reason"] = "withdrawn" });
}
