using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Migration 0148 through a real PostgreSQL: <c>public.authoring_generation</c>'s shape, composite keys and
/// deferred AI-call reference, FORCE RLS narrowed to the connection's project, column-scoped grants, and the
/// guard trigger (the declared state edges, frozen identities, terminal freeze with the one late write on a
/// canceled row, DELETE for the owner alone).
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationRunSchemaTests(PostgresTenancyFixture fixture)
{
    private const string Table = "public.authoring_generation";
    private static readonly string Hash = "sha256:" + new string('a', 64);

    private const string InsertApp = """
        insert into public.authoring_generation
            (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
             output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
             idempotency_key, request_hash, requested_by)
        values (@id, @org, @project, @action, @intakes::jsonb, @refs::jsonb, '{}', '{}',
             @okind, 'v1', 'v1', @tier, 'model-a', @hash, @hash,
             @key, @hash, @member)
        """;

    private const string InsertOwner = """
        insert into public.authoring_generation
            (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
             output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
             idempotency_key, request_hash, requested_by, state, progress, ai_run_id, cost_micro, cache_hit,
             outcome_code, error, output_refs, started_at, finished_at, accepted_at, accepted_by, accepted_refs)
        values (@id, @org, @project, @action, @intakes::jsonb, @refs::jsonb, '{}', '{}',
             @okind, 'v1', 'v1', @tier, 'model-a', @hash, @hash,
             @key, @hash, @member, @state, @progress::jsonb, @ai_run, @cost, @hit,
             @outcome, @error::jsonb, @outputs::jsonb, @started, @finished, @accepted_at::timestamptz, @accepted_by,
             @accepted_refs::jsonb)
        """;

    private const string InsertCall = """
        insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
        values (@id, @org, @project, 'authoring_generation', 'test-model', 'v1', 'ok')
        """;

    // ------------------------------------------------------------------ shape: RLS, grants, keys, indexes

    /// <summary>FORCE RLS, the two policies, the column grants, the two indexes and the deferred AI-call key.</summary>
    [Fact]
    public async Task Shape_ForcesRlsGrantsTheDeclaredColumnsAndDefersTheRunKey()
    {
        var database = await fixture.SharedDatabaseAsync();
        (await fixture.RowSecurityAsync(database, Table)).ShouldBe((true, true));
        (await fixture.HasTablePrivilegeAsync(database, "evidgate_app", Table, "SELECT")).ShouldBeTrue();
        (await fixture.HasTablePrivilegeAsync(database, "evidgate_app", Table, "DELETE")).ShouldBeFalse();
        foreach (var role in new[] { "evidgate_operator", "evidgate_worker_sched" })
        {
            (await fixture.HasTablePrivilegeAsync(database, role, Table, "SELECT")).ShouldBeFalse(role);
        }

        (await fixture.ScalarAsync<long>(
            database,
            "select count(*) from pg_policies where schemaname = 'public' and tablename = 'authoring_generation' "
            + "and roles::text[] <@ array['evidgate_app', 'evidgate_owner']")).ShouldBe(2L);
        (await fixture.ScalarAsync<long>(
            database,
            "select count(*) from pg_policies where schemaname = 'public' and tablename = 'authoring_generation' "
            + "and policyname = 'authoring_generation_app_tenant' and qual like '%current_project_id%'")).ShouldBe(1L);

        var indexes = await fixture.IndexesAsync(database, Table);
        indexes.ShouldContain(index => index.Contains("(org_id, project_id, created_at DESC, id DESC)", StringComparison.Ordinal));
        indexes.ShouldContain(index => index.Contains("(org_id, project_id, state)", StringComparison.Ordinal));

        (await fixture.ScalarAsync<string>(
            database,
            "select condeferrable::text || ',' || condeferred::text from pg_constraint where conname = 'authoring_generation_ai_run_fk'"))
            .ShouldBe("true,true");
        (await fixture.ScalarAsync<bool>(
            database,
            "select exists (select 1 from pg_constraint where conname = 'healing_llm_call_org_id_key' "
            + "and conrelid = 'public.healing_llm_call'::regclass and contype = 'u')")).ShouldBeTrue();

        foreach (var (column, insert, update) in new[]
        {
            ("id", true, false), ("org_id", true, false), ("project_id", true, false), ("action", true, false),
            ("intake_ids", true, false), ("input_refs", true, false), ("ai_settings_ref", true, false),
            ("role_profile_ref", true, false), ("output_kind", true, false), ("output_schema_version", true, false),
            ("prompt_version", true, false), ("model_tier", true, false), ("model", true, false),
            ("input_hash", true, false), ("cache_key", true, false), ("idempotency_key", true, false),
            ("request_hash", true, false), ("requested_by", true, false), ("state", false, true),
            ("ai_run_id", false, true), ("cost_micro", false, true), ("cache_hit", false, true),
            ("outcome_code", false, true), ("error", false, true), ("output_refs", false, true),
            ("progress", false, true), ("started_at", false, true), ("finished_at", false, true),
            ("accepted_at", false, false), ("accepted_by", false, false), ("accepted_refs", false, false),
            ("created_at", false, false),
        })
        {
            (await fixture.ScalarAsync<bool>(database, $"select has_column_privilege('evidgate_app', '{Table}', '{column}', 'INSERT')"))
                .ShouldBe(insert, $"insert {column}");
            (await fixture.ScalarAsync<bool>(database, $"select has_column_privilege('evidgate_app', '{Table}', '{column}', 'UPDATE')"))
                .ShouldBe(update, $"update {column}");
        }
    }

    // ------------------------------------------------------------------ rows: isolation, composite keys, idempotency

    /// <summary>A committed row is visible to its org, hidden without a tenant or under another project, and the keys isolate tenants.</summary>
    [Fact]
    public async Task Rows_AreScopedByOrgAndProjectAndKeyedPerProject()
    {
        var w = await SeedAsync();
        var id = Guid.CreateVersion7();
        var key = "key-" + Guid.NewGuid().ToString("N");
        await using (var app = await AppAsync(w))
        {
            (await app.ExecuteAsync(InsertApp, Row(w, id, key))).ShouldBe(1);
            (await app.ScalarAsync<string>("select state from public.authoring_generation where id = @id", ("id", id))).ShouldBe("queued");
            (await app.ScalarAsync<string>("select progress::text from public.authoring_generation where id = @id", ("id", id))).ShouldBe("{\"stage\": \"queued\"}");
            await app.CommitAsync();
        }

        foreach (var (org, project) in new (Guid?, Guid?)[]
        {
            (w.Org, null), (w.Org, w.Project), (w.Org, w.Sibling), (null, null), (Guid.CreateVersion7(), null), (w.OrgB, w.ProjectB),
        })
        {
            await using var reader = await TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), org, project);
            (await reader.ScalarAsync<long>("select count(*) from public.authoring_generation where id = @id", ("id", id)))
                .ShouldBe(org == w.Org && (project is null || project == w.Project) ? 1L : 0L, $"org {org} project {project}");
        }

        await using var check = await AppAsync(w);
        await RefusesAsync(check, InsertApp, "23505", Row(w, Guid.CreateVersion7(), key));
        // The same key in the sibling project and in another org is a different request.
        var siblingKey = With(Row(w, Guid.CreateVersion7(), key), ("project", w.Sibling));
        await using (var sibling = await TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), w.Org, w.Sibling))
        {
            (await sibling.ExecuteAsync(InsertApp, siblingKey)).ShouldBe(1);
        }

        await using (var other = await TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), w.OrgB, w.ProjectB))
        {
            (await other.ExecuteAsync(InsertApp, With(Row(w, Guid.CreateVersion7(), key), ("org", w.OrgB), ("project", w.ProjectB), ("member", w.ForeignMember)))).ShouldBe(1);
        }

        // A project-scoped connection cannot write a sibling project's row.
        await using (var narrowed = await TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), w.Org, w.Sibling))
        {
            await RefusesAsync(narrowed, InsertApp, "42501", Row(w, Guid.CreateVersion7(), "narrowed"));
        }
    }

    /// <summary>Rows across orgs and projects are refused, and the AI-call key stays deferred until commit.</summary>
    [Fact]
    public async Task Rows_CompositeKeysIsolateTenantsAndTheRunKeyIsDeferred()
    {
        var w = await SeedAsync();
        await using var check = await AppAsync(w);
        await RefusesAsync(check, InsertApp, "42501", Row(w, Guid.CreateVersion7(), "k-org", org: w.OrgB));
        // Foreign project, missing membership and foreign membership are refused by the composite keys.
        await RefusesAsync(check, InsertApp, "23503", Row(w, Guid.CreateVersion7(), "k-a", project: w.ProjectB));
        await RefusesAsync(check, InsertApp, "23503", Row(w, Guid.CreateVersion7(), "k-b", project: Guid.CreateVersion7()));
        await RefusesAsync(check, InsertApp, "23503", With(Row(w, Guid.CreateVersion7(), "k-d"), ("member", Guid.CreateVersion7())));
        await RefusesAsync(check, InsertApp, "23503", With(Row(w, Guid.CreateVersion7(), "k-e"), ("member", w.ForeignMember)));

        // A valid row naming a foreign org call is accepted on statement and refused at commit by the deferred key.
        var callB = await NewCallAsync(w.Database, w.OrgB, w.ProjectB);
        await using (var scope = await AppAsync(w))
        {
            var rowId = Guid.CreateVersion7();
            (await scope.ExecuteAsync(InsertApp, Row(w, rowId, "late-fk"))).ShouldBe(1);
            (await scope.ExecuteAsync("update public.authoring_generation set state = 'running', started_at = now(), ai_run_id = @call where id = @id", ("call", callB), ("id", rowId))).ShouldBe(1);
            var error = await Should.ThrowAsync<PostgresException>(() => scope.CommitAsync());
            error.SqlState.ShouldBe("23503");
            error.ConstraintName.ShouldBe("authoring_generation_ai_run_fk");
        }
    }

    // ------------------------------------------------------------------ guard: insert shape and identity

    /// <summary>The owner is not limited by grants, so it reaches the guard: an insert is queued and empty, and identity never changes.</summary>
    [Fact]
    public async Task Guard_RefusesProducedInsertValuesAndEveryIdentityChange()
    {
        var w = await SeedAsync();
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(w.Database));
        var call = await NewCallAsync(w.Database, w.Org, w.Project);

        var valid = OwnerRow(w, Guid.CreateVersion7(), "owner-ok");
        (await owner.ExecuteAsync(InsertOwner, valid)).ShouldBe(1);

        foreach (var (name, value) in new (string, object)[]
        {
            ("state", "running"), ("progress", "{\"stage\":\"generate\"}"), ("ai_run", call), ("cost", 3L),
            ("hit", true), ("outcome", "ok"), ("error", "{}"), ("outputs", "[{\"entity_kind\":\"x\"}]"),
            ("started", DateTimeOffset.UtcNow),
        })
        {
            await RefusesAsync(owner, InsertOwner, "23514", With(valid, (name, value), ("id", Guid.CreateVersion7()), ("key", "owner-" + name)));
        }

        var id = Guid.CreateVersion7();
        var row = Row(w, id, "identity");
        (await owner.ExecuteAsync(InsertApp, row)).ShouldBe(1);
        foreach (var set in new[]
        {
            "id = gen_random_uuid()", "org_id = gen_random_uuid()", $"project_id = '{w.Sibling}'", "action = 'translate'",
            "intake_ids = '[]'", "input_refs = '{\"x\":1}'", "ai_settings_ref = '{\"x\":1}'", "role_profile_ref = '{\"x\":1}'",
            "output_kind = 'test_case'", "output_schema_version = 'v2'", "prompt_version = 'v2'", "model_tier = 'large'",
            "model = 'model-b'", "input_hash = 'sha256:' || repeat('b', 64)", "cache_key = 'sha256:' || repeat('b', 64)",
            "idempotency_key = 'other'", "request_hash = 'sha256:' || repeat('b', 64)", "requested_by = null",
            "created_at = created_at - interval '1 day'",
        })
        {
            var error = await RefusesAsync(owner, Update(set), "23514", ("id", id));
            error.MessageText.ShouldContain("authoring_generation_immutable", Case.Sensitive, set);
        }

        await using var app = await AppAsync(w);
        foreach (var set in new[] { "action = 'translate'", "idempotency_key = 'other'", "created_at = now()", "accepted_at = now()", "accepted_by = null" })
        {
            await RefusesAsync(app, Update(set), "42501", ("id", id));
        }
    }

    // ------------------------------------------------------------------ guard: edges and terminal freeze

    /// <summary>The declared edges pass; every other edge is refused, and once finished the row is frozen.</summary>
    [Fact]
    public async Task Edges_FollowTheTableAndTerminalRowsStayFrozen()
    {
        var w = await SeedAsync();
        await using var app = await AppAsync(w);

        var finished = Guid.CreateVersion7();
        (await app.ExecuteAsync(InsertApp, Row(w, finished, "run-ok"))).ShouldBe(1);
        (await app.ExecuteAsync(Update("state = 'queued'"), ("id", finished))).ShouldBe(1);
        await RefusesAsync(app, Update("state = 'succeeded', outcome_code = 'ok', finished_at = now()"), "23514", ("id", finished));
        await RefusesAsync(app, Update("state = 'failed', outcome_code = 'error', finished_at = now()"), "23514", ("id", finished));
        (await app.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", finished))).ShouldBe(1);
        await RefusesAsync(app, Update("state = 'queued'"), "23514", ("id", finished));
        await RefusesAsync(app, Update("state = 'succeeded', outcome_code = 'timeout', finished_at = now()"), "23514", ("id", finished));
        await RefusesAsync(app, Update("state = 'succeeded', outcome_code = 'cache_hit'"), "23514", ("id", finished));
        (await app.ExecuteAsync(Update("progress = '{\"stage\":\"validate\"}'"), ("id", finished))).ShouldBe(1);
        (await app.ExecuteAsync(Update("state = 'succeeded', outcome_code = 'ok', finished_at = now(), output_refs = '[{\"entity_kind\":\"checklist_item\"}]'"), ("id", finished))).ShouldBe(1);
        foreach (var set in new[]
        {
            "progress = '{\"stage\":\"generate\"}'", "state = 'failed', outcome_code = 'error'", "outcome_code = 'cache_hit'",
            "finished_at = finished_at + interval '1 second'", "error = '{}'", "cost_micro = 1",
        })
        {
            var error = await RefusesAsync(app, Update(set), "23514", ("id", finished));
            error.MessageText.ShouldContain("authoring_generation_state_invalid", Case.Sensitive, set);
        }

        var canceled = Guid.CreateVersion7();
        (await app.ExecuteAsync(InsertApp, Row(w, canceled, "run-cancel"))).ShouldBe(1);
        (await app.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", canceled))).ShouldBe(1);
        (await app.ExecuteAsync(Update("state = 'canceled', outcome_code = 'canceled', finished_at = now()"), ("id", canceled))).ShouldBe(1);
        await RefusesAsync(app, Update("state = 'failed', outcome_code = 'error'"), "23514", ("id", canceled));

        var blocked = Guid.CreateVersion7();
        (await app.ExecuteAsync(InsertApp, Row(w, blocked, "run-blocked"))).ShouldBe(1);
        await RefusesAsync(app, Update("state = 'blocked', outcome_code = 'blocked_no_optin', finished_at = now()"), "23514", ("id", blocked));
        (await app.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", blocked))).ShouldBe(1);
        await RefusesAsync(app, Update("state = 'canceled', outcome_code = 'error', finished_at = now()"), "23514", ("id", blocked));
        await RefusesAsync(app, Update("state = 'canceled', finished_at = now()"), "23514", ("id", blocked));
        (await app.ExecuteAsync(Update("state = 'blocked', outcome_code = 'blocked_no_optin', finished_at = now()"), ("id", blocked))).ShouldBe(1);
        await app.CommitAsync();
    }

    /// <summary>Coupling checks, value bounds, the running start column and the app-role delete refusal.</summary>
    [Fact]
    public async Task Checks_BoundValuesAndStatesAndAppCannotDelete()
    {
        var w = await SeedAsync();
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(w.Database));
        foreach (var (name, value) in new (string, object)[]
        {
            ("intakes", "{}"), ("intakes", "[" + string.Join(",", Enumerable.Repeat("1", 11)) + "]"),
            ("action", "bogus"), ("okind", "bogus"), ("tier", "huge"), ("hash", "not-a-hash"),
            ("progress", "{\"stage\":\"bogus\"}"), ("progress", "[]"), ("error", "[]"), ("outputs", "{}"),
            ("finished", DateTimeOffset.UtcNow), ("outcome", "ok"),
        })
        {
            await RefusesAsync(owner, InsertOwner, "23514", With(OwnerRow(w, Guid.CreateVersion7(), "check-" + name), (name, value), ("key", "check-" + Guid.NewGuid().ToString("N"))));
        }

        await RefusesAsync(owner, InsertApp, "23514", With(Row(w, Guid.CreateVersion7(), "long-key"), ("key", new string('k', 201))));
        await RefusesAsync(owner, InsertApp, "23514", With(Row(w, Guid.CreateVersion7(), "long-model"), ("model", new string('m', 201))));

        var id = Guid.CreateVersion7();
        (await owner.ExecuteAsync(InsertApp, Row(w, id, "bounds"))).ShouldBe(1);
        await RefusesAsync(owner, Update("state = 'running'"), "23514", ("id", id));
        await RefusesAsync(owner, Update("state = 'running', started_at = now(), cost_micro = -1"), "23514", ("id", id));
        await RefusesAsync(owner, Update("finished_at = now()"), "23514", ("id", id));
        await RefusesAsync(owner, Update("outcome_code = 'ok'"), "23514", ("id", id));
        await RefusesAsync(owner, Update("state = 'running', started_at = now(), progress = '{\"stage\":\"bogus\"}'"), "23514", ("id", id));
        await owner.CommitAsync();

        await using (var app = await AppAsync(w))
        {
            await RefusesAsync(app, "delete from public.authoring_generation where id = @id", "42501", ("id", id));
            await app.CommitAsync();
        }

        await using (var cleanup = await TenantScope.BeginAsync(fixture.OwnerConnectionString(w.Database)))
        {
            (await cleanup.ExecuteAsync("delete from public.authoring_generation where org_id = @org", ("org", w.Org))).ShouldBeGreaterThan(0);
            (await cleanup.ExecuteAsync("delete from public.authoring_generation where org_id = @org", ("org", w.OrgB))).ShouldBe(1);
            await cleanup.CommitAsync();
        }
    }

    // ------------------------------------------------------------------ the one canceled-row late write

    /// <summary>
    /// A canceled run whose call was in flight takes ai_run_id and cost_micro together, once; every other late
    /// write, a partial one and a second one are refused, and the foreign key stays deferred.
    /// </summary>
    [Fact]
    public async Task CanceledLateWrite_IsAcceptedOnceAndNothingElseMoves()
    {
        var w = await SeedAsync();
        var call = await NewCallAsync(w.Database, w.Org, w.Project);
        var id = Guid.CreateVersion7();
        await using (var seed = await AppAsync(w))
        {
            (await seed.ExecuteAsync(InsertApp, Row(w, id, "cancel-late"))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", id))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'canceled', outcome_code = 'canceled', finished_at = now()"), ("id", id))).ShouldBe(1);
            await seed.CommitAsync();
        }

        var parked = Guid.CreateVersion7();
        await using (var seed = await AppAsync(w))
        {
            (await seed.ExecuteAsync(InsertApp, Row(w, parked, "cancel-other"))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", parked))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'canceled', outcome_code = 'canceled', finished_at = now()"), ("id", parked))).ShouldBe(1);
            await seed.CommitAsync();
        }

        await using (var app = await AppAsync(w))
        {
            foreach (var (set, args) in new[]
            {
                ("cost_micro = 5", new (string, object)[] { ("id", parked) }),
                ("ai_run_id = @call", new (string, object)[] { ("id", parked), ("call", call) }),
                ("progress = '{\"stage\":\"generate\"}'", new (string, object)[] { ("id", parked) }),
                ("output_refs = '[]', error = null", new (string, object)[] { ("id", parked) }),
            })
            {
                await RefusesAsync(app, Update(set), "23514", args);
            }

            foreach (var set in new[]
            {
                "ai_run_id = @call, cost_micro = 5, progress = '{\"stage\":\"generate\"}'",
                "ai_run_id = @call, cost_micro = 5, output_refs = '[{\"entity_kind\":\"checklist_item\"}]'",
                "ai_run_id = @call, cost_micro = 5, finished_at = now()",
                "ai_run_id = @call, cost_micro = 5, state = 'failed'",
            })
            {
                await RefusesAsync(app, Update(set), "23514", ("id", parked), ("call", call));
            }

            // The foreign key is deferred: a nonexistent call passes the statement and fails only when forced.
            await app.ExecuteAsync("set constraints authoring_generation_ai_run_fk immediate");
            await RefusesAsync(app, Update("ai_run_id = @call, cost_micro = 5"), "23503", ("id", parked), ("call", Guid.CreateVersion7()));
            await app.CommitAsync();
        }
    }

    /// <summary>After the late write the canceled row is frozen again: no cost, call or progress change passes.</summary>
    [Fact]
    public async Task CanceledLateWrite_FreezesTheRowAfterTheOneException()
    {
        var w = await SeedAsync();
        var call = await NewCallAsync(w.Database, w.Org, w.Project);
        var otherCall = await NewCallAsync(w.Database, w.Org, w.Project);
        var id = Guid.CreateVersion7();
        await using (var seed = await AppAsync(w))
        {
            (await seed.ExecuteAsync(InsertApp, Row(w, id, "cancel-done"))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'running', started_at = now()"), ("id", id))).ShouldBe(1);
            (await seed.ExecuteAsync(Update("state = 'canceled', outcome_code = 'canceled', finished_at = now()"), ("id", id))).ShouldBe(1);
            await seed.CommitAsync();
        }

        await using (var first = await AppAsync(w))
        {
            (await first.ExecuteAsync(Update("ai_run_id = @call, cost_micro = 25"), ("id", id), ("call", call))).ShouldBe(1);
            (await first.ScalarAsync<int>("select version from public.authoring_generation where id = @id", ("id", id))).ShouldBe(4);
            await first.CommitAsync();
        }

        await using var app = await AppAsync(w);
        await RefusesAsync(app, Update("cost_micro = 30"), "23514", ("id", id));
        await RefusesAsync(app, Update("ai_run_id = @call"), "23514", ("id", id), ("call", otherCall));
        await RefusesAsync(app, Update("ai_run_id = @call, cost_micro = 30"), "23514", ("id", id), ("call", otherCall));
        await RefusesAsync(app, Update("progress = '{\"stage\":\"validate\"}'"), "23514", ("id", id));
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<PostgresException> RefusesAsync(
        TenantScope scope,
        string sql,
        string sqlState,
        params (string Name, object Value)[] args)
    {
        await scope.ExecuteAsync("savepoint before_probe");
        var error = await scope.CaptureErrorAsync(sql, args);
        error.SqlState.ShouldBe(sqlState, error.MessageText);
        await scope.ExecuteAsync("rollback to savepoint before_probe; release savepoint before_probe");
        return error;
    }

    private static string Update(string set) => $"update public.authoring_generation set {set} where id = @id";

    private static (string Name, object Value)[] With((string Name, object Value)[] args, params (string Name, object Value)[] overrides) =>
        [.. args.Where(arg => overrides.All(o => o.Name != arg.Name)), .. overrides];

    private static (string Name, object Value)[] Row(World w, Guid id, string key, Guid? org = null, Guid? project = null, Guid? member = null) =>
    [
        ("id", id), ("org", org ?? w.Org), ("project", project ?? w.Project), ("member", member ?? w.Member),
        ("action", "checklist"), ("intakes", "[]"), ("refs", "{\"feature_node_id\":\"" + Guid.NewGuid() + "\"}"),
        ("okind", "checklist"), ("tier", "small"), ("hash", Hash), ("key", key),
    ];

    private static (string Name, object Value)[] OwnerRow(World w, Guid id, string key) =>
    [
        .. Row(w, id, key),
        ("state", "queued"), ("progress", "{\"stage\": \"queued\"}"), ("ai_run", DBNull.Value),
        ("cost", DBNull.Value), ("hit", false), ("outcome", DBNull.Value), ("error", DBNull.Value),
        ("outputs", "[]"), ("started", DBNull.Value), ("finished", DBNull.Value),
        ("accepted_at", DBNull.Value), ("accepted_by", DBNull.Value), ("accepted_refs", DBNull.Value),
    ];

    private Task<TenantScope> AppAsync(World w) => TenantScope.BeginAsync(fixture.AppConnectionString(w.Database), w.Org);

    private async Task<Guid> NewCallAsync(string database, Guid org, Guid project)
    {
        var id = Guid.CreateVersion7();
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        (await owner.ExecuteAsync(InsertCall, ("id", id), ("org", org), ("project", project))).ShouldBe(1);
        await owner.CommitAsync();
        return id;
    }

    private sealed record World(string Database, Guid Org, Guid OrgB, Guid Project, Guid ProjectB, Guid Sibling, Guid Member, Guid ForeignMember);

    private async Task<World> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var projectB = Guid.CreateVersion7();
        var sibling = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var userB = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var foreignMember = Guid.CreateVersion7();

        await using var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        foreach (var (orgId, memberId, userId) in new[] { (org, member, user), (orgB, foreignMember, userB) })
        {
            await seed.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@org, 'gen', @slug)",
                ("org", orgId), ("slug", Unique.Slug("gen")));
            await seed.ExecuteAsync(
                "insert into public.\"user\" (id, email) values (@user, @email)",
                ("user", userId), ("email", $"gen-{userId:N}@example.test"));
            await seed.ExecuteAsync(
                "insert into public.membership (id, org_id, user_id, invited_email, status) values (@id, @org, @user, @email, 'active')",
                ("id", memberId), ("org", orgId), ("user", userId), ("email", $"gen-{userId:N}@example.test"));
        }

        foreach (var (id, orgId, name, slug, prefix) in new[]
        {
            (project, org, "Shop", "shop", "SHOP"), (sibling, org, "Other", "other", "OTHR"), (projectB, orgB, "Second", "second", "SCND"),
        })
        {
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug, case_prefix) values (@id, @org, @name, @slug, @prefix)",
                ("id", id), ("org", orgId), ("name", name), ("slug", slug), ("prefix", prefix));
        }

        await seed.CommitAsync();
        return new World(database, org, orgB, project, projectB, sibling, member, foreignMember);
    }
}
