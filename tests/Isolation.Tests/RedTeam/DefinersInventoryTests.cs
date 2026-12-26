using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>The catalog decides what exists; a function or view the application role gains fails here by name.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class DefinersInventoryTests(RedTeamFixture red) : RedTeamTest(red)
{
    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task DefinerFunctions_TheApplicationRoleMayRun_AreExactlyTheProbedOnes()
    {
        var live = await NamesAsync(
            """
            select n.nspname || '.' || p.proname || '(' || pg_catalog.pg_get_function_identity_arguments(p.oid) || ')'
              from pg_catalog.pg_proc p
              join pg_catalog.pg_namespace n on n.oid = p.pronamespace
             where p.prosecdef
               and n.nspname not in ('pg_catalog', 'information_schema')
               and pg_catalog.has_function_privilege('evidgate_app', p.oid, 'EXECUTE')
            """);

        string[] listed =
        [
            .. DefinerCatalogue.TenantScoped,
            .. DefinerCatalogue.OwnTest,
            .. DefinerProbes.All.Select(probe => probe.Signature),
        ];

        live.Except(listed, StringComparer.Ordinal).ShouldBeEmpty("a definer function the application role may run has no probe");
        listed.Except(live, StringComparer.Ordinal).ShouldBeEmpty("a listed function is no longer there for the application role");
        listed.Length.ShouldBe(live.Length, "a function is listed twice");
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task Views_TheApplicationRoleMayRead_AreExactlyTheProbedOnes()
    {
        var live = await NamesAsync(
            """
            select n.nspname || '.' || c.relname
              from pg_catalog.pg_class c
              join pg_catalog.pg_namespace n on n.oid = c.relnamespace
             where c.relkind in ('v', 'm', 'f')
               and n.nspname not in ('pg_catalog', 'information_schema')
               and pg_catalog.has_table_privilege('evidgate_app', c.oid, 'SELECT')
            """);

        live.Except(DefinerCatalogue.Views, StringComparer.Ordinal).ShouldBeEmpty("a view the application role may read has no probe");
        DefinerCatalogue.Views.Except(live, StringComparer.Ordinal).ShouldBeEmpty("a listed view is no longer readable");
    }

    private async Task<string[]> NamesAsync(string sql)
    {
        await using var db = await Red.OpenSuperuserAsync();
        await using var command = new Npgsql.NpgsqlCommand($"select array({sql})", db);
        return (string[])(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
