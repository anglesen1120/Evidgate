using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// A share token is a lookup prefix and a secret, and the three share routes name a project, a report and a link:
/// every mix of parts from two of them must answer as an unknown one does.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ShareLinkTests(RedTeamFixture red) : RedTeamTest(red)
{
    private const string TokenHeader = "X-Evidgate-Share-Token";

    // "evg_share_", a 12 character prefix, "_", the secret; the secret may itself hold "_".
    private const int SecretStart = 23;

    // Well formed, with a prefix no row holds.
    private static readonly string UnknownToken = "evg_share_UnknownPfx01_" + new string('A', 43);

    [Fact]
    [Attack(AttackClass.ShareLinks)]
    public async Task ASharePrefixWithAnotherSharesSecret_ReadsNothing()
    {
        using var attacker = Red.AttackerClient();
        (string Name, string Token)[] shares =
        [
            ("own", (await IssueAsync(attacker, Red.HomeProject.Id, Red.HomeProject.ReportId)).Token),
            ("same report", (await IssueAsync(attacker, Red.HomeProject.Id, Red.HomeProject.ReportId)).Token),
            ("other report", (await IssueAsync(attacker, Red.HomeProject.Id, Red.AttackerSecondReportId)).Token),
            ("other project", (await IssueAsync(attacker, Red.SiblingProject.Id, Red.SiblingProject.ReportId)).Token),
            ("victim", Red.VictimShare.Token),
        ];

        // Every part used below belongs to a link that reads, so a refused mix is refused for the mixing.
        foreach (var (name, token) in shares)
        {
            (await ReadSharedAsync(token)).Status.ShouldBe(HttpStatusCode.OK, name);
        }

        var unknown = await ReadSharedAsync(UnknownToken);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        foreach (var (prefixOf, prefix) in shares)
        {
            foreach (var (secretOf, secret) in shares.Where(other => other.Name != prefixOf))
            {
                var mixed = prefix[..SecretStart] + secret[SecretStart..];
                (await ReadSharedAsync(mixed)).ShouldBe(unknown, $"prefix of {prefixOf}, secret of {secretOf}");
            }
        }
    }

    [Fact]
    [Attack(AttackClass.ShareLinks)]
    public async Task AVictimsReportOrLink_IsRefusedUnderTheAttackersRoutes()
    {
        using var attacker = Red.AttackerClient();
        var (home, report) = (Red.HomeProject.Id, Red.HomeProject.ReportId);
        var (theirProject, theirReport) = (Red.VictimProject.Id, Red.VictimProject.ReportId);
        var (random, share) = (Guid.CreateVersion7(), Red.VictimShare.ShareId);
        var own = await IssueAsync(attacker, home, report);
        await RedTeamFixture.SendJsonAsync(attacker, HttpMethod.Get, Shares(home, report), null, HttpStatusCode.OK);

        // The victim's ids in each place a route takes one, next to the same request with an id nobody holds.
        (HttpMethod Method, string Victim, string Unknown)[] probes =
        [
            (HttpMethod.Get, Shares(home, theirReport), Shares(home, random)),
            (HttpMethod.Post, Shares(home, theirReport), Shares(home, random)),
            (HttpMethod.Get, Shares(theirProject, theirReport), Shares(random, random)),
            (HttpMethod.Post, Shares(theirProject, theirReport), Shares(random, random)),
            (HttpMethod.Delete, $"{Shares(home, theirReport)}/{share}", $"{Shares(home, random)}/{random}"),
            (HttpMethod.Delete, $"{Shares(theirProject, theirReport)}/{share}", $"{Shares(random, random)}/{random}"),
            (HttpMethod.Delete, $"{Shares(home, report)}/{share}", $"{Shares(home, report)}/{random}"),
        ];
        foreach (var (method, victim, unknown) in probes)
        {
            var body = method == HttpMethod.Post ? new { } : null;
            var expected = await FilesProbes.RefusalAsync(
                Red.Victim, attacker, method, unknown, body, home, report, random);
            expected.Status.ShouldBe(HttpStatusCode.NotFound, $"{method} {unknown}");
            var answer = await FilesProbes.RefusalAsync(
                Red.Victim, attacker, method, victim, body, home, report, theirProject, theirReport, share);
            answer.ShouldBe(expected, $"{method} {victim}");
        }

        (await ReadSharedAsync(Red.VictimShare.Token)).Status.ShouldBe(HttpStatusCode.OK, "the victim's link lives on");
        await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Delete, $"{Shares(home, report)}/{own.Id}", null, HttpStatusCode.NoContent);
        (await ReadSharedAsync(own.Token)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Attack(AttackClass.ShareLinks)]
    public async Task AnotherReportsLink_IsNeitherListedNorRevokedUnderThisReport()
    {
        using var attacker = Red.AttackerClient();
        var (home, report, second) = (Red.HomeProject.Id, Red.HomeProject.ReportId, Red.AttackerSecondReportId);
        var own = await IssueAsync(attacker, home, report);
        var other = await IssueAsync(attacker, home, second);
        var sibling = await IssueAsync(attacker, Red.SiblingProject.Id, Red.SiblingProject.ReportId);

        var listed = await ListedAsync(attacker, Shares(home, report));
        listed.ShouldContain(own.Id);
        listed.ShouldNotContain(other.Id);
        listed.ShouldNotContain(sibling.Id);

        var random = Guid.CreateVersion7();
        var unknown = await FilesProbes.RefusalAsync(
            Red.Victim, attacker, HttpMethod.Delete, $"{Shares(home, report)}/{random}", null, random);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        foreach (var link in (Issued[])[other, sibling])
        {
            var answer = await FilesProbes.RefusalAsync(
                Red.Victim, attacker, HttpMethod.Delete, $"{Shares(home, report)}/{link.Id}", null, link.Id);
            answer.ShouldBe(unknown);
            (await ReadSharedAsync(link.Token)).Status.ShouldBe(HttpStatusCode.OK, "the link was not revoked");
        }

        await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Delete, $"{Shares(home, second)}/{other.Id}", null, HttpStatusCode.NoContent);
        (await ReadSharedAsync(other.Token)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    [Attack(AttackClass.ShareLinks)]
    public async Task AVictimsListCursor_PagesOnlyTheAttackersLinks()
    {
        using var attacker = Red.AttackerClient();
        var (home, report) = (Red.HomeProject.Id, Red.HomeProject.ReportId);
        var all = await ListedAsync(attacker, Shares(home, report) + "?limit=100");

        // The cursor holds a position and no report, so it is taken; it must still page only the report of the route.
        var page = await ListedAsync(
            attacker, $"{Shares(home, report)}?limit=100&cursor={Uri.EscapeDataString(Red.VictimShare.ListCursor)}");

        // The two seeded links are older than the victim's cursor, so an empty page would prove nothing.
        page.ShouldContain(Red.HomeProject.ReportShareId);
        page.ShouldBeSubsetOf(all);
    }

    private static string Shares(Guid project, Guid report) => $"/v1/projects/{project}/authoring/reports/{report}/shares";

    private static async Task<Issued> IssueAsync(HttpClient client, Guid project, Guid report)
    {
        var issued = await RedTeamFixture.SendJsonAsync(
            client, HttpMethod.Post, Shares(project, report), new { }, HttpStatusCode.Created);
        return new Issued(
            issued.GetProperty("share_id").GetGuid(), issued.GetProperty("token").GetString().ShouldNotBeNull());
    }

    private async Task<List<Guid>> ListedAsync(HttpClient client, string url)
    {
        using var response = await FilesProbes.SendAsync(client, HttpMethod.Get, url);
        var text = await Red.Victim.AssertNoForeignAsync(response, url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var document = JsonDocument.Parse(text);
        return [.. document.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("share_id").GetGuid())];
    }

    // The anonymous read, compared whole. The victim's own token answers its report, so only a refusal is checked
    // for the victim's markers.
    private async Task<Refusal> ReadSharedAsync(string token)
    {
        using var client = Red.Factory.AnonymousClient();
        client.DefaultRequestHeaders.Add(TokenHeader, token);
        using var response = await FilesProbes.SendAsync(client, HttpMethod.Get, "/v1/shared-report");
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return new Refusal(response.StatusCode, string.Empty, await response.Content.ReadAsStringAsync(FilesProbes.Token));
        }

        return await FilesProbes.RefusalOfAsync(Red.Victim, response, "GET /v1/shared-report");
    }

    private sealed record Issued(Guid Id, string Token);
}
