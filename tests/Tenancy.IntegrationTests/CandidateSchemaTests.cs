using Npgsql;
using Shouldly;
using Xunit;
using CandidateBase = Tenancy.IntegrationTests.HealingLlmParentSeeder.CandidateBase;

namespace Tenancy.IntegrationTests;

// The healing candidate's database rules (0207) on real PostgreSQL: the state machine, the frozen content, the
// tenant policy, the context timestamp of an incident, and the patch artifact's scope and retention.
[Trait("Category", "Docker")]
public sealed class CandidateSchemaTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] States =
    [
        "proposed", "validated", "approved", "applied", "rejected", "insufficient_evidence", "expired", "revoked",
    ];

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["proposed"] = ["validated", "rejected", "insufficient_evidence", "expired", "revoked"],
        ["validated"] = ["approved", "rejected", "expired", "revoked"],
        ["approved"] = ["applied", "rejected", "expired", "revoked"],
        ["applied"] = ["revoked"],
        ["rejected"] = [],
        ["insufficient_evidence"] = [],
        ["expired"] = [],
        ["revoked"] = [],
    };

    /// <summary>The allowed updates that bring a new candidate to each state.</summary>
    private static readonly Dictionary<string, string[]> PathTo = new(StringComparer.Ordinal)
    {
        ["proposed"] = [],
        ["validated"] = ["validated"],
        ["approved"] = ["validated", "approved"],
        ["applied"] = ["validated", "approved", "applied"],
        ["rejected"] = ["rejected"],
        ["insufficient_evidence"] = ["insufficient_evidence"],
        ["expired"] = ["expired"],
        ["revoked"] = ["revoked"],
    };

    /// <summary>One set clause per column the candidate hash or the evidence covers.</summary>
    private static readonly string[] ContentChanges =
    [
        "id = gen_random_uuid()",
        "org_id = gen_random_uuid()",
        "project_id = gen_random_uuid()",
        "incident_id = gen_random_uuid()",
        "strategy = 'label'",
        "candidate_hash = 'sha256:' || repeat('b', 64)",
        "base_script_revision = gen_random_uuid()",
        "base_content_hash = 'sha256:' || repeat('b', 64)",
        "context_hash = 'sha256:' || repeat('b', 64)",
        "rule_version = 'locator-rules-v2'",
        "step_no = 2",
        "old_locator = '{\"strategy\":\"xpath\"}'::jsonb",
        "new_locator = '{\"strategy\":\"text\"}'::jsonb",
        "patch_artifact_id = gen_random_uuid()",
        "uniqueness = 'not_proven'",
        "confidence = 0.9",
        "retrieval_refs = '[\"other\"]'::jsonb",
        "model_version = 'model'",
        "prompt_version = 'prompt'",
        "expires_at = now() + interval '9 days'",
    ];

    private const string SetState = "update public.healing_candidate set state = @state where id = @id";

    private sealed record World(string Database, Guid Org, Guid Project, Guid Incident, CandidateBase Base);

    [Fact(DisplayName = "candidate_state_machine: only the allowed jumps pass the database")]
    public async Task StateMachine_AllowsOnlyTheListedJumps_AsAppRole()
    {
        var world = await StartAsync();
        await using var scope = await AppAsync(world, world.Org);

        foreach (var from in States)
        {
            var id = await InsertAsync(scope, world);
            foreach (var step in PathTo[from])
            {
                (await scope.ExecuteAsync(SetState, ("state", step), ("id", id))).ShouldBe(1, step);
            }

            foreach (var to in States)
            {
                await scope.ExecuteAsync("savepoint jump");
                if (from == to || Allowed[from].Contains(to, StringComparer.Ordinal))
                {
                    (await scope.ExecuteAsync(SetState, ("state", to), ("id", id))).ShouldBe(1, $"{from} -> {to}");
                }
                else
                {
                    var error = await scope.CaptureErrorAsync(SetState, ("state", to), ("id", id));
                    error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, $"{from} -> {to}");
                    error.MessageText.ShouldContain($"cannot move from {from} to {to}");
                }

                await scope.ExecuteAsync("rollback to savepoint jump");
            }
        }
    }

    [Theory]
    [InlineData("validated", 1)]
    [InlineData("proposed", 2)]
    public async Task Insert_NotProposedAtVersionOne_IsRefused(string state, int version)
    {
        var world = await StartAsync();
        await using var scope = await AppAsync(world, world.Org);
        var existing = await InsertAsync(scope, world);

        var error = await scope.CaptureErrorAsync(
            """
            insert into public.healing_candidate
                (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision,
                 base_content_hash, context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id,
                 uniqueness, confidence, expires_at, state, version)
            select gen_random_uuid(), org_id, project_id, incident_id, strategy, @hash, base_script_revision,
                   base_content_hash, context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id,
                   uniqueness, confidence, expires_at, @state, @version
              from public.healing_candidate
             where id = @id
            """,
            ("hash", HealingLlmParentSeeder.NewHash()), ("state", state), ("version", version), ("id", existing));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        error.MessageText.ShouldContain("starts proposed at version 1");
    }

    [Fact]
    public async Task ContentColumns_AreFrozen_ForTheOwnerAndUngrantedForTheApp()
    {
        var world = await StartAsync();
        Guid id;
        await using (var app = await AppAsync(world, world.Org))
        {
            id = await InsertAsync(app, world);
            await app.CommitAsync();
        }

        await using (var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database)))
        {
            foreach (var change in ContentChanges)
            {
                await owner.ExecuteAsync("savepoint change");
                var error = await owner.CaptureErrorAsync(
                    $"update public.healing_candidate set {change} where id = @id", ("id", id));
                error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, change);
                error.MessageText.ShouldContain("content is immutable");
                await owner.ExecuteAsync("rollback to savepoint change");
            }
        }

        await using var scope = await AppAsync(world, world.Org);
        foreach (var change in ContentChanges)
        {
            await scope.ExecuteAsync("savepoint change");
            var error = await scope.CaptureErrorAsync(
                $"update public.healing_candidate set {change} where id = @id", ("id", id));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, change);
            await scope.ExecuteAsync("rollback to savepoint change");
        }
    }

    [Fact]
    public async Task Delete_IsRefused_ForTheOwnerAndTheApp()
    {
        var world = await StartAsync();
        Guid id;
        await using (var app = await AppAsync(world, world.Org))
        {
            id = await InsertAsync(app, world);
            await app.CommitAsync();
        }

        const string delete = "delete from public.healing_candidate where id = @id";
        await using (var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database)))
        {
            var error = await owner.CaptureErrorAsync(delete, ("id", id));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            error.MessageText.ShouldContain("delete is refused");
        }

        await using var scope = await AppAsync(world, world.Org);
        (await scope.CaptureErrorAsync(delete, ("id", id))).SqlState
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task CandidateHash_IsUniquePerIncident()
    {
        var world = await StartAsync();
        var other = await HealingLlmParentSeeder.SeedIncidentAsync(fixture, world.Database, world.Org, world.Project);
        var hash = HealingLlmParentSeeder.NewHash();
        await using var scope = await AppAsync(world, world.Org);
        await InsertAsync(scope, world, hash: hash);
        await InsertAsync(scope, world with { Incident = other }, hash: hash);

        var error = await scope.CaptureErrorAsync(
            HealingLlmParentSeeder.InsertCandidateSql,
            HealingLlmParentSeeder.CandidateParameters(
                Guid.CreateVersion7(), world.Org, world.Project, world.Incident, world.Base, hash));

        error.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        error.ConstraintName.ShouldBe("healing_candidate_hash_key");
    }

    [Fact]
    public async Task AnotherTenant_NeitherReadsNorWritesTheCandidate()
    {
        var world = await StartAsync();
        Guid id;
        await using (var app = await AppAsync(world, world.Org))
        {
            id = await InsertAsync(app, world);
            await app.CommitAsync();
        }

        await using var other = await AppAsync(world, Guid.CreateVersion7());

        (await other.ScalarAsync<long>("select count(*) from public.healing_candidate")).ShouldBe(0);
        (await other.ExecuteAsync(SetState, ("state", "rejected"), ("id", id))).ShouldBe(0);
        var error = await other.CaptureErrorAsync(
            HealingLlmParentSeeder.InsertCandidateSql,
            HealingLlmParentSeeder.CandidateParameters(
                Guid.CreateVersion7(), world.Org, world.Project, world.Incident, world.Base));
        error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task ContextCapturedAt_IsStampedOnceWhenTheContextIsWritten()
    {
        var world = await StartAsync();
        const string read = "select context_captured_at::text from public.incident where id = @id";
        const string forge = "update public.incident set context_captured_at = '2000-01-01Z' where id = @id";
        var id = ("id", (object)world.Incident);

        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));
        await owner.ExecuteAsync(forge, id);
        (await owner.ScalarAsync<string?>(read, id)).ShouldBeNull();

        await owner.ExecuteAsync(
            """
            update public.incident i
               set content_hash = @hash, error_class = 'other', redaction_report_hash = @hash,
                   context_missing = '[]'::jsonb, suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id
              from public.run r
             where i.id = @id and r.org_id = i.org_id and r.id = i.run_id
            """,
            ("hash", "sha256:" + new string('a', 64)), id);
        var stamped = await owner.ScalarAsync<string?>(read, id);
        stamped.ShouldNotBeNull();

        await owner.ExecuteAsync(forge, id);
        await owner.ExecuteAsync("update public.incident set state = 'triaged' where id = @id", id);
        (await owner.ScalarAsync<string?>(read, id)).ShouldBe(stamped);
    }

    [Theory]
    [InlineData("patch", null)]
    [InlineData("trace", "artifact_run_scope_check")]
    [InlineData("screenshot", "artifact_run_scope_check")]
    [InlineData("dom_snapshot", "artifact_run_scope_check")]
    public async Task RunlessArtifact_OfAServerKind_IsOnlyThePatch(string kind, string? refusedBy)
    {
        var world = await StartAsync();
        var artifact = Guid.CreateVersion7();
        const string insert = """
            insert into public.artifact
                (id, org_id, project_id, kind, object_key, media_type, bytes, checksum, sensitivity, scan_state, state)
            values (@id, @org_id, @project_id, @kind, @object_key, 'application/json', 10, @hash,
                    'sensitive', 'pending', 'ready')
            """;
        (string, object)[] parameters =
        [
            ("id", artifact), ("org_id", world.Org), ("project_id", world.Project), ("kind", kind),
            ("object_key", $"org/{world.Org:D}/project/{world.Project:D}/input/{artifact:D}"),
            ("hash", "sha256:" + new string('a', 64)),
        ];
        await using var scope = await AppAsync(world, world.Org);

        if (refusedBy is null)
        {
            (await scope.ExecuteAsync(insert, parameters)).ShouldBe(1);
            return;
        }

        var error = await scope.CaptureErrorAsync(insert, parameters);
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        error.ConstraintName.ShouldBe(refusedBy);
    }

    [Fact]
    public async Task MetadataPurge_KeepsTheDeletedPatchACandidateNames_AndRemovesTheOther()
    {
        var world = await StartAsync();
        var named = await SeedDeletedPatchAsync(world);
        var unnamed = await SeedDeletedPatchAsync(world);
        await using (var app = await AppAsync(world, world.Org))
        {
            await InsertAsync(app, world with { Base = world.Base with { ArtifactId = named } });
            await app.CommitAsync();
        }

        var (removed, referenced) = await PurgeAsync(world);

        (removed, referenced).ShouldBe((1, 1));
        (await fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.artifact where id = '{named:D}'")).ShouldBe(1);
        (await fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.artifact where id = '{unnamed:D}'")).ShouldBe(0);
    }

    private static async Task<Guid> InsertAsync(TenantScope scope, World world, string? hash = null)
    {
        var id = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            HealingLlmParentSeeder.InsertCandidateSql,
            HealingLlmParentSeeder.CandidateParameters(
                id, world.Org, world.Project, world.Incident, world.Base, hash));
        return id;
    }

    private Task<TenantScope> AppAsync(World world, Guid org) =>
        TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), org);

    private async Task<World> StartAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var slug = Unique.Slug("candidate");

        await using (var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database)))
        {
            await owner.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@id, @slug, @slug)",
                ("id", org), ("slug", slug));
            await owner.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @slug, @slug)",
                ("id", project), ("org_id", org), ("slug", slug));
            await owner.CommitAsync();
        }

        return new World(
            database,
            org,
            project,
            await HealingLlmParentSeeder.SeedIncidentAsync(fixture, database, org, project),
            await HealingLlmParentSeeder.SeedBaseAsync(fixture, database, org, project));
    }

    /// <summary>A run-less patch artifact old enough for the metadata purge and already deleted.</summary>
    private async Task<Guid> SeedDeletedPatchAsync(World world)
    {
        var id = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.artifact
                (id, org_id, project_id, kind, object_key, media_type, bytes, checksum, sensitivity, scan_state, state,
                 created_at)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', 'patch',
                    'org/{world.Org:D}/project/{world.Project:D}/input/{id:D}', 'application/json', 10,
                    'sha256:{new string('a', 64)}', 'sensitive', 'clean', 'deleted', now() - interval '200 days')
            """);
        return id;
    }

    private async Task<(int Removed, int Referenced)> PurgeAsync(World world)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = await fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "set role evidgate_worker_sched; "
            + "select removed, referenced from evidgate.purge_artifact_metadata(@org, 90, now(), 10, false)";
        command.Parameters.AddWithValue("org", world.Org);
        await using var reader = await command.ExecuteReaderAsync(token);
        (await reader.ReadAsync(token)).ShouldBeTrue();
        return (reader.GetInt32(0), reader.GetInt32(1));
    }
}
