using Npgsql;
using Shouldly;
using Xunit;
using static Persistence.IntegrationTests.PlatformSettingsTestSupport;

namespace Persistence.IntegrationTests;

/// <summary>The console switch definer and the sign-in age question as the real runtime roles.</summary>
public sealed partial class PlatformSettingsDefinerTests
{
    [Fact]
    public async Task Console_switch_definer_answers_sign_in_required_for_an_old_session_before_the_version_check()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        await using var auth = await OpenAsync(_fixture.OperatorAuthConnectionString(database));
        var operatorId = await AddOperatorAsync(owner);
        var old = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(20));
        var fresh = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1));
        var idle = await AddSessionAsync(owner, operatorId, TimeSpan.FromMinutes(1), live: false);

        (await ScalarAsync<bool>(auth, "select evidgate.operator_signed_in_recently(@hashes)", null, ("hashes", new[] { old })))
            .ShouldBeFalse("a sign-in older than fifteen minutes is not recent");
        (await ScalarAsync<bool>(auth, "select evidgate.operator_signed_in_recently(@hashes)", null, ("hashes", new[] { fresh })))
            .ShouldBeTrue();
        (await ScalarAsync<bool>(auth, "select evidgate.operator_signed_in_recently(@hashes)", null, ("hashes", new[] { idle })))
            .ShouldBeFalse("an idle-expired session is not a live sign-in");
        (await ScalarAsync<bool>(auth, "select evidgate.operator_signed_in_recently(@hashes)", null, ("hashes", new[] { Hash() })))
            .ShouldBeFalse("an unknown token hash is not a sign-in");
        (await ScalarAsync<bool>(auth, "select evidgate.operator_signed_in_recently(@hashes)", null, ("hashes", Array.Empty<byte[]>())))
            .ShouldBeFalse();

        var auditsBefore = await CountAsync(owner, "public.platform_operator_audit");

        (await SwitchAsync(auth, old, 0, "old-zero")).ShouldBe("sign_in_required");
        (await SwitchAsync(auth, old, 99, "old-wrong-version")).ShouldBe(
            "sign_in_required", "the age check runs before the version check");
        (await SwitchAsync(auth, fresh, 99, "fresh-wrong-version")).ShouldBe("stale");
        (await CountAsync(owner, "public.healing_switch")).ShouldBe(0, "a refused switch writes no row");
        (await CountAsync(owner, "public.platform_operator_audit")).ShouldBe(auditsBefore, "a refused switch audits nothing");

        (await SwitchAsync(auth, fresh, 0, "fresh-zero")).ShouldBe("set");
        (await CountAsync(owner, "public.healing_switch")).ShouldBe(1);
        (await CountAsync(owner, "public.platform_operator_audit", "action = 'healing.switch.console_set'")).ShouldBe(1);
        (await CountAsync(owner, "public.platform_operator_audit", "action = 'healing.switch.system_set'")).ShouldBe(1);
        (await CountAsync(owner, "public.platform_operator_audit")).ShouldBe(
            auditsBefore + 2, "a console write audits the switch row and the console act");
        (await ScalarAsync<string>(
                owner, "select mode || ':' || version::text from public.healing_switch where scope = 'system'", null))
            .ShouldBe("disabled:1");
    }

    [Fact]
    public async Task Sign_in_age_question_turns_at_fifteen_minutes()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        var operatorId = await AddOperatorAsync(owner);

        // The session guard refuses to move created_at, so the sessions are inserted already backdated. One
        // transaction keeps now() fixed for the insert and the question: a second of margin holds under load.
        // The owner asks because it owns the definer; the roles that may call it are pinned below.
        await using var transaction = await owner.BeginTransactionAsync(Token);
        var inside = await AddSessionAsync(
            owner, operatorId, new TimeSpan(0, 14, 59), transaction: transaction);
        var outside = await AddSessionAsync(
            owner, operatorId, new TimeSpan(0, 15, 1), transaction: transaction);

        (await ScalarAsync<bool>(
                owner, "select evidgate.operator_signed_in_recently(@hashes)", transaction, ("hashes", new[] { inside })))
            .ShouldBeTrue("a sign-in one second inside the fifteen minutes is recent");
        (await ScalarAsync<bool>(
                owner, "select evidgate.operator_signed_in_recently(@hashes)", transaction, ("hashes", new[] { outside })))
            .ShouldBeFalse("a sign-in one second past the fifteen minutes is not recent");

        // The console switch definer refuses at the same boundary before it reads the version; both calls
        // roll back with the transaction.
        (await ScalarAsync<string>(
                owner,
                "select outcome from evidgate.healing_switch_set_system_operator(@hashes, 'disabled', 'boundary', 0, 'boundary-outside')",
                transaction,
                ("hashes", new[] { outside })))
            .ShouldBe("sign_in_required");
        (await ScalarAsync<string>(
                owner,
                "select outcome from evidgate.healing_switch_set_system_operator(@hashes, 'disabled', 'boundary', 0, 'boundary-inside')",
                transaction,
                ("hashes", new[] { inside })))
            .ShouldBe("set");

        await transaction.RollbackAsync(Token);
    }

    [Fact]
    public async Task Sign_in_age_question_is_callable_only_by_the_operator_auth_role()
    {
        var database = await _fixture.CreateDatabaseAsync();
        await using var owner = await OpenAsync(_fixture.OwnerConnectionString(database));
        var grants = await ScalarAsync<string>(
            owner,
            """
            select pg_catalog.pg_get_userbyid(p.proowner) || '|' || p.prosecdef || '|'
                   || (p.proconfig @> array['search_path=""'])
              from pg_catalog.pg_proc p
             where p.oid = 'evidgate.operator_signed_in_recently(bytea[])'::regprocedure
            """,
            null);
        grants.ShouldBe("evidgate_owner|true|true", "the definer is owner-owned, security definer and pinned");
        foreach (var role in new[] { "evidgate_app", "evidgate_operator", "evidgate_worker", "evidgate_platform_operator" })
        {
            (await ScalarAsync<bool>(
                    owner, $"select has_function_privilege('{role}', 'evidgate.operator_signed_in_recently(bytea[])', 'execute')", null))
                .ShouldBeFalse($"{role} must not call the sign-in age question");
        }

        (await ScalarAsync<bool>(
                owner, "select has_function_privilege('evidgate_operator_auth', 'evidgate.operator_signed_in_recently(bytea[])', 'execute')", null))
            .ShouldBeTrue();
    }

    private static Task<string> SwitchAsync(NpgsqlConnection auth, byte[] hashes, int expectedVersion, string requestId) =>
        ScalarAsync<string>(
            auth,
            """
            select outcome
              from evidgate.healing_switch_set_system_operator(@hashes, 'disabled', 'console stop', @version, @request)
            """,
            null,
            ("hashes", new[] { hashes }),
            ("version", expectedVersion),
            ("request", requestId));
}
