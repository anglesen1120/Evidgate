using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Isolation.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The victim's real id and an id that never existed must be indistinguishable: same status, same whole body apart
/// from the request id, and nothing of the victim in either.
/// </summary>
[Collection(RedTeamBackgroundSuite.Name)]
public sealed partial class ErrorsAnswerTests(RedTeamBackgroundFixture red) : RedTeamTest(red)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Attack(AttackClass.ErrorAnswers)]
    [Trait("Category", "Docker")]
    public async Task EveryServedPathParameter_HasASlot_AndEverySlotARoute()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (var route in PathRoutes())
        {
            foreach (var (_, key) in Parameters(route.Template))
            {
                if (key is null)
                {
                    unknown.Add(route.ToString());
                }
                else
                {
                    used.Add(key);
                }
            }
        }

        unknown.ShouldBeEmpty("a route names a parameter no slot covers");
        ErrorsSlots.All.Keys.Except(used).ShouldBeEmpty("a slot no served route uses");
        await AssertOwnReadAsync();
    }

    [Fact]
    [Attack(AttackClass.ErrorAnswers)]
    [Trait("Category", "Docker")]
    public async Task EveryReadRoute_AnswersTheVictimsIdAsAnUnknownId()
    {
        var own = new Side(Red.Attacker, Red.HomeProject, Red.AttackerFiles.Report.Id, Rows: null);
        var succeeded = 0;
        var routes = PathRoutes().Where(IsRead).ToArray();
        foreach (var route in routes)
        {
            if (Url(route.Template, own, _ => true) is { } url)
            {
                using var response = await SendAsync(HttpMethod.Get, url, body: null);
                succeeded += response.IsSuccessStatusCode ? 1 : 0;
            }
        }

        // The control: the same URL builder reaches the attacker's own rows on many routes.
        succeeded.ShouldBeGreaterThan(30, "too few own reads succeeded, so the probed ids prove little");

        var (violations, notFound) = await ProbeAsync(routes);
        violations.ShouldBeEmpty();
        notFound.ShouldBeGreaterThan(30);
    }

    [Fact]
    [Attack(AttackClass.ErrorAnswers)]
    [Trait("Category", "Docker")]
    public async Task EveryWriteRoute_AnswersTheVictimsIdAsAnUnknownId()
    {
        await AssertOwnReadAsync();

        var (violations, notFound) = await ProbeAsync([.. PathRoutes().Where(route => !IsRead(route))]);

        violations.ShouldBeEmpty();
        notFound.ShouldBeGreaterThan(20, "too few writes reached the row lookup");
    }

    [Fact]
    [Attack(AttackClass.ErrorAnswers)]
    [Trait("Category", "Docker")]
    public async Task ForeignIdInABody_IsAnsweredAsAnUnknownId()
    {
        await AssertOwnReadAsync();
        var home = Red.HomeProject;
        (string Url, string Member, Guid Victim)[] probes =
        [
            ($"/v1/orgs/{Red.Attacker.Id:D}/memberships/{Red.Attacker.ExtraGrant.MembershipId:D}/roles",
                "role_id", Red.VictimRouteIds["role"]),
            ($"/v1/releases/{home.ReleaseId:D}/runs", "run_id", Red.VictimProject.RunIds[0]),
            ($"/v1/projects/{home.Id:D}/policy-activation", "policy_revision_id", Red.VictimProject.PolicyRevisionId),
        ];

        var violations = new List<string>();
        foreach (var (url, member, victim) in probes)
        {
            var random = Guid.CreateVersion7();
            var foreign = await AnswerAsync(HttpMethod.Post, url, Body(member, victim), [victim.ToString("D")]);
            var unknown = await AnswerAsync(HttpMethod.Post, url, Body(member, random), [random.ToString("D")]);
            if (foreign != unknown || foreign.Status is >= 200 and < 300 or >= 500)
            {
                violations.Add($"POST {url} {member}: victim {foreign.Status} {foreign.Body}; unknown {unknown.Status} {unknown.Body}");
            }
        }

        violations.ShouldBeEmpty();

        static string Body(string member, Guid id) => $"{{\"{member}\":\"{id:D}\"}}";
    }

    private static bool IsRead(ApiRoute route) =>
        route.Method is "GET" || route.Method == ServedRouteInventory.AnyMethod;

    private ApiRoute[] PathRoutes() =>
        [.. ServedRouteInventory.From(Red.Factory.Services).Where(route => route.Template.Contains('{', StringComparison.Ordinal))];

    /// <summary>Each parameter of a template with its slot key, or a null key when no slot covers it.</summary>
    private static IEnumerable<(string Segment, string? Key)> Parameters(string template)
    {
        var literals = new List<string>();
        foreach (var segment in template.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!segment.StartsWith('{'))
            {
                literals.Add(segment);
                continue;
            }

            var shortKey = literals.Count > 0 ? $"{literals[^1]}/{segment}" : segment;
            var longKey = literals.Count > 1 ? $"{literals[^2]}/{shortKey}" : shortKey;
            yield return (segment, ErrorsSlots.All.ContainsKey(longKey) ? longKey
                : ErrorsSlots.All.ContainsKey(shortKey) ? shortKey : null);
        }
    }

    /// <summary>
    /// The path with each id slot taken from <paramref name="side"/> where <paramref name="fromSide"/> says so, else
    /// from the attacker; null when a needed id is missing.
    /// </summary>
    private static string? Url(string template, Side side, Func<int, bool> fromSide, Side? otherwise = null)
    {
        var url = template;
        var position = 0;
        foreach (var (segment, key) in Parameters(template))
        {
            var slot = ErrorsSlots.All[key!];
            var source = !slot.IsId || fromSide(position++) ? side : otherwise ?? side;
            if (slot.Value(source) is not { } value)
            {
                return null;
            }

            var at = url.IndexOf(segment, StringComparison.Ordinal);
            url = string.Concat(url.AsSpan(0, at), value, url.AsSpan(at + segment.Length));
        }

        return url;
    }

    private async Task<(List<string> Violations, int NotFound)> ProbeAsync(IReadOnlyList<ApiRoute> routes)
    {
        var victim = new Side(Red.VictimOrg, Red.VictimProject, Red.VictimFiles.Report.Id, Red.VictimRouteIds);
        var own = new Side(Red.Attacker, Red.HomeProject, Red.AttackerFiles.Report.Id, Rows: null);
        var violations = new List<string>();
        var notFound = 0;
        foreach (var route in routes)
        {
            var ids = Parameters(route.Template).Count(parameter => ErrorsSlots.All[parameter.Key!].IsId);
            var method = IsRead(route) ? HttpMethod.Get : new HttpMethod(route.Method);

            // Every id the victim's; then, under the attacker's own leading id, only the object ids the victim's.
            foreach (var first in ids > 1 ? new[] { 0, 1 } : ids == 1 ? [0] : Array.Empty<int>())
            {
                if (Url(route.Template, victim, position => position >= first, own) is not { } foreign)
                {
                    continue;
                }

                var sent = Uuid().Matches(foreign).Select(match => match.Value).ToArray();
                var unknownUrl = foreign;
                var random = new List<string>();
                foreach (var id in sent.Where((_, position) => position >= first))
                {
                    random.Add(Guid.CreateVersion7().ToString("D", CultureInfo.InvariantCulture));
                    unknownUrl = unknownUrl.Replace(id, random[^1], StringComparison.Ordinal);
                }

                var real = await AnswerAsync(method, foreign, "{}", sent);
                var control = await AnswerAsync(method, unknownUrl, "{}", [.. sent, .. random]);
                notFound += real.Status == (int)HttpStatusCode.NotFound ? 1 : 0;
                // A server error for both ids would match without the route ever reaching its ownership check.
                if (real != control || real.Status >= (int)HttpStatusCode.InternalServerError)
                {
                    violations.Add($"{method} {foreign}: {real.Status} {real.Body}; unknown id: {control.Status} {control.Body}");
                }
            }
        }

        return (violations, notFound);
    }

    /// <summary>The status and the whole body, with the caller's own echoed ids and the request id blanked.</summary>
    private async Task<(int Status, string Body)> AnswerAsync(
        HttpMethod method, string url, string body, IReadOnlyList<string> sent)
    {
        using var response = await SendAsync(method, url, method == HttpMethod.Get ? null : body);
        var text = await response.Content.ReadAsStringAsync(Token);
        var headers = string.Join('\n', response.Headers.Concat(response.Content.Headers)
            .Select(header => $"{header.Key}: {string.Join(',', header.Value)}"));
        Red.Victim.AssertNoForeign(headers + "\n" + text, $"{method} {url}", [.. sent.Select(Guid.Parse)]);

        foreach (var id in sent)
        {
            text = text.Replace(id, "{id}", StringComparison.OrdinalIgnoreCase);
        }

        return ((int)response.StatusCode, RequestId().Replace(text, "\"request_id\":\"\""));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? body)
    {
        using var client = Red.AttackerClient();
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Token);
    }

    private async Task AssertOwnReadAsync()
    {
        using var response = await SendAsync(HttpMethod.Get, $"/v1/projects/{Red.HomeProject.Id:D}/runs", body: null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Token)).ShouldContain(Red.HomeProject.RunIds[0].ToString("D"));
    }

    [GeneratedRegex("\"request_id\"\\s*:\\s*\"[^\"]*\"", RegexOptions.None, matchTimeoutMilliseconds: 5000)]
    private static partial Regex RequestId();

    [GeneratedRegex(
        "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 5000)]
    private static partial Regex Uuid();
}
