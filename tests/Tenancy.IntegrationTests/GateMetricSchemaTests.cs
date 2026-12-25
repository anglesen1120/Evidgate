using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Schema, grants, definers, policies and append-only guards of <c>public.gate_metric_snapshot</c>.</summary>
[Trait("Category", "Docker")]
public sealed class GateMetricSchemaTests
{
    private const string Table = "gate_metric_snapshot";
    private readonly PostgresTenancyFixture _fixture;

    public GateMetricSchemaTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task NoTenantColumn()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var columns = await _fixture.ColumnsAsync(database, Table);
        var shape = columns
            .Select(column =>
            {
                var parts = column.Split(':');
                return $"{parts[0]}:{parts[1]}:{parts[2]}:{parts[3]}";
            })
            .ToArray();

        shape.ShouldBe(
        [
            "id:uuid:uuid:NO",
            "gate:text:text:NO",
            "metric:text:text:NO",
            "period_start:date:date:NO",
            "period_end:date:date:NO",
            "numerator:numeric:numeric:YES",
            "denominator:numeric:numeric:YES",
            "value:numeric:numeric:YES",
            "unavailable_reason:text:text:YES",
            "sample_counts:jsonb:jsonb:NO",
            "metric_version:integer:int4:NO",
            "computed_at:timestamp with time zone:timestamptz:NO",
            "recorded_by:text:text:NO",
        ]);

        foreach (var forbidden in new[] { "org", "project", "case", "user", "email", "tenant", "person", "subject" })
        {
            shape.ShouldAllBe(column => !column.StartsWith(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task OwnerPoliciesOnly()
    {
        var database = await _fixture.SharedDatabaseAsync();

        (await _fixture.RowSecurityAsync(database, Table)).ShouldBe((true, true));
        (await _fixture.PoliciesAsync(database, Table)).ShouldBe(
        [
            $"{Table}_owner_insert:evidgate_owner:a:-:true",
            $"{Table}_owner_read:evidgate_owner:r:true:-",
        ]);
    }

    [Fact]
    public async Task AppHoldsNothing()
    {
        var database = await _fixture.SharedDatabaseAsync();
        foreach (var role in new[] { "evidgate_app", "evidgate_operator", "evidgate_worker_sched" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
            {
                (await _fixture.HasTablePrivilegeAsync(database, role, Table, privilege))
                    .ShouldBeFalse($"{role} must hold no {privilege} on {Table}");
            }
        }

        var publicGrants = await _fixture.ScalarAsync<long>(
            database,
            $"""
            select count(*)
              from pg_class c
              cross join lateral aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a
             where c.oid = 'public.{Table}'::regclass
               and a.grantee = 0
            """);
        publicGrants.ShouldBe(0);

        var otherGrants = await _fixture.ScalarAsync<long>(
            database,
            $"""
            select count(*)
              from pg_class c
              cross join lateral aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a
              left join pg_roles r on r.oid = a.grantee
             where c.oid = 'public.{Table}'::regclass
               and a.grantee <> 0
               and (r.rolname is null or r.rolname <> 'evidgate_owner')
            """);
        otherGrants.ShouldBe(0);
    }

    [Fact]
    public async Task AppCannotSelectDirectly()
    {
        var database = await _fixture.SharedDatabaseAsync();

        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(database)))
        {
            (await app.CaptureErrorAsync($"select count(*) from public.{Table}"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var operatorScope = await TenantScope.BeginAsync(_fixture.OperatorConnectionString(database)))
        {
            (await operatorScope.CaptureErrorAsync($"select count(*) from public.{Table}"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        var worker = await Should.ThrowAsync<PostgresException>(() =>
            GateMetricTestSupport.ExecuteAsRoleAsync(
                _fixture,
                database,
                "evidgate_worker_sched",
                $"select count(*) from public.{Table}"));
        worker.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task ReadDefinerIsTheOnlyPath()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var id = Guid.CreateVersion7();
        var inserted = await GateMetricTestSupport.InsertViaDefinerAsync(
            _fixture,
            database,
            GateMetricTestSupport.RowJson(id, "g1_active_teams", value: 1m, numerator: 1m));
        inserted.ShouldBe(1);

        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(database)))
        {
            (await app.ScalarAsync<long>(
                "select count(*) from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, false, null, null, 200)"))
                .ShouldBe(1);
        }

        foreach (var refused in new[]
        {
            "select evidgate.record_gate_metric_snapshot('[]'::jsonb)",
            "select count(*) from evidgate.gate_metric_org_ids(date '2025-01-06', date '2025-01-13', null, 10)",
        })
        {
            (await AppRefusalAsync(database, refused)).ShouldBe(PostgresErrorCodes.InsufficientPrivilege, refused);
        }

        await using (var operatorScope = await TenantScope.BeginAsync(_fixture.OperatorConnectionString(database)))
        {
            (await operatorScope.CaptureErrorAsync(
                "select count(*) from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, false, null, null, 200)"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        var workerRead = await Should.ThrowAsync<PostgresException>(() =>
            GateMetricTestSupport.ExecuteAsRoleAsync(
                _fixture,
                database,
                "evidgate_worker_sched",
                "select count(*) from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, false, null, null, 200)"));
        workerRead.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        var orgIds = await GateMetricTestSupport.ScalarAsRoleAsync<long>(
            _fixture,
            database,
            "evidgate_worker_sched",
            "select count(*) from evidgate.gate_metric_org_ids(date '2025-01-06', date '2025-01-13', null, 10)");
        orgIds.ShouldBe(0);
    }

    [Fact]
    public async Task DefinersPinnedSearchPathAndOnlyPlannedGrantee()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var functions = new[]
        {
            ("evidgate.gate_metric_org_ids(date, date, uuid, integer)", "evidgate_worker_sched"),
            ("evidgate.gate_metric_script_org_ids(date, date, uuid, integer)", "evidgate_worker_sched"),
            ("evidgate.record_gate_metric_snapshot(jsonb)", "evidgate_worker_sched"),
            ("evidgate.read_gate_metric_snapshots(text, text, date, date, boolean, timestamptz, uuid, integer)", "evidgate_app"),
        };

        foreach (var (signature, grantee) in functions)
        {
            var definer = await _fixture.ScalarAsync<string>(
                database,
                $"""
                select p.prosecdef::text || '|' || coalesce(array_to_string(p.proconfig, ','), '')
                  from pg_proc p
                 where p.oid = '{signature}'::regprocedure
                """);
            definer.ShouldStartWith("true|");
            definer.ShouldContain("search_path=\"\"");

            var matrix = await _fixture.ScalarAsync<string>(
                database,
                $"""
                select has_function_privilege('evidgate_app', p.oid, 'EXECUTE')::text || '|' ||
                       has_function_privilege('evidgate_operator', p.oid, 'EXECUTE')::text || '|' ||
                       has_function_privilege('evidgate_worker_sched', p.oid, 'EXECUTE')::text
                  from pg_proc p
                 where p.oid = '{signature}'::regprocedure
                """);
            matrix.ShouldBe(
                string.Join('|', new[]
                {
                    grantee == "evidgate_app" ? "true" : "false",
                    "false",
                    grantee == "evidgate_worker_sched" ? "true" : "false",
                }));

            var publicExecute = await _fixture.ScalarAsync<long>(
                database,
                $"""
                select count(*)
                  from pg_proc p
                  cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                 where p.oid = '{signature}'::regprocedure
                   and a.grantee = 0
                   and a.privilege_type = 'EXECUTE'
                """);
            publicExecute.ShouldBe(0);

            var grantees = await _fixture.ScalarAsync<string>(
                database,
                $"""
                select coalesce(string_agg(r.rolname, ',' order by r.rolname), '')
                  from pg_proc p
                  cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                  join pg_roles r on r.oid = a.grantee
                 where p.oid = '{signature}'::regprocedure
                   and a.grantee <> p.proowner
                   and a.privilege_type = 'EXECUTE'
                """);
            grantees.ShouldBe(grantee);
        }
    }

    [Fact]
    public async Task AppendOnlyTriggerRefuses()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var id = Guid.CreateVersion7();
        await GateMetricTestSupport.InsertViaDefinerAsync(
            _fixture,
            database,
            GateMetricTestSupport.RowJson(id, "g1_active_teams", value: 1m, numerator: 1m));

        var update = await Should.ThrowAsync<PostgresException>(() =>
            _fixture.ExecuteAsync(database, $"update public.{Table} set value = 99 where id = '{id:D}'"));
        update.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        var delete = await Should.ThrowAsync<PostgresException>(() =>
            _fixture.ExecuteAsync(database, $"delete from public.{Table} where id = '{id:D}'"));
        delete.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

        (await _fixture.ScalarAsync<long>(database, $"select count(*) from public.{Table} where id = '{id:D}'"))
            .ShouldBe(1);

        foreach (var refused in new[]
        {
            $"update public.{Table} set value = 99 where id = '{id:D}'",
            $"delete from public.{Table} where id = '{id:D}'",
            $"truncate public.{Table}",
        })
        {
            (await AppRefusalAsync(database, refused)).ShouldBe(PostgresErrorCodes.InsufficientPrivilege, refused);
        }
    }

    // A refused statement aborts its transaction, so each one gets its own.
    private async Task<string> AppRefusalAsync(DedicatedDatabase database, string sql)
    {
        await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(database));
        return (await app.CaptureErrorAsync(sql)).SqlState;
    }

    [Fact]
    public async Task CapsRejected()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var oversized = "{\"pad\":\"" + new string('a', 4200) + "\"}";
        var cases = new (string RowJson, string SqlState)[]
        {
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", gate: "g9"), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_bogus"), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", periodStart: "2025-01-13", periodEnd: "2025-01-06"), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", reason: "unknown"), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", sampleCountsJson: "[]"), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", sampleCountsJson: oversized), PostgresErrorCodes.CheckViolation),
            (GateMetricTestSupport.RowJson(Guid.CreateVersion7(), "g1_active_teams", metricVersion: 0), PostgresErrorCodes.CheckViolation),
        };

        foreach (var (rowJson, sqlState) in cases)
        {
            var error = await Should.ThrowAsync<PostgresException>(() =>
                GateMetricTestSupport.InsertViaDefinerAsync(_fixture, database, rowJson));
            error.SqlState.ShouldBe(sqlState);
        }

        var empty = await Should.ThrowAsync<PostgresException>(() =>
            GateMetricTestSupport.ExecuteAsRoleAsync(
                _fixture,
                database,
                "evidgate_worker_sched",
                "select evidgate.record_gate_metric_snapshot('[]'::jsonb)"));
        empty.SqlState.ShouldBe(PostgresErrorCodes.InvalidParameterValue);

        var notArray = await Should.ThrowAsync<PostgresException>(() =>
            GateMetricTestSupport.ExecuteAsRoleAsync(
                _fixture,
                database,
                "evidgate_worker_sched",
                "select evidgate.record_gate_metric_snapshot('{}'::jsonb)"));
        notArray.SqlState.ShouldBe(PostgresErrorCodes.InvalidParameterValue);
    }

    [Fact]
    public async Task IndexesExist()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var indexes = await _fixture.IndexesAsync(database, Table);
        indexes.ShouldContain(index =>
            index.StartsWith("gate_metric_snapshot_gate_metric_computed_idx:", StringComparison.Ordinal) &&
            index.Contains("(gate, metric, computed_at DESC)", StringComparison.Ordinal));
        indexes.ShouldContain(index =>
            index.StartsWith("gate_metric_snapshot_period_end_computed_idx:", StringComparison.Ordinal) &&
            index.Contains("(period_end DESC, computed_at DESC)", StringComparison.Ordinal));
    }
}
