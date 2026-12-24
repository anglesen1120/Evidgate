using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task Approve_ReplaySameKeyAndAnotherKey_StoreOneRevisionAndOneAudit()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "replay");
        var key = NewKey();

        var first = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var revisionId = first.Id("revision_id");

        var sameKey = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: key);
        sameKey.Status.ShouldBe(HttpStatusCode.Created, "the stored response of the first approval is replayed verbatim");
        sameKey.Body.GetRawText().ShouldBe(first.Body.GetRawText());

        var otherKey = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: NewKey());
        otherKey.Status.ShouldBe(HttpStatusCode.OK, otherKey.ErrorMessage);
        otherKey.Id("revision_id").ShouldBe(revisionId);
        otherKey.Id("approved_by").ShouldBe(first.Id("approved_by"));
        otherKey.Text("lint_state").ShouldBe("unavailable");

        (await CountAsync(world, "script_revision", $"script_id = '{script.ScriptId:D}'")).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(1);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("draft");
    }

    [Fact]
    public async Task Approve_TwoParallelApprovalsByTwoMembers_StoreOneRevisionAndOneAudit()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "parallel");
        var firstUser = await AddMemberAsync(world, "test_maintainer");
        var secondUser = await AddMemberAsync(world, "test_maintainer");

        var first = ApproveAsync(
            world, script.ScriptId, script.ContentHash, key: NewKey(),
            caller: TenancyApiFactory.Resolved(user: firstUser, orgHeader: world.Org));
        var second = ApproveAsync(
            world, script.ScriptId, script.ContentHash, key: NewKey(),
            caller: TenancyApiFactory.Resolved(user: secondUser, orgHeader: world.Org));
        var answers = await Task.WhenAll(first, second);

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.Created || answer.Status == HttpStatusCode.OK);
        answers.Count(answer => answer.Status == HttpStatusCode.Created).ShouldBe(1);
        answers.Select(answer => answer.Id("revision_id")).Distinct().Count().ShouldBe(1);

        var revisionId = answers[0].Id("revision_id");
        (await CountAsync(world, "script_revision", $"id = '{revisionId:D}'")).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(1);

        var winner = answers.Single(answer => answer.Status == HttpStatusCode.Created);
        var stored = await StoredRevisionAsync(world, script.ScriptId);
        stored.Id.ShouldBe(revisionId);
        stored.ApprovedBy.ShouldBe(winner.Id("approved_by"));
        stored.ApprovedBy.ShouldBeOneOf(
            await MembershipIdAsync(world, firstUser),
            await MembershipIdAsync(world, secondUser));
    }

    /// <summary>Adds an active org member holding one built-in role, without a login.</summary>
    private async Task<Guid> AddMemberAsync(World world, string roleCode)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var role = await _fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.role where code = '{roleCode}' and org_id is null");

        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public."user" (id, email) values ('{user:D}', 'm-{user:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership:D}', '{world.Org:D}', '{user:D}', 'm-{user:N}@example.test', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{membership:D}', '{role:D}');
            """);

        return user;
    }
}
