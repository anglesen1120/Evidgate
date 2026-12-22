using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Reports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.ReportTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Read-only report share links through the real host and PostgreSQL: no link by default, one-time issue, anonymous
/// read with its headers, revocation, expiry, permission split, identical 404/429 answers, audit and secret absence,
/// and the DB guard on immutable columns.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReportShareTests(PostgresTenancyFixture fixture)
{
    private const string ShareHeader = "X-Evidgate-Share-Token";

    [Fact]
    public async Task Share_NoLinkByDefault_ThenIssueReadRevoke_ThenNotFound()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);

        var empty = await world.Client.SendAsync(HttpMethod.Get, SharePath(world.Project, seed.Report), Caller(world));
        empty.Status.ShouldBe(HttpStatusCode.OK, empty.ErrorMessage);
        empty.Body.GetProperty("items").GetArrayLength().ShouldBe(0);

        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        issued.Headers.GetValues("Cache-Control").ShouldContain("no-store");
        var shareId = issued.Id("share_id");
        var token = issued.Text("token");
        token.ShouldNotBeNull();
        token!.ShouldStartWith("evg_share_");
        token.Length.ShouldBe(66);

        var read = await ReadSharedAsync(world.Client, token);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Headers.GetValues("Cache-Control").ShouldContain("no-store");
        read.Headers.GetValues("X-Robots-Tag").ShouldContain("noindex");
        read.Headers.GetValues("Referrer-Policy").ShouldContain("no-referrer");
        read.Headers.Contains("Set-Cookie").ShouldBeFalse();
        read.Text("scope_kind").ShouldBe("feature_nodes");
        read.Text("language").ShouldBe("vi");
        read.Body.GetProperty("schema_version").GetInt32().ShouldBe(1);
        read.Body.GetProperty("sections").EnumerateArray().Select(s => s.GetString()).ShouldBe([TestReportSectionBuilder.Id]);
        var raw = read.Body.GetRawText();
        raw.ShouldNotContain("selected_ids");
        raw.ShouldNotContain(world.Org.ToString("D"));
        raw.ShouldNotContain(world.Project.ToString("D"));
        raw.ShouldNotContain(seed.Report.ToString("D"));
        raw.ShouldNotContain("job_id");

        var revoke = await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", Caller(world));
        revoke.Status.ShouldBe(HttpStatusCode.NoContent);

        var afterRevoke = await ReadSharedAsync(world.Client, token);
        afterRevoke.Status.ShouldBe(HttpStatusCode.NotFound);
        afterRevoke.ErrorCode.ShouldBe("not_found");

        var repeat = await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", Caller(world));
        repeat.Status.ShouldBe(HttpStatusCode.NoContent);

        var listed = await world.Client.SendAsync(HttpMethod.Get, SharePath(world.Project, seed.Report), Caller(world));
        listed.Status.ShouldBe(HttpStatusCode.OK, listed.ErrorMessage);
        var row = listed.Body.GetProperty("items")[0];
        row.GetProperty("share_id").GetGuid().ShouldBe(shareId);
        row.GetProperty("status").GetString().ShouldBe("revoked");
        row.GetProperty("revoked_at").ValueKind.ShouldBe(JsonValueKind.String);
        row.TryGetProperty("token", out _).ShouldBeFalse();
        row.TryGetProperty("prefix", out _).ShouldBeFalse();

        (await Scalar<long>(world, $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.report.share.create'"))
            .ShouldBe(1);
        (await Scalar<long>(world, $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.report.share.revoke'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Share_ExpiredAndExactlyAtExpiry_AreNotFound()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = token[(token.LastIndexOf('_') + 1)..];
        var hmacHex = await Scalar<string>(
            world,
            $"select encode(token_hmac, 'hex') from public.test_report_share where org_id = '{world.Org:D}' and project_id = '{world.Project:D}'");
        var pepperVersion = await Scalar<int>(
            world,
            $"select pepper_version from public.test_report_share where org_id = '{world.Org:D}' and project_id = '{world.Project:D}'");

        // The guard refuses changing expires_at on a row, so an expired link is seeded as a new row holding the same
        // secret's hash under a fresh prefix; the HMAC covers the secret only, so the token still matches.
        foreach (var (prefix, expiresSql) in new[]
                 {
                     ("ExpiredPfx01", "now() - interval '1 day'"),
                     ("ExactlyPfx02", "now()"),
                 })
        {
            await fixture.ExecuteAsync(world.Database, $"""
                insert into public.test_report_share
                    (id, org_id, project_id, report_id, prefix, token_hmac, pepper_version, expires_at, created_at)
                values
                    (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{seed.Report:D}', '{prefix}',
                     decode('{hmacHex}', 'hex'), {pepperVersion}, {expiresSql}, now() - interval '10 days');
                """);

            var answer = await ReadSharedAsync(world.Client, $"evg_share_{prefix}_{secret}");
            answer.Status.ShouldBe(HttpStatusCode.NotFound);
            answer.ErrorCode.ShouldBe("not_found");
        }
    }

    [Fact]
    public async Task Share_IssueAndRevoke_NeedProjectWrite_NotAuthoringWrite()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var targets = await RequirementLinkTestData.SeedAsync(world);
        var node = await Scalar<Guid>(world, $"select feature_node_id from public.checklist_item where id = '{targets.Item:D}'");

        // Positive control: the qa_engineer member holds authoring:write and can create a report.
        var qaUser = await AddMemberAsync(fixture, world.Database, world.Org, "qa_engineer");
        var qa = TenancyApiFactory.Resolved(user: qaUser, orgHeader: world.Org);
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            ReportPath(world.Project),
            qa,
            new { scope_kind = "feature_nodes", selected_ids = new[] { node }, sections = new[] { TestReportSectionBuilder.Id }, language = "vi" },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);

        var deniedIssue = await IssueAsync(world, seed.Report, caller: qa);
        deniedIssue.Status.ShouldBe(HttpStatusCode.Forbidden);

        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var shareId = issued.Id("share_id");

        var deniedRevoke = await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", qa);
        deniedRevoke.Status.ShouldBe(HttpStatusCode.Forbidden);

        // Positive control: the founder (tenant_admin) revokes the same link.
        var allowed = await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", Caller(world));
        allowed.Status.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Share_ForeignProjectAndUnknownReport_AreAnsweredLikeAMissingOne()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var foreign = await SeedReportAsync(world, world.OtherProject);

        var missing = await IssueAsync(world, Guid.CreateVersion7());
        var foreignReport = await IssueAsync(world, foreign.Report);
        var foreignProject = await world.Client.SendAsync(
            HttpMethod.Post,
            SharePath(world.OtherProject, seed.Report),
            Caller(world),
            new { });

        foreach (var answer in new[] { foreignReport, foreignProject })
        {
            answer.Status.ShouldBe(missing.Status);
            answer.Body.GetRawText().ShouldBe(missing.Body.GetRawText());
        }

        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var shareId = issued.Id("share_id");

        var foreignRevoke = await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.OtherProject, seed.Report) + $"/{shareId:D}", Caller(world));
        foreignRevoke.Status.ShouldBe(HttpStatusCode.NotFound);
        var foreignList = await world.Client.SendAsync(HttpMethod.Get, SharePath(world.OtherProject, seed.Report), Caller(world));
        foreignList.Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Share_BadTokens_GiveIdenticalNotFound_WithShareHeadersOnEveryAnswer()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var shareId = issued.Id("share_id");
        var revokedToken = (await IssueAsync(world, seed.Report)).Text("token")!;
        var revokedId = await Scalar<Guid>(
            world,
            $"select id from public.test_report_share where org_id = '{world.Org:D}' and revoked_at is null and id <> '{shareId:D}'");
        (await world.Client.SendAsync(HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{revokedId:D}", Caller(world)))
            .Status.ShouldBe(HttpStatusCode.NoContent);

        var control = await ReadSharedAsync(world.Client, token);
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);

        var bad = new List<ApiAnswer>
        {
            await ReadSharedAsync(world.Client, null),
            await ReadSharedAsync(world.Client, "not-a-token"),
            await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43)),
            await ReadSharedAsync(world.Client, revokedToken),
        };

        foreach (var answer in bad)
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound);
            answer.Body.GetRawText().ShouldBe(bad[0].Body.GetRawText());
            answer.Headers.GetValues("Cache-Control").ShouldContain("no-store");
            answer.Headers.GetValues("X-Robots-Tag").ShouldContain("noindex");
            answer.Headers.GetValues("Referrer-Policy").ShouldContain("no-referrer");
            answer.Headers.Contains("Set-Cookie").ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Share_TokenReadsOnlyItsReport_AndIsRefusedAsBearerAndFromPrivateRoutes()
    {
        await using var world = await StartWorldAsync(fixture);
        var first = await SeedReportAsync(world);
        var second = await SeedReportAsync(world);
        var issued = await IssueAsync(world, first.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;

        var own = await ReadSharedAsync(world.Client, token);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        own.Body.GetProperty("payload").GetProperty("sections")[0].GetProperty("data")
            .GetProperty("nodes").EnumerateArray().Select(n => n.GetGuid()).ShouldContain(first.Node);
        own.Body.GetProperty("payload").GetProperty("sections")[0].GetProperty("data")
            .GetProperty("nodes").EnumerateArray().Select(n => n.GetGuid()).ShouldNotContain(second.Node);

        // A share token is not a bearer credential on the private report routes.
        var asBearer = await world.Client.SendAsync(
            HttpMethod.Get, ReportPath(world.Project, $"/{first.Report:D}"), headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token));
        asBearer.Status.ShouldBe(HttpStatusCode.Unauthorized);

        // A session cookie changes nothing on the public route, and no Set-Cookie comes back.
        var withSession = await ReadSharedAsync(world.Client, token, headers => headers.TryAddWithoutValidation("Cookie", "evg_session=fake"));
        withSession.Status.ShouldBe(own.Status);
        withSession.Body.GetRawText().ShouldBe(own.Body.GetRawText());
        withSession.Headers.Contains("Set-Cookie").ShouldBeFalse();

        // A cookie with a bad token is still the same 404.
        var badWithSession = await ReadSharedAsync(world.Client, "bogus", headers => headers.TryAddWithoutValidation("Cookie", "evg_session=fake"));
        badWithSession.Status.ShouldBe(HttpStatusCode.NotFound);
        badWithSession.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task Share_SecretIsAbsentFromTableRow_AuditAndErrorBodies()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var secret = token[(token.LastIndexOf('_') + 1)..];

        var row = await Scalar<string>(
            world,
            $"select row_to_json(s)::text from public.test_report_share s where org_id = '{world.Org:D}'");
        var audit = await Scalar<string>(
            world,
            $"""
            select json_agg(json_build_object('action', action, 'object', object_id, 'metadata', metadata))::text
              from public.audit_log where org_id = '{world.Org:D}' and action like 'authoring.report.share.%'
            """);
        row.ShouldNotContain(token);
        row.ShouldNotContain(secret);
        audit.ShouldNotContain(token);
        audit.ShouldNotContain(secret);

        var wrong = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        var refused = await ReadSharedAsync(world.Client, wrong);
        refused.Status.ShouldBe(HttpStatusCode.NotFound);
        refused.Body.GetRawText().ShouldNotContain(token);
        refused.Body.GetRawText().ShouldNotContain(secret);
    }

    [Fact]
    public async Task Share_DatabaseRefuses_ImmutableColumnChanges_AndSecondRevokeWrite()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var shareId = issued.Id("share_id");
        var where = $"where id = '{shareId:D}'";

        await Should.ThrowAsync<Exception>(() => fixture.ExecuteAsync(
            world.Database, $"update public.test_report_share set expires_at = expires_at + interval '1 day' {where}"));
        await Should.ThrowAsync<Exception>(() => fixture.ExecuteAsync(
            world.Database, $"update public.test_report_share set report_id = '{Guid.CreateVersion7():D}' {where}"));
        await Should.ThrowAsync<Exception>(() => fixture.ExecuteAsync(
            world.Database, $"update public.test_report_share set token_hmac = decode('{new string('0', 64)}', 'hex') {where}"));

        var revoke = await world.Client.SendAsync(HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", Caller(world));
        revoke.Status.ShouldBe(HttpStatusCode.NoContent);

        await Should.ThrowAsync<Exception>(() => fixture.ExecuteAsync(
            world.Database, $"update public.test_report_share set revoked_at = now() + interval '1 minute' {where}"));
        await Should.ThrowAsync<Exception>(() => fixture.ExecuteAsync(
            world.Database, $"update public.test_report_share set revoked_at = null {where}"));
    }

    [Fact]
    public async Task Share_OverBudget_AllTokensGetTheSame429_KeyedByClientAddressNotToken()
    {
        var configuration = new Dictionary<string, string?>(TenancyApiFactory.Keys.Configuration, StringComparer.Ordinal)
        {
            ["EVIDGATE:Identity:RateLimits:ReportShareLimit"] = "2",
            ["EVIDGATE:Identity:RateLimits:ReportShareWindowSeconds"] = "60",
        };
        await using var world = await StartWorldAsync(fixture, configuration);
        var seed = await SeedReportAsync(world);

        var active = await IssueAsync(world, seed.Report);
        active.Status.ShouldBe(HttpStatusCode.Created, active.ErrorMessage);
        var activeToken = active.Text("token")!;
        var revoked = await IssueAsync(world, seed.Report);
        revoked.Status.ShouldBe(HttpStatusCode.Created, revoked.ErrorMessage);
        var revokedToken = revoked.Text("token")!;
        var revokedId = revoked.Id("share_id");
        (await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{revokedId:D}", Caller(world)))
            .Status.ShouldBe(HttpStatusCode.NoContent);

        // Two units of the budget: one good token and one unknown token both spend from the same address bucket.
        var first = await ReadSharedAsync(world.Client, activeToken);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var second = await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43));
        second.Status.ShouldBe(HttpStatusCode.NotFound);

        var limited = new List<ApiAnswer>
        {
            await ReadSharedAsync(world.Client, activeToken),
            await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43)),
            await ReadSharedAsync(world.Client, revokedToken),
            await ReadSharedAsync(world.Client, "not-a-token"),
        };

        foreach (var answer in limited)
        {
            answer.Status.ShouldBe(HttpStatusCode.TooManyRequests);
            answer.ErrorCode.ShouldBe("rate_limited");
            answer.Body.GetRawText().ShouldBe(limited[0].Body.GetRawText());
            answer.Headers.GetValues("Cache-Control").ShouldContain("no-store");
            answer.Headers.GetValues("X-Robots-Tag").ShouldContain("noindex");
            answer.Headers.GetValues("Referrer-Policy").ShouldContain("no-referrer");
            answer.Headers.Contains("Set-Cookie").ShouldBeFalse();
            answer.Headers.RetryAfter.ShouldNotBeNull();
        }
    }

    private sealed record Seed(Guid Node, Guid Report);

    private static async Task<RequirementTestWorld> StartWorldAsync(
        PostgresTenancyFixture fixture,
        IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database),
            configuration: configuration ?? TenancyApiFactory.Keys.Configuration,
            services: services =>
            {
                services.RemoveAll<IReportSectionBuilder>();
                services.AddSingleton<IReportSectionBuilder, TestReportSectionBuilder>();
                services.AddScoped<TestReportBuildJob>();
            });
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await CreateProjectAsync(client, user, org, "checkout");
        var other = await CreateProjectAsync(client, user, org, "billing");

        return new RequirementTestWorld(api, client, fixture, database, user, org, project, other);
    }

    private static string SharePath(Guid project, Guid report) => ReportPath(project, $"/{report:D}/shares");

    private static Task<ApiAnswer> IssueAsync(
        RequirementTestWorld world,
        Guid report,
        object? body = null,
        Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(HttpMethod.Post, SharePath(world.Project, report), caller ?? Caller(world), body ?? new { });

    private static Task<ApiAnswer> ReadSharedAsync(
        HttpClient client,
        string? token,
        Action<HttpRequestHeaders>? extra = null) =>
        client.SendAsync(HttpMethod.Get, "/v1/shared-report", headers =>
        {
            headers.TryAddWithoutValidation("X-Request-Id", "share-test-fixed");
            if (token is not null)
            {
                headers.TryAddWithoutValidation(ShareHeader, token);
            }

            extra?.Invoke(headers);
        });

    private async Task<Seed> SeedReportAsync(RequirementTestWorld world, Guid? project = null)
    {
        var targets = await RequirementLinkTestData.SeedAsync(world, project);
        var node = await Scalar<Guid>(
            world,
            $"select feature_node_id from public.checklist_item where id = '{targets.Item:D}'");
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            ReportPath(project ?? world.Project),
            Caller(world),
            new { scope_kind = "feature_nodes", selected_ids = new[] { node }, sections = new[] { TestReportSectionBuilder.Id }, language = "vi" },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var job = created.Id("job_id");
        await RunJobAsync(world, await QueuedPayloadAsync(world, job, project));
        var report = await Scalar<Guid>(world, $"select id from public.test_report where job_id = '{job:D}'");

        return new Seed(node, report);
    }

    private Task<T> Scalar<T>(RequirementTestWorld world, string sql) => fixture.ScalarAsync<T>(world.Database, sql);
}
