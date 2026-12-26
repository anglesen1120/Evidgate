using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// What the database itself refuses once <c>0209_orchestration_hosted_claim.sql</c> is applied: a lease that does
/// not fit its job, any tenant-role access to the worker tables, and the cross-organization lookup for anyone but
/// the application role.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostedClaimDatabaseTests(PostgresMigratorFixture fixture)
{
    private const string NextHostedJobs = "evidgate_resolve.next_hosted_jobs(uuid, text, integer)";

    private static readonly string[] OtherRuntimeRoles =
    [
        "evidgate_operator", "evidgate_worker", "evidgate_worker_sched", "evidgate_platform_operator",
        "evidgate_operator_auth",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task JobLease_HolderThatDoesNotFitTheJob_IsRefused()
    {
        var database = await MigratedAsync();
        var owner = fixture.OwnerConnectionString(database);
        var app = fixture.AppConnectionString(database);
        var seeded = await HostedJobSeed.AgentJobAsync(owner);
        var identity = await HostedJobSeed.ServiceIdentityAsync(owner, seeded);
        var worker = await HostedJobSeed.HostedWorkerAsync(owner);
        var hostedJob = await HostedJobAsync(owner, seeded);
        var agent = $"'{identity:D}'";
        var hosted = $"'{worker:D}'";

        Task<PostgresException> Refused(Guid job, string identityId, string workerId, string claimKey) =>
            Should.ThrowAsync<PostgresException>(() => HostedJobSeed.ExecuteInTenantAsync(
                app, seeded.Org, InsertLease(seeded.Org, job, identityId, workerId, claimKey)));

        var onAgentJob = await Refused(seeded.Job, "null", hosted, "'key'");
        onAgentJob.MessageText.ShouldStartWith("job_lease_holder_invalid");
        var onHostedJob = await Refused(hostedJob, agent, "null", "null");
        onHostedJob.MessageText.ShouldStartWith("job_lease_holder_invalid");

        var both = await Refused(hostedJob, agent, hosted, "'key'");
        both.ConstraintName.ShouldBe("job_lease_holder_check");
        var neither = await Refused(seeded.Job, "null", "null", "null");
        neither.ConstraintName.ShouldBe("job_lease_holder_check");
        var keyless = await Refused(hostedJob, "null", hosted, "null");
        keyless.ConstraintName.ShouldBe("job_lease_claim_key_check");
        foreach (var refused in (PostgresException[])[onAgentJob, onHostedJob, both, neither, keyless])
        {
            refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, refused.MessageText);
        }

        (await HostedJobSeed.ExecuteInTenantAsync(
            app, seeded.Org, InsertLease(seeded.Org, seeded.Job, agent, "null", "null"))).ShouldBe(1);
        (await HostedJobSeed.ExecuteInTenantAsync(
            app, seeded.Org, InsertLease(seeded.Org, hostedJob, "null", hosted, "'key'"))).ShouldBe(1);
    }

    [Fact]
    public async Task HostedWorkerTables_TenantAppRole_CanNeitherReadNorWrite()
    {
        var database = await MigratedAsync();
        var worker = await HostedJobSeed.HostedWorkerAsync(fixture.OwnerConnectionString(database));
        var app = fixture.AppConnectionString(database);

        foreach (var table in (string[])["public.hosted_worker", "public.hosted_worker_token_issue"])
        {
            foreach (var statement in (string[])
                [
                    $"select * from {table}",
                    $"insert into {table} default values",
                    $"update {table} set version = version",
                    $"delete from {table}",
                    $"truncate {table}",
                ])
            {
                var refused = await Should.ThrowAsync<PostgresException>(
                    () => HostedJobSeed.ExecuteInTenantAsync(app, Guid.CreateVersion7(), statement), statement);
                refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, statement);
            }

            foreach (var role in (string[])["public", "evidgate_app", .. OtherRuntimeRoles])
            {
                (await fixture.ScalarAsync<bool>(
                    database,
                    $"select has_table_privilege('{role}', '{table}', 'select,insert,update,delete,truncate') "
                    + $"or has_any_column_privilege('{role}', '{table}', 'select,insert,update')"))
                    .ShouldBeFalse($"{role} holds a privilege on {table}");
            }
        }

        // The rows are there and the sanctioned lookup sees them: the refusals are about privilege.
        (await fixture.ScalarAsync<long>(
            database, $"select count(*) from public.hosted_worker where id = '{worker:D}'")).ShouldBe(1L);
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync(Token);
        await using var resolve = new NpgsqlCommand(
            $"select usable from evidgate_resolve.resolve_hosted_worker('{worker:D}')", connection);
        (await resolve.ExecuteScalarAsync(Token)).ShouldBe(true);
    }

    [Fact]
    public async Task NextHostedJobs_ReturnsIdsOnly_AndNoOtherRoleCanRunIt()
    {
        var database = await MigratedAsync();
        var owner = fixture.OwnerConnectionString(database);
        var seeded = await HostedJobSeed.AgentJobAsync(owner);
        var worker = await HostedJobSeed.HostedWorkerAsync(owner);
        var hostedJob = await HostedJobAsync(owner, seeded);
        await HostedJobSeed.OpenSwitchAsync(owner);
        var call = $"select org_id, job_id from evidgate_resolve.next_hosted_jobs('{worker:D}', 'key', 2)";

        (await fixture.ScalarAsync<string>(
            database, $"select pg_get_function_result('{NextHostedJobs}'::regprocedure)"))
            .ShouldBe("TABLE(org_id uuid, job_id uuid)");

        // No tenant is set: the application role learns the hosted job's two ids and not the agent job.
        await using (var app = new NpgsqlConnection(fixture.AppConnectionString(database)))
        {
            await app.OpenAsync(Token);
            await using var command = new NpgsqlCommand(call, app);
            await using var reader = await command.ExecuteReaderAsync(Token);
            (await reader.ReadAsync(Token)).ShouldBeTrue();
            (reader.GetGuid(0), reader.GetGuid(1)).ShouldBe((seeded.Org, hostedJob));
            (await reader.ReadAsync(Token)).ShouldBeFalse();
        }

        (await CanExecuteAsync(database, "evidgate_app")).ShouldBeTrue();
        (await CanExecuteAsync(database, "public")).ShouldBeFalse();
        await using var superuser = await fixture.OpenSuperuserAsync(database);
        foreach (var role in OtherRuntimeRoles)
        {
            (await CanExecuteAsync(database, role)).ShouldBeFalse(role);
            await using var command = new NpgsqlCommand($"set role {role}; {call}", superuser);
            var refused = await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token), role);
            refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, role);
        }
    }

    [Fact]
    public async Task NextHostedJobs_ForAWorkerThatIsNotUsable_AnswersNothing()
    {
        var database = await MigratedAsync();
        var owner = fixture.OwnerConnectionString(database);
        var seeded = await HostedJobSeed.AgentJobAsync(owner);
        var worker = await HostedJobSeed.HostedWorkerAsync(owner);
        var revoked = await HostedJobSeed.HostedWorkerAsync(owner);
        var expired = await HostedJobSeed.HostedWorkerAsync(owner);
        await HostedJobAsync(owner, seeded);
        await HostedJobSeed.OpenSwitchAsync(owner);
        await HostedJobSeed.ExecuteAsync(
            fixture.SuperuserConnectionString(database),
            "begin; set local session_replication_role = replica; "
            + $"update public.hosted_worker set state = 'revoked', revoked_at = now() where id = '{revoked:D}'; "
            + $"update public.hosted_worker set created_at = now() - interval '2 days', "
            + $"expires_at = now() - interval '1 day' where id = '{expired:D}'; commit;");

        Task<long> OfferedAsync(Guid caller) => fixture.ScalarAsync<long>(
            database, $"select count(*) from evidgate_resolve.next_hosted_jobs('{caller:D}', 'key', 2)");

        (await OfferedAsync(worker)).ShouldBe(1);
        (await OfferedAsync(Guid.CreateVersion7())).ShouldBe(0);
        (await OfferedAsync(revoked)).ShouldBe(0);
        (await OfferedAsync(expired)).ShouldBe(0);
    }

    [Fact]
    public async Task HostedExecutionSwitch_RuntimeRoles_CanNeitherReadNorWriteTheTable()
    {
        var database = await MigratedAsync();

        foreach (var role in (string[])["public", "evidgate_app", .. OtherRuntimeRoles])
        {
            (await fixture.ScalarAsync<bool>(
                database,
                $"select has_table_privilege('{role}', 'public.hosted_execution_switch', "
                + "'select,insert,update,delete,truncate') "
                + $"or has_any_column_privilege('{role}', 'public.hosted_execution_switch', 'select,insert,update')"))
                .ShouldBeFalse(role);
        }

        var refused = await Should.ThrowAsync<PostgresException>(() => HostedJobSeed.ExecuteInTenantAsync(
            fixture.AppConnectionString(database), Guid.CreateVersion7(), "select * from public.hosted_execution_switch"));
        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    private Task<bool> CanExecuteAsync(string database, string role) =>
        fixture.ScalarAsync<bool>(database, $"select has_function_privilege('{role}', '{NextHostedJobs}', 'execute')");

    private async Task<string> MigratedAsync()
    {
        var database = await fixture.CreateDatabaseAsync();
        MigratorHarness.Run(PostgresMigratorFixture.RepoMigrationsPath, fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);
        await fixture.EnableApplicationLoginsAsync(database);
        return database;
    }

    private static async Task<Guid> HostedJobAsync(string owner, SeededAgentJob seeded)
    {
        var job = Guid.CreateVersion7();
        await HostedJobSeed.ExecuteAsync(
            owner, HostedJobSeed.InsertJob(job, seeded.Org, seeded.Run, "shard-2", "hosted", "null"));
        return job;
    }

    private static string InsertLease(Guid org, Guid job, string identityId, string workerId, string claimKey) =>
        "insert into public.job_lease (id, org_id, job_id, service_identity_id, hosted_worker_id, claim_key, epoch, "
        + $"leased_at, heartbeat_at, expires_at) values (gen_random_uuid(), '{org:D}', '{job:D}', {identityId}, "
        + $"{workerId}, {claimKey}, 1, now(), now(), now() + interval '60 seconds')";
}
