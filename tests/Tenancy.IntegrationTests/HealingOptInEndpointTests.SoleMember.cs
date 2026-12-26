using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Consent given alone: only the workspace's one active member may approve their own request, and the count that
/// decides it is taken under the org row lock that member joins take.
/// </summary>
public sealed partial class HealingOptInEndpointTests
{
    /// <summary>The statement a member join serialises on (Identity <c>SeatQuota</c>).</summary>
    private const string JoinLockSql = "select 1 from public.organization where id = @org for no key update";

    private sealed record SoleOrg(Guid Org, Guid Founder);

    private static async Task<SoleOrg> CreateSoleOrgAsync(World world)
    {
        var founder = Guid.CreateVersion7();
        return new SoleOrg(await CreateOrgAsync(world.Client, founder, "optin-sole"), founder);
    }

    private static Task<ApiAnswer> ApproveAloneAsync(
        World world,
        SoleOrg sole,
        Guid id,
        bool testDataOnly = true,
        bool soleMember = true) =>
        world.Client.SendAsync(HttpMethod.Post, Url(world, sole.Org, $"/{id:D}/approve"),
            As(sole.Founder, sole.Org),
            new { test_data_only_acknowledged = testDataOnly, sole_member_acknowledged = soleMember }, NewKey());

    private static async Task<Guid> RequestAloneAsync(World world, SoleOrg sole)
    {
        var created = await RequestAsync(world, As(sole.Founder, sole.Org), sole.Org);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id();
    }

    private static async Task<bool> SoleConsentAvailableAsync(World world, Guid org, Action<HttpRequestHeaders> caller)
    {
        var list = await ListAsync(world, caller, org);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        return list.Body.GetProperty("sole_consent_available").GetBoolean();
    }

    private Task<string?> AuditModeAsync(World world, Guid org, string action) =>
        _fixture.ScalarAsync<string?>(
            world.Database,
            $"select coalesce(metadata ->> 'mode', '-') from public.audit_log "
            + $"where org_id = '{org:D}' and action = '{action}' order by seq desc limit 1");

    private static async Task<int> BackendPidAsync(TenantScope scope) =>
        await scope.ScalarAsync<int>("select pg_backend_pid()");

    // Fails as soon as the work that must wait finishes, so a missing lock is a red test and not a slow one.
    private async Task WaitUntilAsync(World world, string blockedCondition, Task mustWait)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        while (!await _fixture.ScalarAsync<bool>(world.Database, blockedCondition))
        {
            mustWait.IsCompleted.ShouldBeFalse("the statement must wait for the lock");
            await Task.Delay(20, deadline.Token);
        }
    }

    private static string SomeoneWaitsFor(int holder) => string.Create(
        CultureInfo.InvariantCulture,
        $"select exists (select 1 from pg_stat_activity where {holder} = any(pg_blocking_pids(pid)))");

    private static string IsWaiting(int waiter) => string.Create(
        CultureInfo.InvariantCulture,
        $"select cardinality(pg_blocking_pids({waiter})) > 0");

    [Theory]
    [InlineData("tenant_admin", HttpStatusCode.OK)]
    [InlineData("qa_engineer", HttpStatusCode.OK)]
    [InlineData("test_maintainer", HttpStatusCode.Forbidden)]
    [InlineData("viewer", HttpStatusCode.Forbidden)]
    public async Task The_List_Admits_Healing_Triage_Or_Configure_Only(string role, HttpStatusCode expected)
    {
        await using var world = await StartAsync();
        var member = await SeedMemberAsync(world.Database, world.Org, role);

        var list = await ListAsync(world, As(member, world.Org));

        list.Status.ShouldBe(expected, list.ErrorMessage);
        if (expected == HttpStatusCode.OK)
        {
            list.Text("provider").ShouldBe("mock", "the caller is told where data goes");
        }
    }

    [Fact]
    public async Task A_Deployment_Without_A_Provider_Lists_Null_And_Refuses_A_Request()
    {
        await using var world = await StartAsync(provider: "none");

        var list = await ListAsync(world);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        list.Body.GetProperty("provider").ValueKind.ShouldBe(JsonValueKind.Null);

        var refused = await RequestAsync(world);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("optin_invalid");
    }

    [Fact]
    public async Task Sole_Member_Consents_Alone_And_The_Consent_Records_The_Mode()
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        (await SoleConsentAvailableAsync(world, sole.Org, As(sole.Founder, sole.Org))).ShouldBeTrue();

        var id = await RequestAloneAsync(world, sole);
        (await AuditModeAsync(world, sole.Org, "healing.optin.request")).ShouldBe("-", "nothing was approved yet");

        var approved = await ApproveAloneAsync(world, sole, id);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        approved.Text("state").ShouldBe("active");
        approved.Text("mode").ShouldBe("sole_member");
        approved.Body.GetProperty("approved_by").GetGuid().ShouldBe(sole.Founder);
        approved.Body.GetProperty("requested_by").GetGuid().ShouldBe(sole.Founder);
        (await AuditModeAsync(world, sole.Org, "healing.optin.approve")).ShouldBe("sole_member");
    }

    [Theory]
    [InlineData(true, false, HttpStatusCode.Forbidden, "approver_must_differ")]
    [InlineData(false, true, HttpStatusCode.UnprocessableEntity, "optin_invalid")]
    public async Task Sole_Member_Approval_Needs_Both_Acknowledgements(
        bool testDataOnly, bool soleMember, HttpStatusCode status, string code)
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        var id = await RequestAloneAsync(world, sole);

        var refused = await ApproveAloneAsync(world, sole, id, testDataOnly, soleMember);

        refused.Status.ShouldBe(status, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe(code);
        (await StateAsync(world, id)).ShouldBe("requested");
    }

    [Fact]
    public async Task Invited_And_Removed_Memberships_Do_Not_Count_Against_A_Sole_Member()
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.membership (id, org_id, invited_email, status)
            values (gen_random_uuid(), '{sole.Org:D}', 'invited@example.test', 'pending'),
                   (gen_random_uuid(), '{sole.Org:D}', 'removed@example.test', 'removed');
            """);
        var id = await RequestAloneAsync(world, sole);

        var approved = await ApproveAloneAsync(world, sole, id);

        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        approved.Text("mode").ShouldBe("sole_member");
    }

    [Fact]
    public async Task Two_Active_Members_Refuse_Consent_Alone_And_The_Sole_Flag_Of_A_Second_Approver()
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        var second = await SeedMemberAsync(world.Database, sole.Org, "tenant_admin");
        (await SoleConsentAvailableAsync(world, sole.Org, As(sole.Founder, sole.Org))).ShouldBeFalse();
        var id = await RequestAloneAsync(world, sole);

        var alone = await ApproveAloneAsync(world, sole, id);
        alone.Status.ShouldBe(HttpStatusCode.Forbidden, alone.ErrorMessage);
        alone.ErrorCode.ShouldBe("approver_must_differ");

        var falseClaim = await world.Client.SendAsync(HttpMethod.Post, Url(world, sole.Org, $"/{id:D}/approve"),
            As(second, sole.Org),
            new { test_data_only_acknowledged = true, sole_member_acknowledged = true }, NewKey());
        falseClaim.Status.ShouldBe(HttpStatusCode.BadRequest, falseClaim.ErrorMessage);
        falseClaim.ErrorCode.ShouldBe("request_invalid");
        (await StateAsync(world, id)).ShouldBe("requested");

        var approved = await ApproveAsync(world, id, true, As(second, sole.Org), sole.Org);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        approved.Text("mode").ShouldBe("two_person");
        (await AuditModeAsync(world, sole.Org, "healing.optin.approve")).ShouldBe("two_person");
    }

    [Fact]
    public async Task A_Join_Holding_The_Org_Lock_Is_Counted_And_The_Sole_Approval_Is_Refused()
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        var id = await RequestAloneAsync(world, sole);

        Task<ApiAnswer> approval;
        await using (var join = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            var joinPid = await BackendPidAsync(join);
            await join.ExecuteAsync(JoinLockSql, ("org", sole.Org));
            await join.ExecuteAsync(ActiveMemberSql(sole.Org, Guid.CreateVersion7(), "tenant_admin"));

            // The second member is not committed yet: a count read before the lock would still see one.
            approval = ApproveAloneAsync(world, sole, id);
            await WaitUntilAsync(world, SomeoneWaitsFor(joinPid), approval);
            await join.CommitAsync();
        }

        var refused = await approval;
        refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("approver_must_differ");
        (await StateAsync(world, id)).ShouldBe("requested");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Join_Waits_For_The_Sole_Approval_And_Either_Admin_Can_Then_Revoke(bool joinerRevokes)
    {
        await using var world = await StartAsync();
        var sole = await CreateSoleOrgAsync(world);
        var id = await RequestAloneAsync(world, sole);
        var joiner = Guid.CreateVersion7();

        await using var join = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        var joinPid = await BackendPidAsync(join);
        Task<ApiAnswer> approval;
        Task<int> joinLock;
        await using (var gate = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            // Holding the consent row stops the approval after its count, before its commit.
            var gatePid = await BackendPidAsync(gate);
            await gate.ExecuteAsync("select 1 from public.healing_optin where id = @id for update", ("id", id));
            approval = ApproveAloneAsync(world, sole, id);
            await WaitUntilAsync(world, SomeoneWaitsFor(gatePid), approval);

            joinLock = join.ExecuteAsync(JoinLockSql, ("org", sole.Org));
            await WaitUntilAsync(world, IsWaiting(joinPid), joinLock);
        }

        var approved = await approval;
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        await joinLock;
        await join.ExecuteAsync(ActiveMemberSql(sole.Org, joiner, "tenant_admin"));
        await join.CommitAsync();

        (await StateAsync(world, id)).ShouldBe("active", "a later member does not undo the consent");
        var revoker = joinerRevokes ? joiner : sole.Founder;
        var revoked = await world.Client.SendAsync(HttpMethod.Post, Url(world, sole.Org, $"/{id:D}/revoke"),
            As(revoker, sole.Org), new { reason = "second member joined" }, NewKey());
        revoked.Status.ShouldBe(HttpStatusCode.OK, revoked.ErrorMessage);
        revoked.Text("mode").ShouldBe("sole_member");
    }
}
