using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace Isolation.Tests.Api;

/// <summary>
/// The manual run routes: create, list, one run, record a result, bind a release and close. Org-B callers naming
/// org A's project, run, run case, case or release are refused identically to random ids; the caller's own open run
/// is the positive control. Closing consumes the run, so its positive control closes the project's second seed run,
/// which no other case touches.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> ManualRunCases()
    {
        yield return ProjectCase("GET", "/v1/projects/{p}/manual-runs",
            p => new(HttpMethod.Get, $"/v1/projects/{p}/manual-runs"), list: true, ownControl: true);

        yield return ProjectBodyCase("POST", "/v1/projects/{p}/manual-runs",
            p => CreateManualRunRequest(p.Id, p.ManualRunApprovedCaseId),
            () => CreateManualRunRequest(Guid.CreateVersion7(), Guid.CreateVersion7()),
            (route, w) => new(route, "own approved case answers 201", runner => runner.OwnObjectAsync(
                route, "own approved case answers 201", OrgBAdmin(w),
                CreateManualRunRequest(w.Acme2.Projects[0].Id, w.Acme2.Projects[0].ManualRunApprovedCaseId), expectedStatus: 201)));

        yield return ObjectCaseWith("GET", "/v1/manual-runs/{r}", p => [("manual run", p.ManualRunId)],
            (id, _) => new(HttpMethod.Get, $"/v1/manual-runs/{id}"), (_, _) => [],
            own: p => new(HttpMethod.Get, $"/v1/manual-runs/{p.ManualRunId}"));

        yield return ObjectCaseWith("POST", "/v1/manual-runs/{r}/results", p => [("manual run", p.ManualRunId)],
            (id, p) => RecordManualResultRequest(id, p.ManualRunCaseId),
            (route, w) =>
            {
                var own = w.Acme2.Projects[0];
                return
                [
                    Pair(route, "org A run case under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        RecordManualResultRequest(own.ManualRunId, w.Acme.Projects[0].ManualRunCaseId),
                        RecordManualResultRequest(own.ManualRunId, Guid.CreateVersion7())),
                    Pair(route, "sibling project's own run case under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        RecordManualResultRequest(own.ManualRunId, w.Acme2.Projects[1].ManualRunCaseId),
                        RecordManualResultRequest(own.ManualRunId, Guid.CreateVersion7())),
                ];
            },
            own: p => RecordManualResultRequest(p.ManualRunId, p.ManualRunCaseId),
            ownStatus: 201);

        yield return ObjectCaseWith("POST", "/v1/manual-runs/{r}/release", p => [("manual run", p.ManualRunId)],
            (id, p) => BindManualRunReleaseRequest(id, p.ReleaseId),
            (route, w) =>
            {
                var own = w.Acme2.Projects[0];
                return
                [
                    Pair(route, "org A release under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        BindManualRunReleaseRequest(own.ManualRunId, w.Acme.Projects[0].ReleaseId),
                        BindManualRunReleaseRequest(own.ManualRunId, Guid.CreateVersion7())),
                    Pair(route, "sibling project's own release under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        BindManualRunReleaseRequest(own.ManualRunId, w.Acme2.Projects[1].ReleaseId),
                        BindManualRunReleaseRequest(own.ManualRunId, Guid.CreateVersion7())),
                ];
            },
            own: p => BindManualRunReleaseRequest(p.ManualRunId, p.ReleaseId),
            ownStatus: 200);

        yield return ObjectCaseWith("POST", "/v1/manual-runs/{r}/close", p => [("manual run", p.ManualRunId)],
            (id, _) => new(HttpMethod.Post, $"/v1/manual-runs/{id}/close"),
            (_, _) => [],
            own: p => new(HttpMethod.Post, $"/v1/manual-runs/{p.ManualRunIds[1]:D}/close"),
            ownStatus: 200);

        yield return ObjectCaseWith("GET", "/v1/manual-runs/{r}/summary", p => [("manual run", p.ManualRunId)],
            (id, _) => new(HttpMethod.Get, $"/v1/manual-runs/{id}/summary"), (_, _) => [],
            own: p => new(HttpMethod.Get, $"/v1/manual-runs/{p.ManualRunId}/summary"));

        // No own 200 control on upload-url: this host configures no object storage, and the body is shape-valid so a
        // denied caller is refused by the permission stage while a foreign run or run case is refused as unknown.
        yield return ObjectCaseWith("POST", "/v1/manual-runs/{r}/cases/{c}/files/upload-url",
            p => [("manual run", p.ManualRunId)],
            (id, p) => ManualEvidenceUploadRequest(id, p.ManualRunCaseId),
            (route, w) =>
            {
                var own = w.Acme2.Projects[0];
                return
                [
                    Pair(route, "org A run case under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        ManualEvidenceUploadRequest(own.ManualRunId, w.Acme.Projects[0].ManualRunCaseId),
                        ManualEvidenceUploadRequest(own.ManualRunId, Guid.CreateVersion7())),
                    Pair(route, "sibling project's own run case under own run", ProbeExpect.NotFound, OrgBAdmin(w),
                        ManualEvidenceUploadRequest(own.ManualRunId, w.Acme2.Projects[1].ManualRunCaseId),
                        ManualEvidenceUploadRequest(own.ManualRunId, Guid.CreateVersion7())),
                ];
            });

        yield return Case(
            "POST",
            "/v1/manual-runs/{r}/cases/{c}/files/{a}/complete",
            (route, w) =>
            {
                var orgA = w.Acme.Projects[0];
                var own = w.Acme2.Projects[0];
                var sibling = w.Acme2.Projects[1];
                return
                [
                    Pair(route, "org A run case and file under own run", ProbeExpect.ArtifactNotFound, OrgBAdmin(w),
                        CompleteManualEvidenceUpload(own.ManualRunId, orgA.ManualRunCaseId, orgA.ManualEvidenceArtifactId),
                        CompleteManualEvidenceUpload(own.ManualRunId, Guid.CreateVersion7(), Guid.CreateVersion7())),
                    Pair(route, "sibling project's own file under own run", ProbeExpect.ArtifactNotFound, OrgBAdmin(w),
                        CompleteManualEvidenceUpload(own.ManualRunId, sibling.ManualRunCaseId, sibling.ManualEvidenceArtifactId),
                        CompleteManualEvidenceUpload(own.ManualRunId, Guid.CreateVersion7(), Guid.CreateVersion7())),
                    new(route, "X-Evidgate-Org: A with an org-A id", runner => runner.CallerPairAsync(
                        route, "X-Evidgate-Org: A with an org-A id", ForeignHeaderCaller(w), RandomHeaderCaller(w),
                        CompleteManualEvidenceUpload(orgA.ManualRunId, orgA.ManualRunCaseId, orgA.ManualEvidenceArtifactId))),
                    OwnObject(route, "own file answers 200", OrgBAdmin(w),
                        CompleteManualEvidenceUpload(own.ManualRunId, own.ManualRunCaseId, own.ManualEvidenceArtifactId)),
                ];
            },
            (route, w) =>
            {
                var orgA = w.Acme.Projects[0];
                return
                [
                    Pair(route, "org A run case and file", ProbeExpect.ServiceRefused, OrgBService(w),
                        CompleteManualEvidenceUpload(orgA.ManualRunId, orgA.ManualRunCaseId, orgA.ManualEvidenceArtifactId),
                        CompleteManualEvidenceUpload(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7())),
                ];
            });
    }

    private static ProbeRequest ManualEvidenceUploadRequest(Guid run, Guid runCase) =>
        new(HttpMethod.Post, $"/v1/manual-runs/{run}/cases/{runCase}/files/upload-url", new JsonObject
        {
            ["kind"] = "screenshot",
            ["media_type"] = "image/png",
            ["bytes"] = 1024,
            ["sha256"] = "sha256:" + new string('e', 64),
            ["file_name"] = "isolation screenshot.png",
        });

    private static ProbeRequest CompleteManualEvidenceUpload(Guid run, Guid runCase, Guid artifact) =>
        new(HttpMethod.Post, $"/v1/manual-runs/{run}/cases/{runCase}/files/{artifact}/complete");

    private static JsonObject CreateManualRunBody(Guid caseId) => new()
    {
        ["name"] = "isolation manual run",
        ["build_label"] = "isolation-build",
        ["selection"] = new JsonObject { ["case_ids"] = new JsonArray { caseId } },
    };

    private static ProbeRequest CreateManualRunRequest(Guid project, Guid caseId) =>
        new(HttpMethod.Post, $"/v1/projects/{project}/manual-runs", CreateManualRunBody(caseId));

    private static ProbeRequest RecordManualResultRequest(Guid run, Guid runCase) =>
        new(HttpMethod.Post, $"/v1/manual-runs/{run}/results", new JsonObject
        {
            ["run_case_id"] = runCase.ToString("D"),
            ["status"] = "passed",
        });

    private static ProbeRequest BindManualRunReleaseRequest(Guid run, Guid release) =>
        new(HttpMethod.Post, $"/v1/manual-runs/{run}/release", new JsonObject
        {
            ["release_id"] = release.ToString("D"),
        });
}
