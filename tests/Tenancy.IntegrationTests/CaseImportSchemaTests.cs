using Evidgate.Modules.Catalog.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What the table itself refuses, whatever the application does: the guard trigger's transitions and the case
/// references, driven as the app role inside one tenant transaction per statement.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportSchemaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private const string Dismiss = "set state = 'mapped', resolved_at = now()";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts);

    [Fact]
    public async Task Decision_IsNeverUndone_AndABoundCaseNeverChanges()
    {
        await using var world = await StartAsync();
        var cases = await world.RegisterCasesAsync(("tests/a.py", "case-a"), ("tests/b.py", "case-b"));
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var id = (await world.RowsAsync()).Single().Id;

        await UpdateAsync(world, id, $"{Dismiss}, case_id = '{cases[0]:D}'");

        await RefusedAsync(world, id, "set state = 'unmapped', case_id = null, resolved_at = null", "case_import_transition");
        await RefusedAsync(world, id, $"set case_id = '{cases[1]:D}'", "case_import_transition");
        await RefusedAsync(world, id, "set case_id = null", "case_import_transition");
        (await world.RowsAsync()).Single().CaseId.ShouldBe(cases[0]);
    }

    [Fact]
    public async Task Conflict_EndsOnlyInADecision()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var id = (await world.RowsAsync()).Single().Id;

        await UpdateAsync(world, id, "set state = 'conflicted'");

        await RefusedAsync(world, id, "set state = 'unmapped'", "case_import_transition");
        await UpdateAsync(world, id, Dismiss);
        (await world.RowsAsync()).Single().State.ShouldBe("mapped");
    }

    [Fact]
    public async Task CaseReferences_StayInTheRowsProjectAndTenant()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var id = (await world.RowsAsync()).Single().Id;
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sib"));
        var siblingCase = (await world.RegisterCasesInAsync(world.Org, sibling, ("tests/s.py", "sib")))[0];
        var rival = Guid.CreateVersion7();
        var rivalOrg = await CreateOrgAsync(world.Client, rival, Unique.Slug("rival"));
        var rivalProject = await CreateProjectAsync(world.Client, rival, rivalOrg, Unique.Slug("theirs"));
        var foreignCase = (await world.RegisterCasesInAsync(rivalOrg, rivalProject, ("tests/f.py", "foreign")))[0];

        await RefusedAsync(world, id, $"set proposed_case_id = '{siblingCase:D}'", "cross_project_reference");
        await RefusedAsync(world, id, $"{Dismiss}, case_id = '{siblingCase:D}'", "cross_project_reference");
        var foreign = await Should.ThrowAsync<PostgresException>(
            () => UpdateAsync(world, id, $"{Dismiss}, case_id = '{foreignCase:D}'"));
        foreign.ConstraintName.ShouldBe("case_import_identity_case_fk");
    }

    [Fact]
    public async Task Key_NeverChanges_AndAnIdentityIsCreatedUnmapped()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"));
        var id = (await world.RowsAsync()).Single().Id;

        // The app role holds no grant on the key columns, so only a superuser reaches the guard behind it.
        var denied = await Should.ThrowAsync<PostgresException>(() => UpdateAsync(world, id, "set display_name = 'other'"));
        denied.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        var immutable = await Should.ThrowAsync<PostgresException>(() => world.Fixture.ExecuteAsync(
            world.Database,
            $"update public.case_import_identity set display_name = 'other' where id = '{id:D}'"));
        immutable.MessageText.ShouldStartWith("case_import_immutable");

        var born = await Should.ThrowAsync<PostgresException>(() => ExecuteAsAppAsync(
            world,
            "insert into public.case_import_identity (id, org_id, project_id, producer_id, suite_key, name_hash, display_name, state, resolved_at) "
            + $"values (gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'jest-json', '', 'sha256:{new string('b', 64)}', 'born', 'mapped', now())"));
        born.MessageText.ShouldStartWith("case_import_transition");
    }

    private static async Task RefusedAsync(CaseImportWorld world, Guid id, string change, string reason)
    {
        var refusal = await Should.ThrowAsync<PostgresException>(() => UpdateAsync(world, id, change));

        refusal.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refusal.MessageText.ShouldStartWith(reason);
    }

    private static Task UpdateAsync(CaseImportWorld world, Guid id, string change) =>
        ExecuteAsAppAsync(world, $"update public.case_import_identity {change} where id = '{id:D}'");

    private static async Task ExecuteAsAppAsync(CaseImportWorld world, string sql)
    {
        await using var connection = new NpgsqlConnection(world.Fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var scope = new NpgsqlCommand($"select set_config('evidgate.org_id', '{world.Org:D}', true)", connection, transaction))
        {
            await scope.ExecuteScalarAsync(Token);
        }

        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            (await command.ExecuteNonQueryAsync(Token)).ShouldBe(1);
        }

        await transaction.CommitAsync(Token);
    }
}
