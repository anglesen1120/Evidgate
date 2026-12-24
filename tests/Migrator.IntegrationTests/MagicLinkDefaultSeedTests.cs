using System.Globalization;
using Evidgate.Migrator;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// The dev seed organization takes the published e-mail sign-in default like any other organization: the
/// setting in force when it is seeded, and true when nothing was ever published.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class MagicLinkDefaultSeedTests
{
    private readonly PostgresMigratorFixture _fixture;
    private readonly SeedDevTokenHarness _harness;

    public MagicLinkDefaultSeedTests(PostgresMigratorFixture fixture)
    {
        _fixture = fixture;
        _harness = new SeedDevTokenHarness(fixture);
    }

    [Fact]
    public async Task Seed_takes_true_when_no_platform_default_was_published()
    {
        var database = await _harness.MigratedDatabaseAsync();

        var seeded = SeedTenant(database);
        seeded.Code.ShouldBe(MigratorExitCodes.Success, seeded.Error);

        (await SeededFlagAsync(database)).ShouldBeTrue();
    }

    [Fact]
    public async Task Seed_copies_the_published_platform_default_false()
    {
        var database = await _harness.MigratedDatabaseAsync();
        await PublishDefaultFalseAsync(database);

        var seeded = SeedTenant(database);
        seeded.Code.ShouldBe(MigratorExitCodes.Success, seeded.Error);

        (await SeededFlagAsync(database)).ShouldBeFalse();
    }

    private (int Code, string Error) SeedTenant(string database)
    {
        var options = MigratorOptions.FromEnvironment(
            _harness.Variables(database, pepper: string.Empty, omitPepper: true));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = DevSeed.WriteTenant(options, output, error);
        return (code, error.ToString());
    }

    private async Task PublishDefaultFalseAsync(string database)
    {
        var revision = Guid.CreateVersion7();
        const string values = """{"fields":{"default_enabled":false},"secrets":{}}""";
        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await PostgresMigratorFixture.ExecuteAsync(
            connection,
            $"""
            insert into public.platform_setting_revision
              (id, group_name, seq, predecessor_id, schema_version, new_values, new_hash, actor_type, created_at)
            values
              ('{revision:D}', 'signin.magic_link', 1, null, 1, '{values}'::jsonb,
               'sha256:{new string('a', 64)}', 'system', now());
            insert into public.platform_setting_current (group_name, revision_id)
            values ('signin.magic_link', '{revision:D}');
            """);
    }

    private Task<bool> SeededFlagAsync(string database) =>
        _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{DevSeed.OrgId:D}'");
}
