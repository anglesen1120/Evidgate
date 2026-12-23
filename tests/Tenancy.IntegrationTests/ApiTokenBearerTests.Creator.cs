using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ApiTokenBearerTests
{
    private sealed record MemberToken(Guid User, Guid Membership, CreatedToken Token);

    private async Task<MemberToken> CreateMemberTokenAsync(
        World world,
        string role = "tenant_admin",
        string[]? permissions = null)
    {
        var user = await AddMemberAsync(_fixture, _database, world.Org, role);
        var membership = await MembershipIdAsync(world.Org, user);
        var token = await CreateTokenAsync(world, permissions ?? [RunRead], user, "member-token");
        return new MemberToken(user, membership, token);
    }

    /// <summary>The creator losing the token's permission makes the next request 403 <c>permission_denied</c>.</summary>
    [Fact]
    public async Task CreatorLosesPermission_NextRequestIs403()
    {
        await using var world = await StartAsync();
        var member = await CreateMemberTokenAsync(world);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, member.Token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        await _fixture.ExecuteAsync(
            _database,
            $"delete from public.membership_role where org_id = '{world.Org:D}' and membership_id = '{member.Membership:D}'");

        var refused = await GetAsTokenAsync(world, path, member.Token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("permission_denied");
    }

    /// <summary>A creating membership that is no longer active answers 401 <c>token_revoked</c>.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("revoked")]
    public async Task CreatorMembershipNotActive_NextRequestIs401TokenRevoked(string status)
    {
        await using var world = await StartAsync();
        var member = await CreateMemberTokenAsync(world);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, member.Token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        await _fixture.ExecuteAsync(
            _database,
            $"update public.membership set status = '{status}' where id = '{member.Membership:D}' and org_id = '{world.Org:D}'");

        var refused = await GetAsTokenAsync(world, path, member.Token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_revoked");
    }

    /// <summary>Removing the creator and giving the user a fresh active membership does not revive the token.</summary>
    [Fact]
    public async Task CreatorRemovedThenReinvited_DoesNotReviveToken()
    {
        await using var world = await StartAsync();
        var member = await CreateMemberTokenAsync(world);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, member.Token.Value)).Status.ShouldBe(HttpStatusCode.OK);
        var email = $"member-{member.User:N}@example.test";
        var freshMembership = Guid.CreateVersion7();

        await _fixture.ExecuteAsync(
            _database,
            $"""
            update public.membership set status = 'removed', user_id = null
             where id = '{member.Membership:D}' and org_id = '{world.Org:D}';
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{freshMembership:D}', '{world.Org:D}', '{member.User:D}', '{email}', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), '{world.Org:D}', '{freshMembership:D}', r.id
              from public.role r where r.code = 'qa_engineer' and r.org_id is null;
            """);

        (await _fixture.ScalarAsync<long>(
                _database,
                $"select count(*) from public.membership where id = '{freshMembership:D}' and status = 'active'"))
            .ShouldBe(1);

        var refused = await GetAsTokenAsync(world, path, member.Token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_revoked");
    }

    /// <summary>Disabling the creator user answers 401 <c>token_revoked</c>.</summary>
    [Fact]
    public async Task CreatorUserDisabled_NextRequestIs401TokenRevoked()
    {
        await using var world = await StartAsync();
        var member = await CreateMemberTokenAsync(world);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, member.Token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        await _fixture.ExecuteAsync(
            _database,
            $"update public.\"user\" set status = 'disabled' where id = '{member.User:D}'");

        var refused = await GetAsTokenAsync(world, path, member.Token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_revoked");
    }

    /// <summary>A suspended or deleted project or organization answers 401 <c>token_revoked</c>.</summary>
    [Theory]
    [InlineData("project", "suspended")]
    [InlineData("project", "deleted")]
    [InlineData("organization", "suspended")]
    [InlineData("organization", "deleted")]
    public async Task ProjectOrOrganizationNotActive_NextRequestIs401TokenRevoked(string target, string status)
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);
        var path = $"/v1/projects/{world.Project:D}/runs";
        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);

        var sql = target == "project"
            ? $"update public.project set status = '{status}' where id = '{world.Project:D}' and org_id = '{world.Org:D}'"
            : $"update public.organization set status = '{status}' where id = '{world.Org:D}'";
        await _fixture.ExecuteAsync(_database, sql);

        var refused = await GetAsTokenAsync(world, path, token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_revoked");
    }

    /// <summary>A denied code written into the stored permissions is stripped before evaluation.</summary>
    [Fact]
    public async Task DenySet_StoredDeniedCode_IsNotHeldOnUse()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);
        await _fixture.ExecuteAsync(
            _database,
            $"""
            set session_replication_role = replica;
            update public.api_token
               set permissions = array['run:read', 'api_token:read']
             where id = '{token.Id:D}' and org_id = '{world.Org:D}';
            set session_replication_role = origin;
            """);

        var positive = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        positive.Status.ShouldBe(HttpStatusCode.OK, positive.ErrorMessage);

        var refused = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/api-tokens", token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("permission_denied");
    }
}
