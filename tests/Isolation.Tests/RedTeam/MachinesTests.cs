using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// An agent, a hosted worker and a hosted job of one org, aimed at another org's pool, job, run, slot and script:
/// every answer is the one an id that names nothing gets, and each token still works on its own rows.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class MachinesTests(RedTeamFixture red) : RedTeamTest(red)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Attack(AttackClass.MachineTokens)]
    public void MachineRoutes_ServedByTheHost_AreExactlyTheClosedTable()
    {
        var served = Red.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

        foreach (var kind in Enum.GetValues<MachineKind>())
        {
            var open = served.Where(endpoint => Opens(endpoint, kind))
                .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                    .Select(method => $"{method} {endpoint.RoutePattern.RawText}"))
                .ToHashSet(StringComparer.Ordinal);
            var listed = MachineRoutes.All.Where(route => route.Kinds.Contains(kind))
                .Select(route => route.Name)
                .ToHashSet(StringComparer.Ordinal);

            open.Except(listed).ShouldBeEmpty($"{kind}: served to the token but not in the table, so never attacked");
            listed.Except(open).ShouldBeEmpty($"{kind}: in the table but no longer served to the token");
        }
    }

    [Fact]
    [Attack(AttackClass.MachineTokens)]
    public async Task AgentToken_OnAnotherOrgsPoolJobRunAndSlot_IsAnsweredAsIfNothingExisted()
    {
        await MachineSeeding.RenewAttackerLeasesAsync(Red, Token);
        var mine = Red.Machines.Attacker.Agent;
        using var client = Red.Factory.ServiceClient(await MachineCredentials.AgentAsync(Red, mine));

        await AttackAsync(client, MachineKind.Agent, mine.Job);

        await OwnJobAnswersAsync(client, mine.Job);
    }

    [Fact]
    [Attack(AttackClass.MachineTokens)]
    public async Task HostedJobToken_OnAnotherOrgsJobRunSlotAndScript_IsAnsweredAsIfNothingExisted()
    {
        await MachineSeeding.RenewAttackerLeasesAsync(Red, Token);
        var mine = Red.Machines.Attacker.Hosted;
        using var client = Red.Factory.ServiceClient(MachineCredentials.HostedJob(Red, mine));

        await AttackAsync(client, MachineKind.HostedJob, mine.Job);

        using var revision = await SendAsync(client, MachineRoutes.Revision, MachineIds.Of(mine.Job), orgHeader: null);
        var body = await revision.Content.ReadAsStringAsync(Token);
        revision.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("content_hash").GetString().ShouldBe(mine.Job.ContentHash);
        await OwnJobAnswersAsync(client, mine.Job);
    }

    [Fact]
    [Attack(AttackClass.MachineTokens)]
    public async Task HostedWorkerToken_OnAnotherOrgsJobRunSlotAndScript_IsRefusedAndClaimsNothing()
    {
        var mine = Red.Machines.Attacker.Hosted;
        using var client = Red.Factory.ServiceClient(await MachineCredentials.WorkerAsync(Red, mine));

        // A worker is not the holder of any job: only the job token its claim hands out opens a job route.
        await AttackAsync(client, MachineKind.HostedWorker, mine.Job);

        using var claim = await SendAsync(client, MachineRoutes.WorkerClaim, MachineIds.Of(mine.Job), orgHeader: null);
        var body = await claim.Content.ReadAsStringAsync(Token);
        claim.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("job").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    [Attack(AttackClass.MachineTokens)]
    public async Task MachineToken_CarryingAnotherOrgsHeader_StaysInItsOwnOrg()
    {
        await MachineSeeding.RenewAttackerLeasesAsync(Red, Token);
        var agent = Red.Machines.Attacker.Agent;
        var hosted = Red.Machines.Attacker.Hosted;

        foreach (var (token, job) in new[]
        {
            (await MachineCredentials.AgentAsync(Red, agent), agent.Job),
            (MachineCredentials.HostedJob(Red, hosted), hosted.Job),
        })
        {
            using var client = Red.Factory.ServiceClient(token);
            using var beat = await SendAsync(client, MachineRoutes.Heartbeat, MachineIds.Of(job), Red.VictimOrg.Id);
            beat.StatusCode.ShouldBe(HttpStatusCode.OK, await beat.Content.ReadAsStringAsync(Token));

            using var upload = await SendAsync(client, MachineRoutes.UploadUrl, MachineIds.Of(job), Red.VictimOrg.Id);
            var body = await Red.Victim.AssertNoForeignAsync(upload, "upload-url naming another org", MachineIds.Of(job).Guids);
            upload.StatusCode.ShouldBe(HttpStatusCode.OK, body);
            using var document = JsonDocument.Parse(body);
            document.RootElement.GetProperty("object_key").GetString()!
                .ShouldStartWith($"pending/{Red.Attacker.Id:D}/", customMessage: "the header moved the upload's org");
        }
    }

    // Every table route, with each id it names swapped for another org's job: with and without that org's header.
    private async Task AttackAsync(HttpClient client, MachineKind kind, MachineJob own)
    {
        var mine = MachineIds.Of(own);
        var victims = Red.Machines.Victim;
        foreach (var theirs in new[] { MachineIds.Of(victims.Agent.Job), MachineIds.Of(victims.Hosted.Job) })
        {
            foreach (var route in MachineRoutes.All)
            {
                var allowed = route.Kinds.Contains(kind);
                var whole = !allowed ? HttpStatusCode.Forbidden
                    : route.Ids.Count == 0 ? HttpStatusCode.OK
                    : HttpStatusCode.NotFound;

                // Each id alone on top of the caller's own, then all of them together.
                var swaps = route.Ids.Count > 1
                    ? route.Ids.Select(id => new[] { id }).Append([.. route.Ids])
                    : [[.. route.Ids]];
                foreach (var fields in swaps)
                {
                    var expected = !allowed || fields.Length == route.Ids.Count ? whole : (HttpStatusCode?)null;
                    await ProbeAsync(client, route.Name, mine.With(theirs, fields),
                        mine.With(MachineIds.Nonexistent(mine), fields), expected);
                }
            }
        }
    }

    private async Task ProbeAsync(
        HttpClient client, string route, MachineIds attack, MachineIds nothing, HttpStatusCode? expected)
    {
        foreach (var named in new[] { false, true })
        {
            var context = $"{route} {attack}{(named ? " naming the other org" : string.Empty)}";
            using var reference = await SendAsync(client, route, nothing, named ? Guid.CreateVersion7() : null);
            var referenceBody = await reference.Content.ReadAsStringAsync(Token);
            using var response = await SendAsync(client, route, attack, named ? Red.VictimOrg.Id : null);
            var body = await Red.Victim.AssertNoForeignAsync(response, context, attack.Guids);

            Comparable(response.StatusCode, body)
                .ShouldBe(Comparable(reference.StatusCode, referenceBody), context);
            if (expected is { } status)
            {
                response.StatusCode.ShouldBe(status, $"{context}: {body}");
            }
            else
            {
                ((int)response.StatusCode).ShouldBeInRange(400, 499, $"{context}: {body}");
            }
        }
    }

    // The positive control: the same requests, naming only the holder's own rows, do reach them.
    private async Task OwnJobAnswersAsync(HttpClient client, MachineJob job)
    {
        var own = MachineIds.Of(job);
        await Red.Store.PutAsync(job.ObjectKey, MachineRoutes.TraceBytes());

        foreach (var route in new[]
        {
            MachineRoutes.Heartbeat, MachineRoutes.UploadUrl, MachineRoutes.Complete, MachineRoutes.Events,
        })
        {
            using var response = await SendAsync(client, route, own, orgHeader: null);
            response.IsSuccessStatusCode.ShouldBeTrue(
                $"{route} on the caller's own job: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Token)}");
        }

        // A wrong manifest hash is refused only after the job and its slot were found, and closes nothing.
        using var finalize = await SendAsync(
            client, MachineRoutes.Finalize, own with { ManifestHash = "sha256:" + new string('0', 64) }, orgHeader: null);
        finalize.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await finalize.Content.ReadAsStringAsync(Token));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string route, MachineIds ids, Guid? orgHeader)
    {
        using var request = MachineRoutes.Request(route, ids);
        if (orgHeader is { } org)
        {
            request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
        }

        return await client.SendAsync(request, Token);
    }

    private static bool Opens(RouteEndpoint endpoint, MachineKind kind) => kind switch
    {
        MachineKind.Agent => endpoint.Metadata.GetMetadata<AgentRouteMetadata>() is not null,
        MachineKind.HostedWorker => endpoint.Metadata.GetMetadata<HostedWorkerRouteMetadata>() is not null,
        MachineKind.HostedJob => endpoint.Metadata.GetMetadata<HostedJobRouteMetadata>() is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such token"),
    };

    // The status and the whole body, apart from the request id and whatever ids the answer echoes.
    private static string Comparable(HttpStatusCode status, string body)
    {
        var node = body.Length == 0 ? null : JsonNode.Parse(body);
        (node?["error"] as JsonObject)?.Remove("request_id");
        return $"{(int)status} {AnyGuid().Replace(node?.ToJsonString() ?? string.Empty, "{id}")}";
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex AnyGuid();
}
