using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// Migration 0158 stops before changing anything when a support_grant row names an operator outside
/// platform_operator, and applying it twice on a clean database changes nothing the second time.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class SupportAccessMigrationTests
{
    private const string AccessFile = "0158_identity_operator_support_access.sql";

    private readonly PostgresMigratorFixture _fixture;

    public SupportAccessMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task UnmatchedSupportGrantRow_Stops0158_AndChangesNothing()
    {
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, AccessFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);

        var org = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var grant = Guid.CreateVersion7();
        await SeedAsync(database, $"""
            insert into public.organization (id, name, slug) values ('{org}', 'Orphan', 'orphan-{org:N}');
            insert into public."user" (id, email) values ('{user}', 'user-{user:N}@example.test');
            insert into public.support_grant (id, org_id, operator_user_id, scopes, reason, expires_at)
            values ('{grant}', '{org}', '{user}', array['case:read'], 'existing request', now() + interval '1 hour');
            """);

        var before = await SnapshotAsync(database);
        migrations.CopyReal(AccessFile);
        var refused = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));

        refused.ExitCode.ShouldBe(MigratorExitCodes.MigrationFailed);
        refused.Transcript.ShouldContain("0158 stopped: 1 support_grant row(s)");
        (await SnapshotAsync(database)).ShouldBe(before, "the failed file rolled back every change");
        (await _fixture.ScalarAsync<long>(database,
            $"select count(*) from public.support_grant where id = '{grant}'")).ShouldBe(1L);
    }

    [Fact]
    public async Task CleanDatabase_Applies0158_AndSecondApplyChangesNothing()
    {
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, AccessFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);

        var org = Guid.CreateVersion7();
        var op = Guid.CreateVersion7();
        var grant = Guid.CreateVersion7();
        await SeedAsync(database, $"""
            insert into public.organization (id, name, slug) values ('{org}', 'Clean', 'clean-{org:N}');
            insert into public.platform_operator (id, issuer, subject)
            values ('{op}', 'https://accounts.google.com', 'op-{op:N}');
            insert into public.support_grant (id, org_id, operator_user_id, scopes, reason, expires_at)
            values ('{grant}', '{org}', '{op}', array['case:read'], 'existing request', now() + interval '1 hour');
            """);

        migrations.CopyReal(AccessFile);
        var applied = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([AccessFile]);

        (await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_attribute
             where attrelid = 'public.support_grant'::regclass and attname in ('request_key', 'request_hash')
               and not attisdropped
            """)).ShouldBe(2L);
        (await _fixture.ScalarAsync<string>(database, """
            select pg_catalog.pg_get_constraintdef(oid) from pg_catalog.pg_constraint
             where conname = 'support_grant_operator_fk'
            """)).ShouldContain("platform_operator");
        (await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_proc p join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate' and p.proname = 'resolve_active_grant'
            """)).ShouldBe(0L);
        (await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_proc p join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate' and p.proname = 'operator_grant_lookup'
            """)).ShouldBe(1L);
        (await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_trigger
             where tgname = 'support_grant_separation_guard'
               and tgrelid = 'public.support_grant'::regclass and not tgisinternal
            """)).ShouldBe(1L);
        (await _fixture.ScalarAsync<long>(database,
            $"select count(*) from public.support_grant where id = '{grant}'")).ShouldBe(1L);

        var snapshot = await CatalogSnapshotAsync(database);
        var again = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
        again.ExitCode.ShouldBe(MigratorExitCodes.Success, again.Transcript);
        again.Result.AppliedNow.ShouldBeEmpty();
        (await CatalogSnapshotAsync(database)).ShouldBe(snapshot, "the second apply wrote nothing");
    }

    private async Task SeedAsync(string database, string sql)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await using var command = connection.CreateCommand();
        command.CommandText = "set session_replication_role = replica; " + sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> SnapshotAsync(string database)
    {
        var columns = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_attribute
             where attrelid = 'public.support_grant'::regclass and attname in ('request_key', 'request_hash')
               and not attisdropped
            """);
        var fk = await _fixture.ScalarAsync<string>(database, """
            select pg_catalog.pg_get_constraintdef(oid) from pg_catalog.pg_constraint
             where conname = 'support_grant_operator_fk'
            """);
        var lookup = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_proc p join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
               and p.proname in ('resolve_active_grant', 'operator_grant_lookup', 'support_grant_file')
            """);
        var trigger = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_trigger
             where tgname = 'support_grant_separation_guard'
               and tgrelid = 'public.support_grant'::regclass and not tgisinternal
            """);
        var journal = await _fixture.ScalarAsync<long>(database, "select count(*) from public.schema_migration");
        return $"{columns}|{fk}|{lookup}|{trigger}|{journal}";
    }

    private async Task<string> CatalogSnapshotAsync(string database)
    {
        var functions = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_proc p join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where n.nspname = 'evidgate'
            """);
        var columns = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_attribute
             where attrelid = 'public.support_grant'::regclass and attnum > 0 and not attisdropped
            """);
        var triggers = await _fixture.ScalarAsync<long>(database, """
            select count(*) from pg_catalog.pg_trigger
             where tgrelid = 'public.support_grant'::regclass and not tgisinternal
            """);
        var journal = await _fixture.ScalarAsync<long>(database, "select count(*) from public.schema_migration");
        return $"{functions}|{columns}|{triggers}|{journal}";
    }
}
