using System.Globalization;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// <c>evidgate.api_token_creator_disabled</c> decides from the creator in the caller's organization and is executable by <c>evidgate_app</c> alone.
/// </summary>
[Collection(HarnessSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ApiTokenCreatorDisabledTests : HarnessTest
{
    private const string Signature = "evidgate.api_token_creator_disabled(uuid)";

    private const string Call = "select evidgate.api_token_creator_disabled(@id)";

    /// <summary>Binds the test to the shared harness fixture (container, migrations, Respawn).</summary>
    public ApiTokenCreatorDisabledTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>An active creator is not disabled: the control every other case departs from.</summary>
    [Fact]
    public async Task ActiveCreator_IsNotDisabled()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var token = await SeedTokenAsync(org, project);

        (await DisabledAsync(org, token.Id)).ShouldBeFalse("the creator's account is active");
    }

    /// <summary>
    /// Disabling the account flips the answer for the same token, and re-enabling it flips it back, so the
    /// function reads the account's current status on every call.
    /// </summary>
    [Fact]
    public async Task DisabledCreator_IsDisabled_UntilTheAccountIsActiveAgain()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var token = await SeedTokenAsync(org, project);
        (await DisabledAsync(org, token.Id)).ShouldBeFalse("control: the account starts active");

        await SetUserStatusAsync(token.UserId, "disabled");
        (await DisabledAsync(org, token.Id)).ShouldBeTrue("the creator's account is disabled");

        await SetUserStatusAsync(token.UserId, "active");
        (await DisabledAsync(org, token.Id)).ShouldBeFalse("the account is active again");
    }

    /// <summary>A token id no row carries counts as disabled, and the real token beside it does not.</summary>
    [Fact]
    public async Task UnknownTokenId_CountsAsDisabled()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var token = await SeedTokenAsync(org, project);

        (await DisabledAsync(org, Guid.CreateVersion7())).ShouldBeTrue("no such token");
        (await DisabledAsync(org, token.Id)).ShouldBeFalse("control: the real token answers false");
    }

    /// <summary>
    /// Another organization's token counts as disabled whatever its creator's state, so the function cannot be
    /// used to ask about an account outside the caller's organization; seen from its own organization the same
    /// token answers false.
    /// </summary>
    [Fact]
    public async Task AnotherOrgsToken_CountsAsDisabled()
    {
        var (firstOrg, firstProject) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (secondOrg, secondProject) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var first = await SeedTokenAsync(firstOrg, firstProject);
        var second = await SeedTokenAsync(secondOrg, secondProject);

        (await DisabledAsync(firstOrg, first.Id)).ShouldBeFalse("control: own token, active creator");
        (await DisabledAsync(secondOrg, first.Id)).ShouldBeTrue("the token belongs to another organization");
        (await DisabledAsync(firstOrg, second.Id)).ShouldBeTrue("the token belongs to another organization");
        (await DisabledAsync(secondOrg, second.Id)).ShouldBeFalse("control: own token, active creator");
    }

    /// <summary>A call with no tenant setting sees no organization, so even a real token counts as disabled.</summary>
    [Fact]
    public async Task WithoutATenantSetting_EveryTokenCountsAsDisabled()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var token = await SeedTokenAsync(org, project);

        await using var unscoped = await TenantScope.BeginAsync(Fixture.AppConnectionString);
        (await unscoped.ScalarAsync<bool>(Call, ("id", token.Id))).ShouldBeTrue("no organization is set");

        (await DisabledAsync(org, token.Id)).ShouldBeFalse("control: the same token under its own organization");
    }

    /// <summary>
    /// EXECUTE is the app role's alone: PUBLIC holds nothing and neither the operator nor the scheduler role can
    /// call it, because a definer reachable from outside the runtime path would be a second way to read
    /// <c>public."user"</c>.
    /// </summary>
    [Fact]
    public async Task Execute_IsGrantedToTheAppRoleAlone()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);

        (await ScalarAsync<long>(
            connection,
            "select count(*) from pg_catalog.pg_proc p cross join lateral "
            + "aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a "
            + "where p.oid = @signature::regprocedure and a.grantee = 0 and a.privilege_type = 'EXECUTE'",
            ("signature", Signature)))
            .ShouldBe(0L, "PUBLIC still has EXECUTE on the definer");

        (await ScalarAsync<bool>(
            connection,
            "select has_function_privilege('evidgate_app', @signature::regprocedure, 'execute')",
            ("signature", Signature)))
            .ShouldBeTrue("evidgate_app must be able to ask");

        foreach (var role in new[] { "evidgate_operator", "evidgate_worker_sched" })
        {
            (await ScalarAsync<bool>(
                connection,
                $"select has_function_privilege('{role}', @signature::regprocedure, 'execute')",
                ("signature", Signature)))
                .ShouldBeFalse($"{role} must not call the definer");
        }
    }

    /// <summary>The app role holds no read of the account table: the definer is its only way to the status.</summary>
    [Fact]
    public async Task AppRole_HasNoDirectReadOfTheAccountTable()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);

        (await ScalarAsync<bool>(
            connection,
            "select has_table_privilege('evidgate_app', 'public.\"user\"', 'select')"))
            .ShouldBeFalse("the definer exists because the app role cannot read public.\"user\"");
    }

    private static string NewPrefix() =>
        Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string sql,
        params (string Name, object Value)[] values)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>The definer's answer for <paramref name="tokenId"/> as the app role inside <paramref name="org"/>.</summary>
    private async Task<bool> DisabledAsync(Guid org, Guid tokenId)
    {
        await using var scope = await TenantScope.BeginAsync(Fixture.AppConnectionString, org);
        return await scope.ScalarAsync<bool>(Call, ("id", tokenId));
    }

    private Task<int> SetUserStatusAsync(Guid userId, string status) =>
        Fixture.SeedAsync(
            "update public.\"user\" set status = @status where id = @id",
            [("id", userId), ("status", status)],
            Token);

    /// <summary>Seeds an active account, its active membership in <paramref name="org"/> and a token that membership created.</summary>
    private async Task<SeededToken> SeedTokenAsync(Guid org, Guid project)
    {
        var userId = Guid.CreateVersion7();
        var membershipId = Guid.CreateVersion7();
        var tokenId = Guid.CreateVersion7();
        var email = $"creator-{userId:N}@example.test";

        await Fixture.SeedAsync(
            "insert into public.\"user\" (id, email) values (@id, @email)",
            [("id", userId), ("email", email)],
            Token);
        await Fixture.SeedAsync(
            """
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (@id, @org_id, @user_id, @email, 'active')
            """,
            [("id", membershipId), ("org_id", org), ("user_id", userId), ("email", email)],
            Token);
        await Fixture.SeedAsync(
            """
            insert into public.api_token
              (id, org_id, project_id, name, prefix, token_hmac, pepper_version, permissions,
               expires_at, created_by, created_at)
            values
              (@id, @org_id, @project_id, 'probe', @prefix, @hmac, 1, array['run:read'],
               @expires_at, @created_by, @created_at)
            """,
            [
                ("id", tokenId),
                ("org_id", org),
                ("project_id", project),
                ("prefix", NewPrefix()),
                ("hmac", new byte[32]),
                ("expires_at", DateTimeOffset.UtcNow.AddDays(30)),
                ("created_by", membershipId),
                ("created_at", DateTimeOffset.UtcNow.AddDays(-1)),
            ],
            Token);

        return new SeededToken(tokenId, userId);
    }

    private sealed record SeededToken(Guid Id, Guid UserId);
}
