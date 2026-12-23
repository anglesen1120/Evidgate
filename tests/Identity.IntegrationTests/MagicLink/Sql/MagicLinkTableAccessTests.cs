using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// Migration 0167's table posture: <c>public.magic_link_challenge</c> and <c>public.magic_link_throttle</c> are
/// pre-tenant platform tables with every privilege revoked from the runtime roles, so the app role can neither
/// read a challenge or a throttle window directly nor forge one; both are reached only through the definers.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkTableAccessTests : MagicLinkSqlTestBase
{
    public MagicLinkTableAccessTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>As the app role, SELECT, INSERT, UPDATE and DELETE on both tables are refused with 42501.</summary>
    [Fact]
    public async Task App_Role_Cannot_Read_Or_Write_Either_Table()
    {
        var user = await SeedUserAsync(NewAddress("table"));
        var hash = FreshHash();

        var tables = new[]
        {
            (Table: "public.magic_link_challenge", Column: "failed_attempts"),
            (Table: "public.magic_link_throttle", Column: "attempts"),
        };
        foreach (var (table, column) in tables)
        {
            var select = await AppRefusalAsync($"select count(*) from {table}");
            select.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: evidgate_app holds no SELECT");

            var delete = await AppRefusalAsync($"delete from {table}");
            delete.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: evidgate_app holds no DELETE");

            var update = await AppRefusalAsync($"update {table} set {column} = {column} where false");
            update.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: evidgate_app holds no UPDATE");
        }

        var challengeInsert = await AppRefusalAsync(
            """
            insert into public.magic_link_challenge
                (id, user_id, token_hmac, browser_hmac, pepper_version, expires_at)
            values (@id, @user_id, @token_hmac, @browser_hmac, 1, now() + interval '5 minutes')
            """,
            ("id", Guid.CreateVersion7()),
            ("user_id", user),
            ("token_hmac", hash),
            ("browser_hmac", FreshHash()));
        challengeInsert.SqlState.ShouldBe(
            PostgresErrorCodes.InsufficientPrivilege, "evidgate_app holds no INSERT on public.magic_link_challenge");

        var throttleInsert = await AppRefusalAsync(
            "insert into public.magic_link_throttle (email_hmac, window_started_at, attempts) values (@h, now(), 1)",
            ("h", hash));
        throttleInsert.SqlState.ShouldBe(
            PostgresErrorCodes.InsufficientPrivilege, "evidgate_app holds no INSERT on public.magic_link_throttle");
    }

    /// <summary>
    /// The catalogue agrees for every runtime role: no table privilege on either table, and the app role's only
    /// path in is EXECUTE on the two resolvers while the sweep role alone may call the cleanup function.
    /// </summary>
    [Fact]
    public async Task Runtime_Roles_Hold_No_Table_Privilege_And_Only_The_Sweep_Role_May_Clean_Up()
    {
        foreach (var table in new[] { "public.magic_link_challenge", "public.magic_link_throttle" })
        {
            foreach (var role in new[] { "evidgate_app", "evidgate_operator", "evidgate_worker_sched" })
            {
                foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE" })
                {
                    var held = await OwnerScalarAsync<bool>(
                        "select has_table_privilege(@role, @table, @privilege)",
                        ("role", role),
                        ("table", table),
                        ("privilege", privilege));
                    held.ShouldBeFalse($"{role} must hold no {privilege} on {table}");
                }
            }
        }

        (await OwnerScalarAsync<bool>(
            "select has_function_privilege('evidgate_worker_sched', "
            + "'evidgate.magic_link_cleanup(integer)', 'EXECUTE')"))
            .ShouldBeTrue();
        foreach (var role in new[] { "evidgate_app", "evidgate_operator" })
        {
            (await OwnerScalarAsync<bool>(
                "select has_function_privilege(@role, 'evidgate.magic_link_cleanup(integer)', 'EXECUTE')",
                ("role", role)))
                .ShouldBeFalse($"{role} must not run the magic-link cleanup");
        }
    }
}
