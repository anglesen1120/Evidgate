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
}
