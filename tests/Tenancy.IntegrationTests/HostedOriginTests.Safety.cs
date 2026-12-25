using System.Net;
using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class HostedOriginTests
{
    [Fact]
    public async Task ViewerAndQaEngineer_ReadButCannotWrite_WithAdminPositiveControl()
    {
        await using var world = await StartAsync();
        var existing = await AddAsync(world, "https://existing.example.com");
        existing.Status.ShouldBe(HttpStatusCode.Created, existing.ErrorMessage);
        var existingId = existing.Id();

        foreach (var role in new[] { "viewer", "qa_engineer" })
        {
            var user = await AddMemberAsync(world, role);
            var caller = TenancyApiFactory.Resolved(user: user, orgHeader: world.Org);

            var listed = await ListAsync(world, caller: caller);
            listed.Status.ShouldBe(HttpStatusCode.OK, listed.ErrorMessage);

            var added = await AddAsync(world, $"https://{role}.example.com", caller: caller);
            added.Status.ShouldBe(HttpStatusCode.Forbidden, added.ErrorMessage);
            var removed = await RemoveAsync(world, existingId, caller);
            removed.Status.ShouldBe(HttpStatusCode.Forbidden, removed.ErrorMessage);
        }

        (await LiveCountAsync(world)).ShouldBe(1);
        (await AuditCountAsync(world, "hosted_origin.add")).ShouldBe(1);
        (await RemoveAsync(world, existingId)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await AuditCountAsync(world, "hosted_origin.remove")).ShouldBe(1);
    }

    private static readonly string[] TokenPermissions = ["project:read", "run:read"];

    [Fact]
    public async Task ProjectApiToken_IsDeniedOnEveryHostedOriginRoute_WhileItReadsAnOpenProjectRoute()
    {
        await using var world = await StartCiAsync();
        var existing = await AddAsync(world, "https://existing.example.com");
        existing.Status.ShouldBe(HttpStatusCode.Created, existing.ErrorMessage);
        var existingId = existing.Id();

        var minted = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.Admin,
            new
            {
                name = "origins",
                permissions = TokenPermissions,
                expires_at = DateTimeOffset.UtcNow.AddDays(2),
            });
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        var token = minted.Text("token")!;
        Action<HttpRequestHeaders> bearer = headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var control = await world.Client.SendAsync(HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs", bearer);
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);

        var denied = new[]
        {
            await ListAsync(world, bearer),
            await AddAsync(world, "https://intruder.example.com", caller: bearer),
            await RemoveAsync(world, existingId, bearer),
        };
        foreach (var answer in denied)
        {
            answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
        }

        (await LiveCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task CiTokenIsForbidden_AndAnIngestSecretIsNotACredential_WithAdminPositiveControl()
    {
        await using var world = await StartCiAsync();
        var existing = await AddAsync(world, "https://existing.example.com");
        existing.Status.ShouldBe(HttpStatusCode.Created, existing.ErrorMessage);
        var existingId = existing.Id();

        var minted = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project}/ingest-tokens", world.Admin, new { name = "gitlab" });
        var ingest = minted.Text("secret")!;
        var exchanged = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = ingest });
        var ci = exchanged.Text("token")!;

        foreach (var (credential, expected) in new[] { (ci, HttpStatusCode.Forbidden), (ingest, HttpStatusCode.Unauthorized) })
        {
            Action<HttpRequestHeaders> bearer = headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            var answers = new[]
            {
                await ListAsync(world, bearer),
                await AddAsync(world, "https://intruder.example.com", caller: bearer),
                await RemoveAsync(world, existingId, bearer),
            };
            foreach (var answer in answers)
            {
                answer.Status.ShouldBe(expected, answer.ErrorMessage);
            }
        }

        (await LiveCountAsync(world)).ShouldBe(1);
        (await ListAsync(world)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TwoAddsAtNine_BlockOnTheProjectAdvisoryLock_AndOnlyOneTakesTheLastSlot()
    {
        await using var world = await StartAsync();
        await SeedLiveAsync(world, 9);

        await using var holder = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        await holder.ExecuteAsync($"select pg_advisory_xact_lock(7423, hashtext('{world.Project:D}'))");
        var holderPid = await holder.ScalarAsync<int>("select pg_backend_pid()");

        var racing = RoleProfileCalls.RaceAsync(
            () => AddAsync(world, "https://left.example.com"),
            () => AddAsync(world, "https://right.example.com"));
        var waiting = await WaitersAsync(world.Database, holderPid, expected: 2);
        await holder.CommitAsync();
        var answers = await racing;

        waiting.ShouldBe(2, "both adds must wait on the project's advisory lock before counting live rows");
        answers.Count(answer => answer.Status == HttpStatusCode.Created).ShouldBe(1);
        var refused = answers.Single(answer => answer.Status != HttpStatusCode.Created);
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("hosted_origin_limit");
        (await LiveCountAsync(world)).ShouldBe(10);
    }

    [Fact]
    public async Task TwentyParallelAddsAtNine_MakeTen_AndRefuseTheRest()
    {
        await using var world = await StartAsync();
        await SeedLiveAsync(world, 9);

        var calls = Enumerable.Range(0, 20)
            .Select(index => (Func<Task<ApiAnswer>>)(() => AddAsync(world, $"https://race-{index}.example.com")))
            .ToArray();
        var answers = await RoleProfileCalls.RaceAsync(calls);

        answers.Count(answer => answer.Status == HttpStatusCode.Created).ShouldBe(1);
        var conflicts = answers.Where(answer => answer.Status == HttpStatusCode.Conflict).ToArray();
        conflicts.Length.ShouldBe(19);
        foreach (var conflict in conflicts)
        {
            conflict.ErrorCode.ShouldBe("hosted_origin_limit");
        }

        (await LiveCountAsync(world)).ShouldBe(10);
    }

    private async Task<World> StartCiAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("origins-ci"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("origins-ci-project"));

        return new World(api, client, database, user, org, project);
    }

    private async Task<Guid> AddMemberAsync(World world, string roleCode)
    {
        var user = Guid.CreateVersion7();
        var email = $"member-{user:N}@example.test";

        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public."user" (id, email) values ('{user:D}', '{email}');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (gen_random_uuid(), '{world.Org:D}', '{user:D}', '{email}', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), '{world.Org:D}', m.id, r.id
              from public.membership m, public.role r
             where m.org_id = '{world.Org:D}' and m.user_id = '{user:D}'
               and r.code = '{roleCode}' and r.org_id is null;
            """);
        return user;
    }

    private Task SeedLiveAsync(World world, int count) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.hosted_egress_origin (id, org_id, project_id, host, port)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'seed-' || n || '.example.com', 443
              from generate_series(1, {count}) as n
            """);

    private async Task<int> WaitersAsync(string database, int holderPid, int expected)
    {
        for (var attempt = 0; attempt < 800; attempt++)
        {
            var count = await _fixture.ScalarAsync<long>(
                database,
                $"select count(*) from pg_stat_activity where {holderPid} = any(pg_blocking_pids(pid)) and datname = current_database()");
            if (count >= expected)
            {
                return (int)count;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        return 0;
    }
}
