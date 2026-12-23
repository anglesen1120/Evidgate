using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0161_identity_login_providers.sql</c> over a database that still holds GitHub login identities:
/// only the GitHub identity rows go, users and memberships stay, the provider check refuses GitHub, and
/// a second run changes nothing. Numbers 0158-0160 belong to sibling lanes; throwaway placeholders keep
/// this test's temporary migration directory contiguous without adding files to <c>migrations/</c>.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class LoginProvidersRemovalMigrationTests(PostgresMigratorFixture fixture)
{
    private const string FileName = "0161_identity_login_providers.sql";
    private const string Org = "01980000-0000-7000-8000-000000000201";
    private const string GoogleOnlyUser = "01980000-0000-7000-8000-000000000202";
    private const string GithubOnlyUser = "01980000-0000-7000-8000-000000000203";
    private const string MixedUser = "01980000-0000-7000-8000-000000000204";
    private const string GoogleOnlyIdentity = "01980000-0000-7000-8000-000000000205";
    private const string GithubOnlyIdentity = "01980000-0000-7000-8000-000000000206";
    private const string MixedGoogleIdentity = "01980000-0000-7000-8000-000000000207";
    private const string MixedGithubIdentity = "01980000-0000-7000-8000-000000000208";
    private const string GoogleOnlyMembership = "01980000-0000-7000-8000-000000000209";
    private const string GithubOnlyMembership = "01980000-0000-7000-8000-000000000210";
    private const string MixedMembership = "01980000-0000-7000-8000-000000000211";

    [Fact]
    public async Task Migration_DeletesOnlyGithubIdentitiesAndRefusesGithubOnRerun()
    {
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames.Where(name => string.CompareOrdinal(name, FileName) < 0)]);
        foreach (var gap in new[] { "0158_placeholder", "0159_placeholder", "0160_placeholder" })
        {
            migrations.Add(gap + ".sql", "select 1;");
        }

        var database = await fixture.CreateDatabaseAsync();
        var owner = fixture.OwnerConnectionString(database);
        var before = MigratorHarness.Run(migrations.Path, owner);
        before.ExitCode.ShouldBe(MigratorExitCodes.Success, before.Transcript);

        await using (var connection = await fixture.OpenSuperuserAsync(database))
        {
            await SeedAsync(connection);
            (await IdentitiesAsync(connection)).ShouldNotBe("[]", "seeded precondition: identities exist");
        }

        var usersBefore = await UsersAndMembershipsAsync(database);
        migrations.CopyReal(FileName);

        var applied = MigratorHarness.Run(migrations.Path, owner);
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([FileName]);

        await AssertOnlyGithubIdentitiesDeletedAsync(database);
        (await UsersAndMembershipsAsync(database)).ShouldBe(usersBefore);
        await AssertGithubRefusedAndGoogleAcceptedAsync(database);
        var after = await IdentitiesAsync(database);

        var repeated = MigratorHarness.Run(migrations.Path, owner);
        repeated.ExitCode.ShouldBe(MigratorExitCodes.Success, repeated.Transcript);
        repeated.Result.AppliedNow.ShouldBeEmpty();

        var cancellation = TestContext.Current.CancellationToken;
        await using (var ownerConnection = new NpgsqlConnection(owner))
        {
            await ownerConnection.OpenAsync(cancellation);
            await using var transaction = await ownerConnection.BeginTransactionAsync(cancellation);
            await using var replay = ownerConnection.CreateCommand();
            replay.Transaction = transaction;
            replay.CommandText = await File.ReadAllTextAsync(
                Path.Combine(PostgresMigratorFixture.RepoMigrationsPath, FileName), cancellation);
            await replay.ExecuteNonQueryAsync(cancellation);
            await transaction.CommitAsync(cancellation);
        }

        (await IdentitiesAsync(database)).ShouldBe(after);
        (await UsersAndMembershipsAsync(database)).ShouldBe(usersBefore);
    }

    private static Task SeedAsync(NpgsqlConnection connection) => PostgresMigratorFixture.ExecuteAsync(connection, $"""
        insert into public.organization (id, name, slug) values ('{Org}', 'login-providers', 'login-providers');
        insert into public."user" (id, email, display_name) values
          ('{GoogleOnlyUser}', 'google-only@example.com', 'Google Only'),
          ('{GithubOnlyUser}', 'github-only@example.com', 'GitHub Only'),
          ('{MixedUser}', 'mixed@example.com', 'Mixed');
        insert into public.user_identity (id, user_id, provider, subject, email_at_provider) values
          ('{GoogleOnlyIdentity}', '{GoogleOnlyUser}', 'google', 'google-sub-1', 'google-only@example.com'),
          ('{GithubOnlyIdentity}', '{GithubOnlyUser}', 'github', '42', 'github-only@example.com'),
          ('{MixedGoogleIdentity}', '{MixedUser}', 'google', 'google-sub-2', 'mixed@example.com'),
          ('{MixedGithubIdentity}', '{MixedUser}', 'github', '43', 'mixed@example.com');
        insert into public.membership (id, org_id, user_id, invited_email, status) values
          ('{GoogleOnlyMembership}', '{Org}', '{GoogleOnlyUser}', 'google-only@example.com', 'active'),
          ('{GithubOnlyMembership}', '{Org}', '{GithubOnlyUser}', 'github-only@example.com', 'active'),
          ('{MixedMembership}', '{Org}', '{MixedUser}', 'mixed@example.com', 'active');
        """);

    private async Task AssertOnlyGithubIdentitiesDeletedAsync(string database)
    {
        var remaining = await fixture.ScalarAsync<long>(database, "select count(*) from public.user_identity");
        remaining.ShouldBe(2L);
        var idsMatch = await fixture.ScalarAsync<bool>(
            database,
            $"""
            select (select array_agg(id::text order by id::text) from public.user_identity)
                   = array['{GoogleOnlyIdentity}', '{MixedGoogleIdentity}']
            """);
        idsMatch.ShouldBeTrue();
        (await fixture.ScalarAsync<bool>(
            database,
            $"select not exists (select 1 from public.user_identity where provider = 'github')")).ShouldBeTrue();
        (await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.\"user\" where id in ('{GoogleOnlyUser}', '{GithubOnlyUser}', '{MixedUser}')")).ShouldBe(3L);
        (await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.membership where id in ('{GoogleOnlyMembership}', '{GithubOnlyMembership}', '{MixedMembership}')")).ShouldBe(3L);
    }

    private async Task AssertGithubRefusedAndGoogleAcceptedAsync(string database)
    {
        var definition = await fixture.ScalarAsync<string>(
            database,
            "select pg_get_constraintdef(oid) from pg_constraint where conname = 'user_identity_provider_check'");
        definition.ShouldNotContain("github");
        definition.ShouldContain("google");

        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = await fixture.OpenSuperuserAsync(database);
        await using (var transaction = await connection.BeginTransactionAsync(cancellation))
        {
            await using var refused = new NpgsqlCommand($"""
                insert into public.user_identity (id, user_id, provider, subject)
                values (gen_random_uuid(), '{GoogleOnlyUser}', 'github', 'refused-subject')
                """, connection, transaction);
            var error = await Should.ThrowAsync<PostgresException>(() => refused.ExecuteNonQueryAsync(cancellation));
            error.SqlState.ShouldBe("23514");
            error.ConstraintName.ShouldBe("user_identity_provider_check");
            await transaction.RollbackAsync(cancellation);
        }

        await using (var transaction = await connection.BeginTransactionAsync(cancellation))
        {
            await using var accepted = new NpgsqlCommand($"""
                insert into public.user_identity (id, user_id, provider, subject)
                values (gen_random_uuid(), '{GoogleOnlyUser}', 'google', 'accepted-subject')
                """, connection, transaction);
            (await accepted.ExecuteNonQueryAsync(cancellation)).ShouldBe(1);
            await transaction.RollbackAsync(cancellation);
        }
    }

    private async Task<string> IdentitiesAsync(string database)
    {
        await using var connection = await fixture.OpenSuperuserAsync(database);
        return await IdentitiesAsync(connection);
    }

    private static Task<string> IdentitiesAsync(NpgsqlConnection connection) =>
        PostgresMigratorFixture.ScalarAsync<string>(
            connection,
            """
            select coalesce(jsonb_agg(to_jsonb(r) order by r.id), '[]'::jsonb)::text
              from public.user_identity r
            """);

    private Task<string> UsersAndMembershipsAsync(string database) => fixture.ScalarAsync<string>(
        database,
        """
        select jsonb_build_object(
                 'users', (select coalesce(jsonb_agg(to_jsonb(u) order by u.id), '[]'::jsonb) from public."user" u),
                 'memberships', (select coalesce(jsonb_agg(to_jsonb(m) order by m.id), '[]'::jsonb) from public.membership m))::text
        """);
}
