using System.Text.Json.Nodes;

namespace Isolation.Tests.Api;

/// <summary>
/// The agent and hosted job routes. Only a machine token holds their permissions, so org B's member and
/// <c>ci_producer</c> are refused alike for any tenant header or job id. An agent of another pool or organization is covered beside the
/// lease tables, where agents and jobs exist.
/// </summary>
public static partial class IsolationRouteCases
{
    private static IEnumerable<RouteCase> JobCases()
    {
        static ProbeRequest Claim() => new(HttpMethod.Post, "/v1/agents/jobs/claim");

        static ProbeRequest HostedClaim() => new(HttpMethod.Post, "/v1/hosted-workers/jobs/claim");

        static ProbeRequest Beat() => new(
            HttpMethod.Post,
            $"/v1/jobs/{Guid.CreateVersion7()}/heartbeat",
            new JsonObject { ["lease_id"] = Guid.CreateVersion7().ToString("D"), ["epoch"] = 1 });

        yield return Case(
            "POST",
            "/v1/agents/jobs/claim",
            (route, w) =>
            [
                new(route, "org A named in X-Evidgate-Org", runner => runner.CallerPairAsync(
                    route, "org A named in X-Evidgate-Org", ForeignHeaderCaller(w), RandomHeaderCaller(w), Claim())),
            ],
            (route, w) => [Pair(route, "org B ci_producer", ProbeExpect.ServiceRefused, OrgBService(w), Claim(), Claim())]);

        yield return Case(
            "POST",
            "/v1/hosted-workers/jobs/claim",
            (route, w) =>
            [
                new(route, "org A named in X-Evidgate-Org", runner => runner.CallerPairAsync(
                    route, "org A named in X-Evidgate-Org", ForeignHeaderCaller(w), RandomHeaderCaller(w), HostedClaim())),
            ],
            (route, w) =>
                [Pair(route, "org B ci_producer", ProbeExpect.ServiceRefused, OrgBService(w), HostedClaim(), HostedClaim())]);

        yield return Case(
            "POST",
            "/v1/jobs/{j}/heartbeat",
            (route, w) =>
            [
                new(route, "org A named in X-Evidgate-Org", runner => runner.CallerPairAsync(
                    route, "org A named in X-Evidgate-Org", ForeignHeaderCaller(w), RandomHeaderCaller(w), Beat())),
            ],
            (route, w) => [Pair(route, "unknown job in {j}", ProbeExpect.ServiceRefused, OrgBService(w), Beat(), Beat())]);
    }
}
