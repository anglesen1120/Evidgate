using System.Globalization;
using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0161_identity_login_providers.sql</c> over a database that still holds GitHub login identities:
/// only the GitHub identity rows go, users and memberships stay, the provider check refuses GitHub, and
/// a second run changes nothing. A number another lane still holds gets a throwaway placeholder, which keeps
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
        CopyMigrationsBelow(migrations);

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

    /// <summary>
    /// The Entra half of 0161: the provider check admits <c>entra</c>, the three named
    /// <c>organization.allowed_entra_tenant_ids</c> checks refuse the all-zero id, the personal-accounts
    /// tenant, a NULL element and 17 ids, the admission definer answers the tenant policy, the upsert
    /// function creates nothing for an unknown identity without an address, and a replay changes nothing.
    /// </summary>
    [Fact]
    public async Task Migration_AddsEntraTenantPolicyColumnChecksAndDefiners()
    {
        const string PolicyOrg = "01980000-0000-7000-8000-000000000301";
        const string PolicyUser = "01980000-0000-7000-8000-000000000302";
        const string PolicyTenant = "11111111-1111-4111-8111-111111111111";
        const string OtherTenant = "22222222-2222-4222-8222-222222222222";

        using var migrations = TempMigrations.Create();
        CopyMigrationsBelow(migrations);

        var database = await fixture.CreateDatabaseAsync();
        var owner = fixture.OwnerConnectionString(database);
        var before = MigratorHarness.Run(migrations.Path, owner);
        before.ExitCode.ShouldBe(MigratorExitCodes.Success, before.Transcript);

        migrations.CopyReal(FileName);
        var applied = MigratorHarness.Run(migrations.Path, owner);
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([FileName]);

        var cancellation = TestContext.Current.CancellationToken;
        await using (var connection = await fixture.OpenSuperuserAsync(database))
        {
            await PostgresMigratorFixture.ExecuteAsync(connection, $"""
                insert into public.organization (id, name, slug) values ('{PolicyOrg}', 'entra-policy', 'entra-policy');
                insert into public."user" (id, email, display_name) values ('{PolicyUser}', 'entra@example.com', 'Entra');
                insert into public.user_identity (id, user_id, provider, subject, email_at_provider)
                values (gen_random_uuid(), '{PolicyUser}', 'entra', 'tid:oid', 'entra@example.com');
                insert into public.membership (id, org_id, user_id, invited_email, status)
                values (gen_random_uuid(), '{PolicyOrg}', '{PolicyUser}', 'entra@example.com', 'active');
                """);

            // The provider check admits entra.
            await using (var transaction = await connection.BeginTransactionAsync(cancellation))
            {
                await using var entra = new NpgsqlCommand($"""
                    insert into public.user_identity (id, user_id, provider, subject)
                    values (gen_random_uuid(), '{PolicyUser}', 'entra', 'tid:another')
                    """, connection, transaction);
                (await entra.ExecuteNonQueryAsync(cancellation)).ShouldBe(1);
                await transaction.RollbackAsync(cancellation);
            }

            (await PostgresMigratorFixture.ScalarAsync<string>(
                connection,
                "select pg_get_constraintdef(oid) from pg_constraint where conname = 'user_identity_provider_check'"))
                .ShouldContain("entra");

            // Each named check refuses its value with 23514.
            var refused = new (string Value, string Constraint)[]
            {
                ("array['00000000-0000-0000-0000-000000000000']::uuid[]", "organization_entra_tenants_reserved_check"),
                ("array['9188040d-6c67-4c5b-b112-36a304b66dad']::uuid[]", "organization_entra_tenants_reserved_check"),
                ($"array[null, '{PolicyTenant}']::uuid[]", "organization_entra_tenants_null_element_check"),
                ("(select array_agg(gen_random_uuid()) from generate_series(1, 17))", "organization_entra_tenants_count_check"),
            };
            foreach (var (value, constraint) in refused)
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellation);
                await using var update = new NpgsqlCommand(
                    $"update public.organization set allowed_entra_tenant_ids = {value} where id = '{PolicyOrg}'",
                    connection,
                    transaction);
                var error = await Should.ThrowAsync<PostgresException>(() => update.ExecuteNonQueryAsync(cancellation));
                error.SqlState.ShouldBe("23514", value);
                error.ConstraintName.ShouldBe(constraint, value);
                await transaction.RollbackAsync(cancellation);
            }

            // Sixteen ids, an empty list and null are admitted.
            await using (var transaction = await connection.BeginTransactionAsync(cancellation))
            {
                await using var accepted = new NpgsqlCommand($"""
                    update public.organization
                       set allowed_entra_tenant_ids = (select array_agg(gen_random_uuid()) from generate_series(1, 16))
                     where id = '{PolicyOrg}';
                    """, connection, transaction);
                (await accepted.ExecuteNonQueryAsync(cancellation)).ShouldBe(1);
                await transaction.RollbackAsync(cancellation);
            }

            // The definer exists, pins search_path, is app-executable and closed to PUBLIC.
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                """
                select p.prosecdef
                   and p.proconfig @> array['search_path=""']
                   and has_function_privilege('evidgate_app', p.oid, 'execute')
                   and not exists (
                     select 1 from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                      where a.grantee = 0)
                  from pg_proc p
                  join pg_namespace n on n.oid = p.pronamespace
                 where n.nspname = 'evidgate_resolve'
                   and p.proname = 'entra_tenant_admits_user'
                   and pg_get_function_identity_arguments(p.oid) = 'p_user_id uuid, p_tenant_id uuid'
                """))
                .ShouldBeTrue("entra_tenant_admits_user is definer, search_path-pinned, app-executable, PUBLIC-closed");

            // The admission policy: no list admits nobody; listing the tenant admits; empty clears; other tenant refused.
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                $"select evidgate_resolve.entra_tenant_admits_user('{PolicyUser}', '{PolicyTenant}')"))
                .ShouldBeFalse("an organization with no tenant list does not list the tenant");

            await PostgresMigratorFixture.ExecuteAsync(connection, $"""
                update public.organization set allowed_entra_tenant_ids = array['{PolicyTenant}']::uuid[] where id = '{PolicyOrg}'
                """);
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                $"select evidgate_resolve.entra_tenant_admits_user('{PolicyUser}', '{PolicyTenant}')"))
                .ShouldBeTrue();
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                $"select evidgate_resolve.entra_tenant_admits_user('{PolicyUser}', '{OtherTenant}')"))
                .ShouldBeFalse("listing another tenant never helps");
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                $"select evidgate_resolve.entra_tenant_admits_user('{PolicyUser}', null)"))
                .ShouldBeFalse("a null tenant is never admitted");

            await PostgresMigratorFixture.ExecuteAsync(
                connection,
                $"update public.organization set allowed_entra_tenant_ids = '{{}}'::uuid[] where id = '{PolicyOrg}'");
            (await PostgresMigratorFixture.ScalarAsync<bool>(
                connection,
                $"select evidgate_resolve.entra_tenant_admits_user('{PolicyUser}', '{PolicyTenant}')"))
                .ShouldBeFalse("an empty list admits nobody");

            // The upsert: unknown identity with no address creates nothing; the known one still returns its row.
            (await PostgresMigratorFixture.ScalarAsync<long>(
                connection,
                "select count(*) from evidgate_resolve.login_upsert_identity("
                + "'entra', 'tid:no-address', null, 'Anonymous', gen_random_uuid(), gen_random_uuid())"))
                .ShouldBe(0L);
            (await PostgresMigratorFixture.ScalarAsync<long>(
                connection,
                "select count(*) from public.\"user\" where display_name = 'Anonymous'"))
                .ShouldBe(0L);
            (await PostgresMigratorFixture.ScalarAsync<long>(
                connection,
                "select count(*) from evidgate_resolve.login_upsert_identity("
                + "'entra', 'tid:oid', null, 'Entra', gen_random_uuid(), gen_random_uuid())"))
                .ShouldBe(1L);
        }

        // A replay changes nothing: no duplicate constraints, same columns.
        await using (var replayConnection = await fixture.OpenSuperuserAsync(database))
        {
            await using var transaction = await replayConnection.BeginTransactionAsync(cancellation);
            await using var replay = new NpgsqlCommand();
            replay.Connection = replayConnection;
            replay.Transaction = transaction;
            replay.CommandText = await File.ReadAllTextAsync(
                Path.Combine(PostgresMigratorFixture.RepoMigrationsPath, FileName), cancellation);
            await replay.ExecuteNonQueryAsync(cancellation);
            await transaction.CommitAsync(cancellation);
        }

        (await fixture.ScalarAsync<long>(
            database,
            """
            select count(*) from pg_constraint
             where conname in ('organization_entra_tenants_count_check',
                               'organization_entra_tenants_null_element_check',
                               'organization_entra_tenants_reserved_check')
            """))
            .ShouldBe(3L);

        var second = MigratorHarness.Run(migrations.Path, owner);
        second.ExitCode.ShouldBe(MigratorExitCodes.Success, second.Transcript);
        second.Result.AppliedNow.ShouldBeEmpty();
    }

    /// <summary>Every real migration below this one, with each number another lane still holds filled in.</summary>
    private static void CopyMigrationsBelow(TempMigrations migrations)
    {
        var earlier = PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, FileName) < 0)
            .ToArray();
        migrations.CopyReal(earlier);

        var taken = earlier.Select(name => name[..4]).ToHashSet(StringComparer.Ordinal);
        for (var number = 1; number < int.Parse(FileName[..4], CultureInfo.InvariantCulture); number++)
        {
            var prefix = number.ToString("D4", CultureInfo.InvariantCulture);
            if (!taken.Contains(prefix))
            {
                migrations.Add(prefix + "_placeholder.sql", "select 1;");
            }
        }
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
