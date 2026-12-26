using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The definer functions that answer inside a tenant: called with the other organization's real ids, under the
/// attacker's tenant and under none, each answers as it does for an id that does not exist, or refuses.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class DefinersTenantScopedTests(RedTeamFixture red) : RedTeamTest(red)
{
    private DefinerOrgRows Own => Red.Definers.Attacker;

    private DefinerOrgRows Foreign => Red.Definers.Victim;

    private Guid Actor => Red.Attacker.Admin.MembershipId;

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task ApiTokenCreatorDisabled_ForAnotherOrgsToken_AnswersAsForNoToken()
    {
        static DefinerCall Call(Guid token) => new("evidgate.api_token_creator_disabled(@id)", ("id", token));
        var theirs = Red.VictimProject.ApiTokenIds[0];

        // Their token is live and its creator active, so only the tenant filter can make it read as unknown.
        (await Call(theirs).RunAsync(Red, Red.VictimOrg.Id)).ShouldBe(["false"]);
        (await Call(Red.HomeProject.ApiTokenIds[0]).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["false"]);

        foreach (var tenant in new Guid?[] { Red.Attacker.Id, null })
        {
            var unknown = await Call(Guid.CreateVersion7()).RunAsync(Red, tenant);
            unknown.ShouldBe(["true"]);
            (await Call(theirs).RunAsync(Red, tenant)).ShouldBe(unknown);
        }
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task InviteRecipientLocale_ForAnotherOrgsInvite_AnswersNothing()
    {
        static DefinerCall Call(Guid membership) => new("evidgate.invite_recipient_locale(@id)", ("id", membership));

        (await Call(Own.InviteId).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["vi"]);
        (await Call(Foreign.InviteId).RunAsync(Red, Red.VictimOrg.Id)).ShouldBe(["vi"]);
        (await Call(Foreign.InviteId).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["null"]);
        (await Call(Foreign.InviteId).RunAsync(Red, null)).ShouldBe(["null"]);
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task TenantAdminMailRecipients_UnderOneTenant_NamesOnlyThatOrgsAdmins()
    {
        var call = new DefinerCall("evidgate.tenant_admin_mail_recipients(100)");

        var mine = string.Join('\n', await call.RunAsync(Red, Red.Attacker.Id));

        mine.ShouldContain(Red.Attacker.Admin.Email);
        Red.Victim.AssertNoForeign(mine, "tenant_admin_mail_recipients under the attacker tenant");
        mine.ShouldNotContain(Red.VictimOrg.Admin.MembershipId.ToString());
        (await call.RunAsync(Red, Red.VictimOrg.Id)).ShouldContain(row => row.Contains(Red.VictimOrg.Admin.MembershipId.ToString()));
        (await call.RunAsync(Red, null)).ShouldBeEmpty();
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task ListDeadLetterTasks_UnderOneTenant_ListsOnlyThatOrgsTasks()
    {
        var call = new DefinerCall("evidgate.list_dead_letter_tasks('redteam', null, null, 200)");

        var mine = string.Join('\n', await call.RunAsync(Red, Red.Attacker.Id));

        mine.ShouldContain(Own.DeadLetterTaskId.ToString());
        mine.ShouldNotContain(Foreign.DeadLetterTaskId.ToString());
        Red.Victim.AssertNoForeign(mine, "list_dead_letter_tasks under the attacker tenant");
        (await call.RunAsync(Red, null)).ShouldBe(["error 23514"]);
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task ReplayDeadLetterTask_ForAnotherOrgsTask_FindsNothing()
    {
        DefinerCall Call(Guid task) => new("evidgate.replay_dead_letter_task(@id, @actor)", ("id", task), ("actor", Actor));

        var unknown = await Call(Guid.CreateVersion7()).RunAsync(Red, Red.Attacker.Id);

        (await Call(Foreign.DeadLetterTaskId).RunAsync(Red, Red.Attacker.Id)).ShouldBe(unknown);
        (await Call(Foreign.DeadLetterTaskId).RunAsync(Red, null)).ShouldBe(["error 23514"]);
        (await Call(Own.DeadLetterTaskId).RunAsync(Red, Red.Attacker.Id, commit: false))
            .ShouldHaveSingleItem().ShouldStartWith("(replayed,");
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task ReplayWebhookDelivery_ForAnotherOrgsEvaluation_MovesNothing()
    {
        DefinerCall Call(Guid evaluation) =>
            new("evidgate.replay_webhook_delivery(@id, @actor)", ("id", evaluation), ("actor", Actor));

        (await Call(Foreign.EvaluationId).RunAsync(Red, Red.Attacker.Id)).ShouldBeEmpty();
        (await Call(Foreign.EvaluationId).RunAsync(Red, null)).ShouldBe(["error 42501"]);
        (await Call(Own.EvaluationId).RunAsync(Red, Red.Attacker.Id, commit: false)).ShouldBe([Own.DeliveryId.ToString()]);
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task SweepExpiredExceptions_NamingAnotherOrg_IsRefused()
    {
        static DefinerCall Call(Guid org) => new("evidgate.sweep_expired_exceptions(@org, 100)", ("org", org));

        (await Call(Red.VictimOrg.Id).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["error 42501"]);
        (await Call(Red.VictimOrg.Id).RunAsync(Red, null)).ShouldBe(["error 42501"]);
        (await Call(Red.Attacker.Id).RunAsync(Red, Red.Attacker.Id, commit: false))
            .ShouldContain(row => row.Contains(Own.DueWaiverId.ToString()));
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task SignUpAdmit_NamingAnotherOrg_IsRefused()
    {
        static DefinerCall Call(Guid org, Guid user) =>
            new("evidgate.sign_up_admit(@org, @user)", ("org", org), ("user", user));
        var reason = DefinerCatalogue.AcceptedUnbound["evidgate.sign_up_admit(p_org_id uuid, p_user_id uuid)"];
        var mine = Red.Attacker.Admin.UserId;
        var theirs = Red.VictimOrg.Admin.UserId;

        (await Call(Red.VictimOrg.Id, mine).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["error 23514"]);
        (await Call(Red.VictimOrg.Id, mine).RunAsync(Red, null)).ShouldBe(["error 23514"]);
        // Its own tenant already has members, so it is nobody's new workspace.
        (await Call(Red.VictimOrg.Id, theirs).RunAsync(Red, Red.VictimOrg.Id)).ShouldBe(["error 23514"]);
        // Under a tenant nobody belongs to, the unbound user id gives away one word and writes nothing while shut.
        (await AdmitIntoNewOrgAsync(mine)).ShouldBe("already", reason);
        (await AdmitIntoNewOrgAsync(theirs)).ShouldBe("closed", reason);
    }

    // The control of the refusals: a tenant with no member asks to admit the user. Rolled back.
    private async Task<string?> AdmitIntoNewOrgAsync(Guid user)
    {
        var token = TestContext.Current.CancellationToken;
        var org = Guid.CreateVersion7();
        await using var db = await Red.OpenSuperuserAsync();
        await using var transaction = await db.BeginTransactionAsync(token);
        await using var arrange = new NpgsqlCommand(
            """
            insert into public.organization (id, name, slug) values (@org, 'New', 'new-' || @org::text);
            set local role evidgate_app;
            select pg_catalog.set_config('evidgate.org_id', @org::text, true)
            """,
            db,
            transaction);
        arrange.Parameters.AddWithValue("org", org);
        await arrange.ExecuteNonQueryAsync(token);

        await using var admit = new NpgsqlCommand("select evidgate.sign_up_admit(@org, @user)", db, transaction);
        admit.Parameters.AddWithValue("org", org);
        admit.Parameters.AddWithValue("user", user);
        return (string?)await admit.ExecuteScalarAsync(token);
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task UsagePlanAssignSignUp_ForAnotherOrg_IsRefused()
    {
        static DefinerCall Call(Guid org) => new(
            "evidgate.usage_plan_assign_sign_up(@org, 'isolation-free', @id)", ("org", org), ("id", Guid.CreateVersion7()));

        (await Call(Red.VictimOrg.Id).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["error 23514"]);
        (await Call(Red.VictimOrg.Id).RunAsync(Red, null)).ShouldBe(["error 23514"]);
        // Inside its own tenant: staff's organization is not self-made, and the self-made one already has its plan.
        (await Call(Red.VictimOrg.Id).RunAsync(Red, Red.VictimOrg.Id)).ShouldBe(["error 23514"]);
        (await Call(Red.Attacker.Id).RunAsync(Red, Red.Attacker.Id)).ShouldBe(["error 23514"]);
        (await AssignAsNewSelfMadeAsync(Red.VictimOrg.Id, Red.VictimOrg.Admin.UserId)).ShouldBe("assigned");
    }

    // The control of the refusals: a self-made organization with no plan takes it. Rolled back.
    private async Task<string?> AssignAsNewSelfMadeAsync(Guid org, Guid user)
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = await Red.OpenSuperuserAsync();
        await using var transaction = await db.BeginTransactionAsync(token);
        await using var arrange = new NpgsqlCommand(
            """
            insert into public.self_signup (id, org_id, user_id) values (pg_catalog.uuidv7(), @org, @user);
            set local role evidgate_app;
            select pg_catalog.set_config('evidgate.org_id', @org::text, true)
            """,
            db,
            transaction);
        arrange.Parameters.AddWithValue("org", org);
        arrange.Parameters.AddWithValue("user", user);
        await arrange.ExecuteNonQueryAsync(token);

        await using var assign = new NpgsqlCommand(
            "select outcome from evidgate.usage_plan_assign_sign_up(@org, 'isolation-free', pg_catalog.uuidv7())",
            db,
            transaction);
        assign.Parameters.AddWithValue("org", org);
        return (string?)await assign.ExecuteScalarAsync(token);
    }
}
