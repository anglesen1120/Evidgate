using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Linking;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.SignUp.SignUpTestWorld;

namespace Identity.IntegrationTests.SignUp;

/// <summary>
/// The account a sign-up makes, using only the session its callback answered with: it can write a test case at
/// once, and it reaches nothing of another self-made workspace.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SignUpFirstAdminTests(DatabaseFixture fixture)
{
    private sealed record Admin(LinkTestHost.LinkSession Session, Guid Org, Guid Project);

    private sealed record TestCase(Guid Item, Guid Case);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NewAdmin_CreatesATestCaseOnTheFirstProjectAtOnce()
    {
        await using var world = await CreateReadyAsync(fixture);
        var admin = await SignUpAdminAsync(world, "person-1");

        var made = await CreateCaseAsync(world, admin);

        var read = await SendAsync(
            world, admin, HttpMethod.Get, $"/v1/projects/{admin.Project}/authoring/manual-cases/{made.Case}");
        read.Status.ShouldBe(HttpStatusCode.OK, read.Body);
        var projects = await SendAsync(world, admin, HttpMethod.Get, $"/v1/orgs/{admin.Org}/projects");
        projects.Status.ShouldBe(HttpStatusCode.OK, projects.Body);
        projects.Body.ShouldContain(admin.Project.ToString());
        var credit = await SendAsync(world, admin, HttpMethod.Get, $"/v1/orgs/{admin.Org}/ai-credit");
        credit.Status.ShouldBe(HttpStatusCode.OK, credit.Body);
        using var figures = JsonDocument.Parse(credit.Body);
        figures.RootElement.GetProperty("balance_micro").GetInt64().ShouldBe(1000, "the free plan's AI credit");
        // What a lone member needs to consent to AI: to be the one active member, and to reach the consent route.
        (await world.ScalarAsync<long>(
            "select count(*) from public.membership where org_id = @org and status = 'active'", ("org", admin.Org)))
            .ShouldBe(1);
        var consent = await SendAsync(
            world,
            admin,
            HttpMethod.Post,
            $"/v1/orgs/{admin.Org}/healing/optin-requests",
            new { provider = "anthropic", scope = new { all = true } });
        // This host states no AI provider, so the handler refuses the destination: authorization already passed.
        consent.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, consent.Body);
        consent.Body.ShouldContain("optin_invalid");
    }

    [Fact]
    public async Task NewAdmin_CannotReadOrWriteAnotherSelfMadeWorkspace()
    {
        await using var world = await CreateReadyAsync(fixture);
        var owner = await SignUpAdminAsync(world, "person-1");
        var theirs = await CreateCaseAsync(world, owner);
        var intruder = await SignUpAdminAsync(world, "person-2");
        // The control: the refused caller's own writes work, so a refusal below is about whose data it is.
        await CreateCaseAsync(world, intruder);
        var before = await ContentAsync(world, owner.Org);
        var org = $"/v1/orgs/{owner.Org}";
        var authoring = $"/v1/projects/{owner.Project}/authoring";
        (HttpMethod Method, string Path, object? Body)[] attempts =
        [
            (HttpMethod.Get, org, null),
            (HttpMethod.Patch, org, new { name = "intruder" }),
            (HttpMethod.Get, org + "/projects", null),
            (HttpMethod.Post, org + "/projects", new { name = "intruder", slug = "intruder" }),
            (HttpMethod.Get, authoring + "/manual-cases", null),
            (HttpMethod.Get, authoring + "/manual-cases/" + theirs.Case, null),
            (HttpMethod.Post, authoring + "/nodes", new { kind = "module", title = "intruder" }),
            (HttpMethod.Post, authoring + "/manual-cases", CaseBody(theirs.Item)),
        ];

        foreach (var (method, path, body) in attempts)
        {
            // Both ways in: the intruder's own organization, and a header that claims the owner's.
            foreach (var header in new[] { intruder.Org, owner.Org })
            {
                var answer = await SendAsync(world, intruder, method, path, body, header);
                (answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound).ShouldBeTrue(
                    $"{method} {path} naming {header}: {(int)answer.Status} {answer.Body}");
            }
        }

        (await ContentAsync(world, owner.Org)).ShouldBe(before);
    }

    private static async Task<Admin> SignUpAdminAsync(SignUpTestWorld world, string subject)
    {
        world.Person(subject, subject + "@example.test");
        using var done = await world.SignUpAsync();
        done.StatusCode.ShouldBe(HttpStatusCode.Found, await done.Content.ReadAsStringAsync(Token));
        var session = LinkTestHost.LinkSession.FromSignIn(done);
        var org = await world.ScalarAsync<Guid>(
            "select s.org_id from public.self_signup s join public.user_identity i on i.user_id = s.user_id "
            + "where i.subject = @subject",
            ("subject", subject));
        var project = await world.ScalarAsync<Guid>("select id from public.project where org_id = @org", ("org", org));

        return new Admin(session, org, project);
    }

    /// <summary>Module, feature, category, checklist item and manual case, each through its public route.</summary>
    private static async Task<TestCase> CreateCaseAsync(SignUpTestWorld world, Admin admin)
    {
        var module = await CreateAsync(world, admin, "nodes", new { kind = "module", title = "module" }, "node_id");
        var feature = await CreateAsync(
            world, admin, "nodes", new { parent_id = module, kind = "feature", title = "feature" }, "node_id");
        var category = await CreateAsync(
            world, admin, "nodes", new { parent_id = feature, kind = "category", title = "category" }, "node_id");
        var item = await CreateAsync(
            world, admin, "checklist-items", new { node_id = category, title = "item", priority = "high" }, "item_id");
        var made = await CreateAsync(world, admin, "manual-cases", CaseBody(item), "case_id");

        return new TestCase(item, made);
    }

    private static object CaseBody(Guid item) => new
    {
        checklist_item_id = item,
        title = "first case",
        steps = new[] { new { no = 1, action = "open", expected = "shown" } },
        priority = "high",
    };

    private static async Task<Guid> CreateAsync(
        SignUpTestWorld world, Admin admin, string collection, object body, string idMember)
    {
        var answer = await SendAsync(
            world, admin, HttpMethod.Post, $"/v1/projects/{admin.Project}/authoring/{collection}", body);
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.Body);
        using var json = JsonDocument.Parse(answer.Body);

        return json.RootElement.GetProperty(idMember).GetGuid();
    }

    /// <summary>One request as a browser holding that session sends it.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(
        SignUpTestWorld world,
        Admin caller,
        HttpMethod method,
        string path,
        object? body = null,
        Guid? orgHeader = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(
            "Cookie", string.Join("; ", caller.Session.Cookies().Select(cookie => cookie.Name + "=" + cookie.Value)));
        request.Headers.Add(LinkTestHost.RequestTokenHeaderName, caller.Session.RequestToken);
        request.Headers.Add("X-Evidgate-Org", (orgHeader ?? caller.Org).ToString());
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        }

        if (method == HttpMethod.Patch)
        {
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await world.Client.SendAsync(request, Token);

        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>What an intruder's write would change in that organization.</summary>
    private static Task<string> ContentAsync(SignUpTestWorld world, Guid org) =>
        world.ScalarAsync<string>(
            """
            select concat_ws(',',
              (select name from public.organization where id = @org),
              (select count(*) from public.project where org_id = @org),
              (select count(*) from public.feature_node where org_id = @org),
              (select count(*) from public.manual_test_case where org_id = @org))
            """,
            ("org", org));
}
