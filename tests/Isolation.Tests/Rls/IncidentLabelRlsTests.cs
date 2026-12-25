using System.Globalization;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

[Collection(HarnessSuite.Name)]
[Trait("Category", "Docker")]
public sealed class IncidentLabelRlsTests(DatabaseFixture fixture) : HarnessTest(fixture)
{
    [Fact]
    public async Task cross_tenant_incident_label_invisible_and_unwritable()
    {
        var org = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await using var scope = await TenantScope.BeginAsync(Fixture.AppConnectionString, org);
        var row = await SeedAsync(scope, org);
        var key = ("id", row.Values["id"]);
        var incident = ("incident", row.Values["incident_id"]);
        (await scope.ScalarAsync<long>("select count(*) from public.incident_label where id = @id", key)).ShouldBe(1);

        // Another tenant reads nothing, and a row filed for the original org is refused by the policy.
        await scope.SetAsync("evidgate.org_id", other.ToString("D", CultureInfo.InvariantCulture));
        (await scope.ScalarAsync<long>("select count(*) from public.incident_label where id = @id", key)).ShouldBe(0);
        await scope.ExecuteAsync("savepoint before_cross_tenant_insert");
        var policy = await scope.CaptureErrorAsync(
            """
            insert into public.incident_label (id, org_id, incident_id, label, label_source, evidence_refs)
            values (@new_id, @org, @incident, 'unknown', 'model', '[]'::jsonb)
            """, ("new_id", Guid.CreateVersion7()), ("org", org), incident);
        policy.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        await scope.ExecuteAsync("rollback to savepoint before_cross_tenant_insert");
        await scope.ExecuteAsync("release savepoint before_cross_tenant_insert");

        // A row filed under its own org still cannot name the original tenant's incident.
        await scope.ExecuteAsync("savepoint before_cross_tenant_parent");
        var parent = await scope.CaptureErrorAsync(
            """
            insert into public.incident_label (id, org_id, incident_id, label, label_source, evidence_refs)
            values (@new_id, @other, @incident, 'unknown', 'model', '[]'::jsonb)
            """, ("new_id", Guid.CreateVersion7()), ("other", other), incident);
        parent.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        await scope.ExecuteAsync("rollback to savepoint before_cross_tenant_parent");
    }

    [Fact]
    public async Task incident_label_grants_are_select_insert_and_supersede_only()
    {
        await using var scope = await TenantScope.BeginAsync(Fixture.OwnerConnectionString, Guid.CreateVersion7());
        const string workers = """
            select count(*) from unnest(array['evidgate_worker', 'evidgate_worker_sched', 'evidgate_platform_operator', 'evidgate_operator']) as role_name,
                                 unnest(array['select', 'insert', 'update', 'references', 'delete', 'truncate', 'trigger']) as privilege
             where has_table_privilege(role_name, 'public.incident_label', privilege)
                or (privilege in ('select', 'insert', 'update', 'references')
                    and has_any_column_privilege(role_name, 'public.incident_label', privilege))
            """;
        (await scope.ScalarAsync<long>(workers)).ShouldBe(0);

        (await scope.ScalarAsync<bool>("""
            select has_table_privilege('evidgate_app', 'public.incident_label', 'select')
               and has_table_privilege('evidgate_app', 'public.incident_label', 'insert')
               and not has_table_privilege('evidgate_app', 'public.incident_label', 'update')
               and not has_table_privilege('evidgate_app', 'public.incident_label', 'delete')
               and has_column_privilege('evidgate_app', 'public.incident_label', 'superseded_by', 'update')
            """)).ShouldBeTrue();
        // Only superseded_by is updatable: every other column, and any column delete, stays out of reach.
        (await scope.ScalarAsync<long>("""
            select count(*) from pg_attribute
             where attrelid = 'public.incident_label'::regclass and attnum > 0 and not attisdropped
               and has_column_privilege('evidgate_app', 'public.incident_label', attname, 'update')
               and attname <> 'superseded_by'
            """)).ShouldBe(0);
    }

    [Fact]
    public async Task incident_label_forces_rls_with_tenant_policies()
    {
        await using var scope = await TenantScope.BeginAsync(Fixture.OwnerConnectionString, Guid.CreateVersion7());
        (await scope.ScalarAsync<bool>("""
            select relrowsecurity and relforcerowsecurity from pg_class
             where oid = 'public.incident_label'::regclass
            """)).ShouldBeTrue();
        (await scope.ScalarAsync<long>("""
            select count(*) from pg_policy
             where polrelid = 'public.incident_label'::regclass
               and polname in ('incident_label_app_tenant', 'incident_label_owner_backfill')
            """)).ShouldBe(2);
    }

    private async Task<GeneratedRow> SeedAsync(TenantScope scope, Guid org)
    {
        await using var connection = await Fixture.AppDataSource.OpenConnectionAsync(Token);
        var schema = await TenantSchema.ReadAsync(connection, null, Token);
        var factory = new TenantRowFactory(schema, (sql, parameters) => scope.ExecuteAsync(sql, parameters));
        return await factory.CreateAsync("public.incident_label", org, Token);
    }
}
