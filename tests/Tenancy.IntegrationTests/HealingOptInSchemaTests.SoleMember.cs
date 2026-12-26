using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingOptInSchemaTests
{
    private static Task<int> ApproveRowAsync(TenantScope scope, Guid id, Guid approver, string mode) =>
        scope.ExecuteAsync(
            """
            update public.healing_optin
               set state = 'active', approved_by = @approver, approved_at = now(),
                   test_data_only_acknowledged = true, mode = @mode
             where id = @id
            """,
            ("id", id), ("approver", approver), ("mode", mode));

    private async Task<(Guid Id, Guid Requester)> RequestByAsync(World world)
    {
        var id = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        await using var app = await TenantScope.BeginAsync(App(world), world.OrgA);
        await InsertRequestAsync(app, world.OrgA, id, requester, "mock");
        await app.CommitAsync();
        return (id, requester);
    }

    [Theory]
    [InlineData("two_person", true)]
    [InlineData("sole_member", false)]
    [InlineData("unknown", false)]
    public async Task Mode_Check_Refuses_The_Wrong_Pairing_Of_Persons(string mode, bool samePerson)
    {
        var world = await SeedAsync();
        var (id, requester) = await RequestByAsync(world);

        await using var app = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await Should.ThrowAsync<PostgresException>(
            () => ApproveRowAsync(app, id, samePerson ? requester : Guid.CreateVersion7(), mode));

        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Sole_Member_Mode_Is_Only_Ever_An_Approval()
    {
        var world = await SeedAsync();

        await using var owner = await TenantScope.BeginAsync(Owner(world));
        var error = await owner.CaptureErrorAsync(
            """
            insert into public.healing_optin (id, org_id, provider, scope, requested_by, requested_expires_at, mode)
            values (@id, @org_id, 'mock', '{"all": true}'::jsonb, @requested_by, now() + interval '1 hour',
                    'sole_member')
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("requested_by", Guid.CreateVersion7()));

        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task The_Mode_Of_An_Active_Consent_Cannot_Change()
    {
        var world = await SeedAsync();
        var (id, requester) = await RequestByAsync(world);
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            (await ApproveRowAsync(app, id, requester, "sole_member")).ShouldBe(1);
            await app.CommitAsync();
        }

        await using var revoker = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await revoker.CaptureErrorAsync(
            """
            update public.healing_optin
               set state = 'revoked', revoked_by = @actor, revoked_at = now(), revoke_reason = 'x', mode = 'two_person'
             where id = @id
            """,
            ("id", id), ("actor", requester));

        error.SqlState.ShouldBe("23514");
        error.MessageText.ShouldContain("approval of an active consent cannot change");
    }
}
