namespace Isolation.Tests.Api;

/// <summary>
/// The healing candidate reads: the same callers as the incident reads, since both need <c>healing:triage</c> and org
/// B's <c>tenant_admin</c> lacks it.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> HealingCandidateCases()
    {
        static ProbeRequest List(Guid project) => new(HttpMethod.Get, $"/v1/projects/{project}/healing/candidates");
        static ProbeRequest Detail(Guid id) => new(HttpMethod.Get, $"/v1/healing/candidates/{id}");

        var list = ProjectCase("GET", "/v1/projects/{p}/healing/candidates", List, list: true);
        yield return list with
        {
            Member = w =>
            [
                .. w.Acme.Projects.Select(p => Pair(list.Route, $"org A project {p.Slug} in {{p}}", ProbeExpect.EmptyOrNotFound,
                    HealingTriageCaller(w), List(p.Id), List(Guid.CreateVersion7()))),
                new(list.Route, "X-Evidgate-Org: A with an org-A project id", runner => runner.CallerPairAsync(
                    list.Route, "X-Evidgate-Org: A with an org-A project id", ForeignHeaderCaller(w), RandomHeaderCaller(w), List(w.Acme.Projects[0].Id))),
                OwnObject(list.Route, "own project answers 200", HealingTriageCaller(w), List(w.Acme2.Projects[0].Id)),
            ],
        };

        var detail = ObjectCase("GET", "/v1/healing/candidates/{c}", p => [("candidate", p.CandidateIds[0])], Detail);
        yield return detail with
        {
            Member = w =>
            [
                .. w.Acme.Projects.Select(p => Pair(detail.Route, $"org A candidate of project {p.Slug}", ProbeExpect.NotFound,
                    HealingTriageCaller(w), Detail(p.CandidateIds[0]), Detail(Guid.CreateVersion7()))),
                new(detail.Route, "X-Evidgate-Org: A with an org-A id", runner => runner.CallerPairAsync(
                    detail.Route, "X-Evidgate-Org: A with an org-A id", ForeignHeaderCaller(w), RandomHeaderCaller(w), Detail(w.Acme.Projects[0].CandidateIds[0]))),
                OwnObject(detail.Route, "own candidate answers 200", HealingTriageCaller(w), Detail(w.Acme2.Projects[0].CandidateIds[0])),
            ],
        };
    }
}
