using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// <c>run_repair</c> is a tenant table like every other module table — ENABLE and FORCE row level security, one
/// permissive policy that reaches only <c>evidgate_app</c> and carries the tenant predicate in both clauses, and the
/// migration role's own policy because FORCE binds the owner too. The generic <see cref="RlsIsolationTests"/>
/// discovery already probes the row-level behaviour of every tenant table; this suite pins the facts its discovery
/// cannot name for this table: the role the policy targets, the narrow write path the sweep holds, and the unique key
/// that makes one retry and one alert happen once per run.
/// </summary>
[Collection(HarnessSuite.Name)]
[Trait("Category", "Docker")]
public sealed class RunRepairPolicyTests : HarnessTest
{
    private const string Table = "public.run_repair";
    private const string OwnerRole = "evidgate_owner";
    private const string OperatorRole = "evidgate_operator";
    private const string SchedulerRole = "evidgate_worker_sched";

    public RunRepairPolicyTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>
    /// The table exists, carries <c>org_id</c>, has row level security enabled and forced, and holds the unique key
    /// over <c>(org_id, run_id, action)</c>: the key is the guard two racing sweeps meet on, so a migration that
    /// dropped it would let one run be retried or alerted twice.
    /// </summary>
    [Fact]
    public async Task RunRepair_ForcesRowLevelSecurityOnATenantTable()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);

        (await RlsTableCatalog.TableExistsAsync(connection, Table, Token)).ShouldBeTrue(
            $"{Table} is the durable repair marker the stuck-run sweep writes");

        var table = (await RlsTableCatalog.ReadTablesAsync(connection, Token))
            .Single(candidate => string.Equals(candidate.Name, Table, StringComparison.Ordinal));

        table.HasOrgId.ShouldBeTrue("the tenant of a repair marker is the run's org");
        table.RowLevelSecurityEnabled.ShouldBeTrue($"{Table} must enable row level security");
        table.RowLevelSecurityForced.ShouldBeTrue($"{Table} must force row level security (00 §5.4.1)");

        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*)
              from pg_constraint
             where conrelid = 'public.run_repair'::regclass
               and conname = 'run_repair_run_action_key'
               and contype = 'u'
               and pg_get_constraintdef(oid) like '%(org_id, run_id, action)%'
            """;
        ((long)(await command.ExecuteScalarAsync(Token))!).ShouldBe(
            1L,
            $"{Table} must keep the unique (org_id, run_id, action) key: the sweep's on-conflict-do-nothing insert relies on it to record an action once");
    }

    /// <summary>
    /// Exactly one policy reaches the runtime role, it governs every command, and both its clauses carry
    /// <c>org_id = evidgate.current_org_id()</c>; no policy reaches PUBLIC; and the owner has its own policy
    /// because FORCE binds it too.
    /// </summary>
    [Fact]
    public async Task RunRepair_AppPolicyCarriesTheTenantPredicateForTheApplicationRole()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);
        var policies = (await RlsTableCatalog.ReadPoliciesAsync(connection, Token))
            .Where(policy => string.Equals(policy.Table, Table, StringComparison.Ordinal))
            .ToList();

        policies.ShouldNotBeEmpty($"{Table} carries no policy at all, so RLS would deny every read and write");

        policies.ShouldNotContain(
            policy => policy.Roles.Contains(RlsTableCatalog.PublicRole, StringComparer.Ordinal),
            $"{Table} has a policy that reaches PUBLIC, which no tenant policy may do (D1)");

        var app = policies
            .Where(policy => policy.Roles.Contains(RlsTableCatalog.ApplicationRole, StringComparer.Ordinal))
            .ToList();
        app.Count.ShouldBe(1, $"{Table} must have exactly one policy for {RlsTableCatalog.ApplicationRole}");

        var policy = app[0];
        policy.Permissive.ShouldBeTrue("a restrictive policy only narrows the permissive ones");
        policy.IsAllCommands.ShouldBeTrue("one FOR ALL policy, not a command-by-command set a reader can miss");
        RlsTableCatalog.MatchesUsing(policy, RlsTableCatalog.TenantPredicate).ShouldBeTrue(
            $"the USING clause must scope the read: {policy.Using}");
        policy.WithCheck.ShouldNotBeNullOrEmpty($"the WITH CHECK clause must scope the write: {policy.Using}");
        RlsTableCatalog.MatchesWithCheck(policy, RlsTableCatalog.TenantPredicate).ShouldBeTrue(
            $"the WITH CHECK clause too — a scoped USING with 'with check (true)' leaves the write open: {policy.WithCheck}");

        var owner = policies
            .Where(candidate => candidate.Roles.Contains(OwnerRole, StringComparer.Ordinal))
            .ToList();
        owner.Count.ShouldBe(
            1,
            $"FORCE row level security binds {OwnerRole} too, so the migration role needs its own policy");
    }

    /// <summary>
    /// The sweep's write path: the app role reads the markers and inserts the four columns a marker carries, and
    /// nothing else — the timestamp and version columns keep their defaults and are never written, a marker is
    /// never updated or deleted, the operator keeps read only, and the scheduler holds nothing on the table itself.
    /// </summary>
    [Fact]
    public async Task RunRepair_GrantsTheAppRoleTheWritePathOnly()
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);

        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, RlsTableCatalog.ApplicationRole, Table, "SELECT", Token))
            .ShouldBeTrue("the sweep reads the markers a later fire left behind");
        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, RlsTableCatalog.ApplicationRole, Table, "INSERT", Token))
            .ShouldBeFalse("the insert grant is column-scoped, so only the marker's own columns can be written");

        foreach (var column in new[] { "id", "org_id", "run_id", "action" })
        {
            (await RlsTableCatalog.HasColumnPrivilegeAsync(
                    connection, RlsTableCatalog.ApplicationRole, Table, column, "INSERT", Token))
                .ShouldBeTrue($"the sweep inserts the marker's {column}");
        }

        foreach (var column in new[] { "created_at", "updated_at", "version" })
        {
            (await RlsTableCatalog.HasColumnPrivilegeAsync(
                    connection, RlsTableCatalog.ApplicationRole, Table, column, "INSERT", Token))
                .ShouldBeFalse($"{column} keeps its default and is never written by the sweep");
        }

        (await RlsTableCatalog.HasAnyColumnPrivilegeAsync(connection, RlsTableCatalog.ApplicationRole, Table, "UPDATE", Token))
            .ShouldBeFalse("a recorded repair marker is never rewritten");
        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, RlsTableCatalog.ApplicationRole, Table, "DELETE", Token))
            .ShouldBeFalse("a repair marker is never deleted");

        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, OperatorRole, Table, "SELECT", Token))
            .ShouldBeTrue("the operator keeps the standing read every module table grants it");
        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, OperatorRole, Table, "INSERT", Token))
            .ShouldBeFalse("the operator never writes a tenant row");
        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, OperatorRole, Table, "UPDATE", Token))
            .ShouldBeFalse();

        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, SchedulerRole, Table, "SELECT", Token))
            .ShouldBeFalse("the scheduler reads the scan function, never the table");
        (await RlsTableCatalog.HasTablePrivilegeAsync(connection, SchedulerRole, Table, "INSERT", Token))
            .ShouldBeFalse();
    }
}
