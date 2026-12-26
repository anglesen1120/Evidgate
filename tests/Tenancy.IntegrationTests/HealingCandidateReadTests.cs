using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The candidate reads over the real host, the real tenant resolution and a real PostgreSQL: the wire shape, the keyset
/// pages and state filter, and the refusals. Rows are seeded, so these tests do not depend on a writer.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class HealingCandidateReadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static readonly string[] TriagePermission = ["healing:triage"];

    private static readonly string[] CandidateMembers =
    [
        "base_content_hash", "base_script_revision", "candidate_hash", "confidence", "context_hash", "created_at",
        "expires_at", "id", "incident_id", "new_locator", "old_locator", "patch_artifact_id", "project_id",
        "retrieval_refs", "rule_version", "state", "step_no", "strategy", "uniqueness", "version",
    ];

    private static readonly DateTimeOffset Base = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task get_candidate_shape()
    {
        await using var world = await StartAsync();
        var seeded = await SeedAsync(world, Base);
        var id = seeded.Candidates[0];

        var detail = await world.Client.SendAsync(HttpMethod.Get, $"/v1/healing/candidates/{id:D}", world.AsTriage);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        var list = await world.Client.SendAsync(HttpMethod.Get, world.ListPath, world.AsTriage);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        var item = list.Body.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();

        foreach (var body in new[] { detail.Body, item })
        {
            // The exact member set: neither the page outline nor the script text may ever appear.
            body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                .ShouldBe(CandidateMembers);
            body.GetProperty("id").GetGuid().ShouldBe(id);
            body.GetProperty("project_id").GetGuid().ShouldBe(world.Project);
            body.GetProperty("incident_id").GetGuid().ShouldBe(seeded.Incident);
            body.GetProperty("state").GetString().ShouldBe("proposed");
            body.GetProperty("strategy").GetString().ShouldBe("role");
            body.GetProperty("base_script_revision").GetGuid().ShouldBe(seeded.Revision);
            body.GetProperty("patch_artifact_id").GetGuid().ShouldBe(seeded.Artifact);
            body.GetProperty("context_hash").GetString().ShouldBe(ContextHash);
            body.GetProperty("rule_version").GetString().ShouldBe("locator-rules-v1");
            body.GetProperty("step_no").GetInt32().ShouldBe(3);
            body.GetProperty("uniqueness").GetString().ShouldBe("proven");
            body.GetProperty("confidence").GetDecimal().ShouldBe(0.9m);
            body.GetProperty("version").GetInt32().ShouldBe(1);
            body.GetProperty("old_locator").GetProperty("name").GetString().ShouldBe("Save");
            body.GetProperty("new_locator").GetProperty("name").GetString().ShouldBe("Save changes");
            body.GetProperty("new_locator").GetProperty("exact").GetBoolean().ShouldBeTrue();
            body.GetProperty("retrieval_refs").EnumerateArray().ShouldHaveSingleItem().GetGuid().ShouldBe(seeded.Incident);
            body.GetProperty("created_at").GetDateTimeOffset().ShouldBe(Base);
            body.GetProperty("expires_at").GetDateTimeOffset().ShouldBe(Base.AddHours(72));
        }
    }

    [Fact]
    public async Task list_candidates_keyset()
    {
        await using var world = await StartAsync();
        // Three rows share an instant, so the page boundary falls inside a tie.
        var seeded = await SeedAsync(
            world, Base, Base.AddMinutes(1), Base.AddMinutes(1), Base.AddMinutes(1), Base.AddMinutes(2));
        var ids = seeded.Candidates;
        var newestFirst = new[] { ids[4] }.Concat(new[] { ids[1], ids[2], ids[3] }.Order()).Append(ids[0]).ToList();

        (await WalkAsync(world, "?limit=2")).ShouldBe(newestFirst);
        (await WalkAsync(world, "?limit=200")).ShouldBe(newestFirst);
        (await WalkAsync(world, "?cursor=")).ShouldBe(newestFirst);

        await fixture.ExecuteAsync(
            world.Database,
            $"update public.healing_candidate set state = 'rejected' where id in ('{ids[0]:D}', '{ids[2]:D}', '{ids[4]:D}')");
        (await WalkAsync(world, "?state=rejected&limit=1")).ShouldBe([ids[4], ids[2], ids[0]]);
        (await WalkAsync(world, "?state=proposed&limit=1")).ShouldBe(new[] { ids[1], ids[3] }.Order());
        (await WalkAsync(world, "?state=expired")).ShouldBeEmpty();
    }

    [Fact]
    public async Task list_candidates_refuses_a_bad_query()
    {
        await using var world = await StartAsync();

        foreach (var query in new[]
        {
            "?limit=0", "?limit=201", "?limit=", "?limit=abc", "?cursor=not-a-cursor", "?cursor=a&cursor=b",
            "?state=", "?state=unknown", "?state=proposed&state=rejected",
        })
        {
            var answer = await world.Client.SendAsync(HttpMethod.Get, world.ListPath + query, world.AsTriage);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, query);
            answer.ErrorCode.ShouldBe("request_invalid", query);
        }
    }

    [Fact]
    public async Task cross_tenant_candidate_404()
    {
        await using var world = await StartAsync();
        await using var other = await StartAsync();
        var seeded = await SeedAsync(world, Base);
        var path = $"/v1/healing/candidates/{seeded.Candidates[0]:D}";

        (await world.Client.SendAsync(HttpMethod.Get, path, world.AsTriage)).Status.ShouldBe(HttpStatusCode.OK);

        var foreign = await other.Client.SendAsync(HttpMethod.Get, path, other.AsTriage);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        var unknown = await other.Client.SendAsync(
            HttpMethod.Get, $"/v1/healing/candidates/{Guid.CreateVersion7():D}", other.AsTriage);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe(unknown.ErrorCode);
        foreign.ErrorMessage.ShouldBe(unknown.ErrorMessage);

        var list = await other.Client.SendAsync(HttpMethod.Get, world.ListPath, other.AsTriage);
        if (list.Status == HttpStatusCode.OK)
        {
            list.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        }
        else
        {
            list.Status.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task candidate_reads_refuse_a_caller_without_triage_or_outside_the_project_scope()
    {
        await using var world = await StartAsync();
        var seeded = await SeedAsync(world, Base);
        var detailPath = $"/v1/healing/candidates/{seeded.Candidates[0]:D}";

        // The founder is a tenant administrator, a role without healing:triage.
        foreach (var path in new[] { world.ListPath, detailPath })
        {
            var refused = await world.Client.SendAsync(HttpMethod.Get, path, world.AsFounder);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden, path);
            refused.ErrorCode.ShouldBe("forbidden", path);
        }

        await using var granted = hosts.GrantAll(world.Database);
        using var client = granted.CreateClient();
        var scoped = TenancyApiFactory.Caller(world.Org, Guid.CreateVersion7(), project: Guid.CreateVersion7());
        foreach (var path in new[] { world.ListPath, detailPath })
        {
            var refused = await client.SendAsync(HttpMethod.Get, path, scoped);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden, path);
            refused.ErrorCode.ShouldBe("project_scope_mismatch", path);
        }
    }

    [Fact]
    public async Task candidate_reads_refuse_a_project_api_token_that_holds_healing_triage()
    {
        await using var world = await StartAsync();
        var seeded = await SeedAsync(world, Base);
        // A token holds only what its creator holds, so the founder takes the triage role too.
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), m.org_id, m.id, r.id
              from public.membership m cross join public.role r
             where m.org_id = '{world.Org:D}' and m.user_id = '{world.Founder:D}'
               and r.code = 'qa_engineer' and r.org_id is null
            """);
        await using var api = TenancyApiFactory.Ci(fixture.AppConnectionString(world.Database));
        using var client = api.CreateClient();
        var created = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.AsFounder,
            new { name = "candidate-probe", permissions = TriagePermission, expires_at = DateTimeOffset.UtcNow.AddDays(2) },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.OK, created.ErrorMessage);
        var secret = created.Text("token")!;
        Action<HttpRequestHeaders> token = headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);

        foreach (var path in new[] { world.ListPath, $"/v1/healing/candidates/{seeded.Candidates[0]:D}" })
        {
            var refused = await client.SendAsync(HttpMethod.Get, path, token);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden, path);
            refused.ErrorCode.ShouldBe("permission_denied", path);
            var member = await client.SendAsync(HttpMethod.Get, path, world.AsFounder);
            member.Status.ShouldBe(HttpStatusCode.OK, member.ErrorMessage);
        }

        // Positive control: the same token reads the open incident list, which needs healing:triage as well.
        var open = await client.SendAsync(HttpMethod.Get, $"/v1/projects/{world.Project:D}/incidents", token);
        open.Status.ShouldBe(HttpStatusCode.OK, open.ErrorMessage);
    }

    /// <summary>Follows <c>next_cursor</c> to the last page and returns the ids in the order they arrived.</summary>
    private static async Task<List<Guid>> WalkAsync(World world, string query)
    {
        var ids = new List<Guid>();
        var path = world.ListPath + query;
        for (var pages = 0; pages < 20; pages++)
        {
            var page = await world.Client.SendAsync(HttpMethod.Get, path, world.AsTriage);
            page.Status.ShouldBe(HttpStatusCode.OK, page.ErrorMessage);
            ids.AddRange(page.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            var next = page.Body.GetProperty("next_cursor");
            if (next.ValueKind == JsonValueKind.Null)
            {
                return ids;
            }

            var separator = query.Length == 0 || query.StartsWith("?cursor", StringComparison.Ordinal) ? "?" : query + "&";
            path = $"{world.ListPath}{separator}cursor={Uri.EscapeDataString(next.GetString()!)}";
        }

        throw new InvalidOperationException("the candidate list did not end");
    }

    private sealed record World(
        TenancyApiFactory Api, HttpClient Client, string Database, Guid Org, Guid Project, Guid Founder, Guid Triage)
        : IAsyncDisposable
    {
        internal string ListPath => $"/v1/projects/{Project:D}/healing/candidates";

        internal Action<HttpRequestHeaders> AsFounder => TenancyApiFactory.Resolved(user: Founder, orgHeader: Org);

        internal Action<HttpRequestHeaders> AsTriage => TenancyApiFactory.Resolved(user: Triage, orgHeader: Org);

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            return Api.DisposeAsync();
        }
    }

    /// <summary>An org, a project, its founder and a <c>qa_engineer</c>: the built-in role holding <c>healing:triage</c>.</summary>
    private async Task<World> StartAsync(string? database = null)
    {
        database ??= await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(database);
        var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("candidate"));
        var project = await CreateProjectAsync(client, founder, org, "candidate-probe");
        var triage = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var email = $"qa-{triage:N}@example.test";
        await fixture.ExecuteAsync(
            database,
            $"""
            insert into public."user" (id, email) values ('{triage:D}', '{email}');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership:D}', '{org:D}', '{triage:D}', '{email}', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), '{org:D}', '{membership:D}', r.id
              from public.role r
             where r.code = 'qa_engineer' and r.org_id is null;
            """);
        return new World(api, client, database, org, project, founder, triage);
    }
}
