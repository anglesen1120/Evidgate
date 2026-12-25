// The release list's decision members: pending with no stored aggregate, the newest stored row otherwise, and the
// three null members of a caller who may list releases but not read decisions.
#pragma warning disable CA1861
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseListApiTests
{
    private const string DecisionTable = "public.release_decision";

    [Fact]
    public async Task ListReleases_NoStoredAggregate_Pending_ThenStoredValues()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await InsertReleaseAsync(world, "pending-then-aggregated", At("2026-02-01T10:00:00Z"));
        var policy = await PolicyAsync(world);

        var before = await ListAsync(world, "limit=50");
        before.Status.ShouldBe(HttpStatusCode.OK, before.ErrorMessage);
        var pending = Single(before);
        pending.GetProperty("decision_status").GetString().ShouldBe("pending");
        pending.GetProperty("decision").ValueKind.ShouldBe(JsonValueKind.Null);
        pending.GetProperty("completeness").ValueKind.ShouldBe(JsonValueKind.Null);

        await InsertDecisionAsync(world, release, policy, "PASS", "complete", At("2026-02-01T10:05:00Z"), hash: 'a');

        var after = await ListAsync(world, "limit=50");
        after.Status.ShouldBe(HttpStatusCode.OK, after.ErrorMessage);
        var aggregated = Single(after);
        aggregated.GetProperty("decision_status").GetString().ShouldBe("aggregated");
        aggregated.GetProperty("decision").GetString().ShouldBe("PASS");
        aggregated.GetProperty("completeness").GetString().ShouldBe("complete");
    }

    [Fact]
    public async Task ListReleases_TwoStoredRows_NewestByCreatedAtThenIdWins_ForEveryDecision()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var policy = await PolicyAsync(world);
        var pass = await InsertReleaseAsync(world, "pass", At("2026-02-01T09:00:00Z"));
        var fail = await InsertReleaseAsync(world, "fail", At("2026-02-01T09:01:00Z"));
        var inconclusive = await InsertReleaseAsync(world, "inconclusive", At("2026-02-01T09:02:00Z"));
        var tied = await InsertReleaseAsync(world, "tied", At("2026-02-01T09:03:00Z"));
        await InsertDecisionAsync(world, pass, policy, "FAIL", "incomplete", At("2026-02-01T10:00:00Z"), hash: 'a');
        await InsertDecisionAsync(world, pass, policy, "PASS", "complete", At("2026-02-01T10:01:00Z"), hash: 'b');
        await InsertDecisionAsync(world, fail, policy, "PASS", "complete", At("2026-02-01T10:00:00Z"), hash: 'a');
        await InsertDecisionAsync(world, fail, policy, "FAIL", "incomplete", At("2026-02-01T10:01:00Z"), hash: 'b');
        await InsertDecisionAsync(world, inconclusive, policy, "PASS", "complete", At("2026-02-01T10:00:00Z"), hash: 'a');
        await InsertDecisionAsync(world, inconclusive, policy, "INCONCLUSIVE", "incomplete", At("2026-02-01T10:01:00Z"), hash: 'b');
        var tieAt = At("2026-02-01T10:00:00Z");
        await InsertDecisionAsync(world, tied, policy, "FAIL", "incomplete", tieAt, hash: 'a', id: new Guid("00000000-0000-0000-0000-000000000001"));
        await InsertDecisionAsync(world, tied, policy, "PASS", "complete", tieAt, hash: 'b', id: new Guid("00000000-0000-0000-0000-000000000002"));

        var answer = await ListAsync(world, "limit=50");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var byRelease = Items(answer).ToDictionary(item => item.GetProperty("release_id").GetGuid());
        ExpectDecision(byRelease[pass], "aggregated", "PASS", "complete");
        ExpectDecision(byRelease[fail], "aggregated", "FAIL", "incomplete");
        ExpectDecision(byRelease[inconclusive], "aggregated", "INCONCLUSIVE", "incomplete");
        ExpectDecision(byRelease[tied], "aggregated", "PASS", "complete");
    }

    [Fact]
    public async Task ListReleases_PageWithAggregates_ReadsDecisionsInOneStatement()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var policy = await PolicyAsync(world);
        foreach (var index in Enumerable.Range(0, 3))
        {
            var release = await InsertReleaseAsync(world, $"aggregated-{index}", At("2026-02-01T09:00:00Z").AddMinutes(index));
            await InsertDecisionAsync(world, release, policy, "INCONCLUSIVE", "incomplete", At("2026-02-01T10:00:00Z"), hash: 'a');
        }

        world.Api.Statements.Clear();
        var answer = await ListAsync(world, "limit=50");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Count.ShouldBe(3);

        var statements = world.Api.Statements.Snapshot();
        statements.Count(statement => statement.Contains(DecisionTable, StringComparison.Ordinal))
            .ShouldBe(1, "three releases are one batch read, never three");
        statements.Count(statement => statement.Contains("public.release_component", StringComparison.Ordinal))
            .ShouldBe(1, "the component count is one statement of the page");
    }

    [Fact]
    public async Task ListReleases_CallerWithoutDecisionRead_AllDecisionMembersNull_AndPolicyNeverAsked()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await InsertReleaseAsync(world, "with-stored-decision", At("2026-02-01T10:00:00Z"));
        var policy = await PolicyAsync(world);
        await InsertDecisionAsync(world, release, policy, "PASS", "complete", At("2026-02-01T10:05:00Z"), hash: 'a');
        var role = await RestrictToRunReadAsync(world);

        world.Api.Statements.Clear();
        var denied = await ListAsync(world, "limit=50");

        denied.Status.ShouldBe(HttpStatusCode.OK, denied.ErrorMessage);
        var item = Single(denied);
        item.GetProperty("release_id").GetGuid().ShouldBe(release);
        item.GetProperty("component_count").GetInt32().ShouldBe(1);
        item.GetProperty("decision_status").ValueKind.ShouldBe(JsonValueKind.Null);
        item.GetProperty("decision").ValueKind.ShouldBe(JsonValueKind.Null);
        item.GetProperty("completeness").ValueKind.ShouldBe(JsonValueKind.Null);
        world.Api.Statements.Snapshot().Count(statement => statement.Contains(DecisionTable, StringComparison.Ordinal))
            .ShouldBe(0, "without decision:read Policy is never asked");

        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.role_permission (id, org_id, role_id, permission_code)
            values (gen_random_uuid(), '{world.Org:D}', '{role:D}', 'decision:read');
            """);
        var allowed = await ListAsync(world, "limit=50");

        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.ErrorMessage);
        ExpectDecision(Single(allowed), "aggregated", "PASS", "complete");
    }

    [Fact]
    public async Task ListReleases_CallerWithRunReadAndDecisionRead_ReturnsStoredValues()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await InsertReleaseAsync(world, "reader", At("2026-02-01T10:00:00Z"));
        var policy = await PolicyAsync(world);
        await InsertDecisionAsync(world, release, policy, "FAIL", "incomplete", At("2026-02-01T10:05:00Z"), hash: 'a');
        var role = await RestrictToRunReadAsync(world);
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.role_permission (id, org_id, role_id, permission_code)
            values (gen_random_uuid(), '{world.Org:D}', '{role:D}', 'decision:read');
            """);

        var answer = await ListAsync(world, "limit=50");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        ExpectDecision(Single(answer), "aggregated", "FAIL", "incomplete");
    }

    [Fact]
    public async Task ListReleases_ProjectApiTokenWithRunRead_WithoutDecisionRead_AllDecisionMembersNull()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await InsertReleaseAsync(world, "token-holder", At("2026-02-01T10:00:00Z"));
        var policy = await PolicyAsync(world);
        await InsertDecisionAsync(world, release, policy, "PASS", "complete", At("2026-02-01T10:05:00Z"), hash: 'a');
        await using var ci = TenancyApiFactory.Ci(_fixture.AppConnectionString(world.Database));
        using var client = ci.CreateClient();
        var runReadOnly = await CreateTokenAsync(client, world, "read-only", ["run:read"]);

        var restricted = await ListAsync(world, "limit=50", caller: Bearer(runReadOnly), client: client);

        restricted.Status.ShouldBe(HttpStatusCode.OK, restricted.ErrorMessage);
        var item = Single(restricted);
        item.GetProperty("release_id").GetGuid().ShouldBe(release);
        item.GetProperty("decision_status").ValueKind.ShouldBe(JsonValueKind.Null);
        item.GetProperty("decision").ValueKind.ShouldBe(JsonValueKind.Null);
        item.GetProperty("completeness").ValueKind.ShouldBe(JsonValueKind.Null);

        // Positive control on the same host: the same project's token with decision:read does read the stored row.
        var decider = await CreateTokenAsync(client, world, "decider", ["run:read", "decision:read"]);
        var allowed = await ListAsync(world, "limit=50", caller: Bearer(decider), client: client);

        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.ErrorMessage);
        ExpectDecision(Single(allowed), "aggregated", "PASS", "complete");
    }

    /// <summary>The only item of a 200 page.</summary>
    private static JsonElement Single(ApiAnswer answer) => Items(answer).ShouldHaveSingleItem();

    private static void ExpectDecision(JsonElement item, string status, string decision, string completeness)
    {
        item.GetProperty("decision_status").GetString().ShouldBe(status);
        item.GetProperty("decision").GetString().ShouldBe(decision);
        item.GetProperty("completeness").GetString().ShouldBe(completeness);
    }

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>Mints one project API token for the world's project as the founder, returning its secret.</summary>
    private static async Task<string> CreateTokenAsync(
        HttpClient client,
        RunCreationTests.World world,
        string name,
        string[] permissions)
    {
        var answer = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.Admin,
            new { name, permissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) });
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        return answer.Text("token")!;
    }

    private async Task<Guid> PolicyAsync(RunCreationTests.World world)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', 1, 'sha256:{new string('c', 64)}', jsonb_build_object(), '{Guid.CreateVersion7():D}')
            """);

        return id;
    }

    /// <summary>Stores one release decision row directly, as the aggregation worker would.</summary>
    private async Task InsertDecisionAsync(
        RunCreationTests.World world,
        Guid release,
        Guid policy,
        string decision,
        string completeness,
        DateTimeOffset createdAt,
        char hash,
        Guid? id = null)
    {
        var stamp = createdAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.release_decision
              (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons,
               inputs_hash, created_at)
            values ('{id ?? Guid.CreateVersion7():D}', '{world.Org:D}', '{release:D}', '{policy:D}', '[]'::jsonb,
                    '{completeness}', '{decision}', array[]::text[], 'sha256:{new string(hash, 64)}', '{stamp}')
            """);
    }

    /// <summary>
    /// Replaces the world user's roles with a member role holding <c>run:read</c> and <c>project:read</c> only, so the
    /// caller may list releases but not read their decisions.
    /// </summary>
    private async Task<Guid> RestrictToRunReadAsync(RunCreationTests.World world)
    {
        var role = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.role (id, org_id, code, name, is_builtin, kind)
            values ('{role:D}', '{world.Org:D}', 'run_reader', 'Run reader', false, 'member');
            insert into public.role_permission (id, org_id, role_id, permission_code)
            values (gen_random_uuid(), '{world.Org:D}', '{role:D}', 'run:read'),
                   (gen_random_uuid(), '{world.Org:D}', '{role:D}', 'project:read');
            delete from public.membership_role
             where org_id = '{world.Org:D}' and membership_id in
               (select id from public.membership where org_id = '{world.Org:D}' and user_id = '{world.User:D}');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), org_id, id, '{role:D}' from public.membership
             where org_id = '{world.Org:D}' and user_id = '{world.User:D}';
            """);

        return role;
    }
}
