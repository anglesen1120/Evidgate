using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generation guard's accept and late-record edges against a real PostgreSQL: every allowed finished-row edge
/// passes and every other finished-row change is refused. Each refused statement runs in its own transaction so a
/// refusal can never poison the next one.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationAcceptGuardTests(PostgresTenancyFixture fixture)
{
    private static readonly string Hash = "sha256:" + new string('a', 64);

    private const string Insert = """
        insert into public.authoring_generation
            (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
             output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
             idempotency_key, request_hash, requested_by)
        values (@id, @org, @project, 'checklist', '[]', '{}', '{}', '{}',
             'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash,
             @key, @hash, @member)
        """;

    private const string Running = "update public.authoring_generation set state = 'running', started_at = now() where id = @id";

    private sealed record World(string Database, Guid Org, Guid Project, Guid Member, Guid Call);

    private Task<TenantScope> OwnerAsync(World world) =>
        TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));

    private async Task<World> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var call = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        await seed.ExecuteAsync("insert into public.organization (id, name, slug) values (@org, 'gen', @slug)", ("org", org), ("slug", Unique.Slug("gen")));
        await seed.ExecuteAsync("insert into public.\"user\" (id, email) values (@user, @email)", ("user", user), ("email", $"gen-{user:N}@example.test"));
        await seed.ExecuteAsync(
            "insert into public.membership (id, org_id, user_id, invited_email, status) values (@id, @org, @user, @email, 'active')",
            ("id", member), ("org", org), ("user", user), ("email", $"gen-{user:N}@example.test"));
        await seed.ExecuteAsync("insert into public.project (id, org_id, name, slug) values (@id, @org, 'Shop', @slug)", ("id", project), ("org", org), ("slug", Unique.Slug("shop")));
        await seed.ExecuteAsync(
            "insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status) values (@id, @org, @project, 'authoring_generation', 'model-a', 'v1', 'ok')",
            ("id", call), ("org", org), ("project", project));
        await seed.CommitAsync();
        return new World(database, org, project, member, call);
    }

    private async Task<Guid> InsertRowAsync(World world, string key)
    {
        var id = Guid.CreateVersion7();
        await using var scope = await OwnerAsync(world);
        (await scope.ExecuteAsync(Insert, Args(world, id, key))).ShouldBe(1);
        await scope.CommitAsync();
        return id;
    }

    private async Task<Guid> RowAsync(World world, string state)
    {
        var id = await InsertRowAsync(world, "row-" + Guid.NewGuid().ToString("N"));
        await using var scope = await OwnerAsync(world);
        if (state != "queued")
        {
            (await scope.ExecuteAsync(Running, ("id", id))).ShouldBe(1);
        }

        var finish = state switch
        {
            "queued" or "running" => null,
            "succeeded" => "state = 'succeeded', outcome_code = 'ok', finished_at = now(), output_refs = '[]'::jsonb",
            "failed" => "state = 'failed', outcome_code = 'error', finished_at = now()",
            "blocked" => "state = 'blocked', outcome_code = 'blocked_no_optin', finished_at = now()",
            "canceled" => "state = 'canceled', outcome_code = 'canceled', finished_at = now()",
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        };
        if (finish is not null)
        {
            (await scope.ExecuteAsync($"update public.authoring_generation set {finish} where id = @id", ("id", id))).ShouldBe(1);
        }

        await scope.CommitAsync();
        return id;
    }

    private async Task<Guid> AcceptedRowAsync(World world, Guid? acceptedBy = null)
    {
        var id = await RowAsync(world, "succeeded");
        var refs = Refs(Guid.CreateVersion7());
        await using var scope = await OwnerAsync(world);
        (await scope.ExecuteAsync(
            "update public.authoring_generation set accepted_at = now(), accepted_by = @by, accepted_refs = @refs::jsonb where id = @id",
            ("id", id), ("by", acceptedBy ?? world.Member), ("refs", refs))).ShouldBe(1);
        await scope.CommitAsync();
        return id;
    }

    private async Task<Guid> LateFailedRowAsync(World world, string state = "failed")
    {
        var id = await RowAsync(world, state);
        await using var scope = await OwnerAsync(world);
        (await scope.ExecuteAsync(
            "update public.authoring_generation set cost_micro = 500, ai_run_id = @call where id = @id",
            ("id", id), ("call", world.Call))).ShouldBe(1);
        await scope.CommitAsync();
        return id;
    }

    private async Task<PostgresException> RefusesAsync(World world, string sql, params (string Name, object Value)[] args)
    {
        await using var scope = await OwnerAsync(world);
        var error = await scope.CaptureErrorAsync(sql, args);
        error.SqlState.ShouldBe("23514", error.MessageText);
        error.MessageText.ShouldContain("authoring_generation_state_invalid");
        return error;
    }

    private static string Refs(params Guid[] entityIds) =>
        "["
        + string.Join(",", entityIds.Select(id => string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"entity_kind\":\"checklist_item\",\"entity_id\":\"{id:D}\",\"version_id\":\"{Guid.CreateVersion7():D}\",\"version_no\":2}}")))
        + "]";

    private static (string Name, object Value)[] Args(World world, Guid id, string key) =>
    [
        ("id", id), ("org", world.Org), ("project", world.Project), ("member", world.Member),
        ("hash", Hash), ("key", key),
    ];

    private static string Update(string set) => $"update public.authoring_generation set {set} where id = @id";

    [Fact]
    public async Task Accept_FirstThenLargerSetOnSucceededRowPasses()
    {
        var world = await SeedAsync();
        var id = await RowAsync(world, "succeeded");
        var first = Refs(Guid.CreateVersion7());
        await using var scope = await OwnerAsync(world);
        (await scope.ExecuteAsync(
            "update public.authoring_generation set accepted_at = now(), accepted_by = @by, accepted_refs = @refs::jsonb where id = @id",
            ("id", id), ("by", world.Member), ("refs", first))).ShouldBe(1);
        var acceptedAt = await scope.ScalarAsync<DateTime>("select accepted_at from public.authoring_generation where id = @id", ("id", id));

        var larger = first[..^1] + "," + Refs(Guid.CreateVersion7())[1..];
        (await scope.ExecuteAsync(
            "update public.authoring_generation set accepted_at = @at, accepted_by = @by, accepted_refs = @refs::jsonb where id = @id",
            ("id", id), ("at", acceptedAt), ("by", world.Member), ("refs", larger))).ShouldBe(1);
        (await scope.ScalarAsync<int>("select jsonb_array_length(accepted_refs) from public.authoring_generation where id = @id", ("id", id))).ShouldBe(2);
        await scope.CommitAsync();
    }

    [Fact]
    public async Task Accept_OnNonSucceededRowIsRefused()
    {
        var world = await SeedAsync();
        foreach (var state in new[] { "queued", "running", "failed", "blocked", "canceled" })
        {
            var id = await RowAsync(world, state);
            await RefusesAsync(
                world,
                Update("accepted_at = now(), accepted_by = @by, accepted_refs = '[]'::jsonb"),
                ("id", id), ("by", world.Member));
        }
    }

    [Fact]
    public async Task Accept_ShrinkingRefsOrChangingFirstIdentityIsRefused()
    {
        var world = await SeedAsync();
        var id = await AcceptedRowAsync(world);
        var kept = Refs(Guid.CreateVersion7());
        await using var scope = await OwnerAsync(world);
        var at = await scope.ScalarAsync<DateTime>("select accepted_at from public.authoring_generation where id = @id", ("id", id));
        var firstRef = await scope.ScalarAsync<string>("select accepted_refs ->> 0 from public.authoring_generation where id = @id", ("id", id));

        // A second accept that drops the first entry is refused.
        await RefusesAsync(world, Update("accepted_at = @at, accepted_by = @by, accepted_refs = @refs::jsonb"), ("id", id), ("at", at), ("by", world.Member), ("refs", kept));
        // Changing the first acceptance's time or member is refused.
        await RefusesAsync(world, Update("accepted_at = accepted_at + interval '1 second'"), ("id", id));
        await RefusesAsync(world, Update("accepted_by = null"), ("id", id));
        await RefusesAsync(world, Update("accepted_by = gen_random_uuid()"), ("id", id));
        // Replacing the whole array with the same length but a different element is not a superset.
        var other = Refs(Guid.CreateVersion7());
        await RefusesAsync(world, Update("accepted_at = @at, accepted_by = @by, accepted_refs = @refs::jsonb"), ("id", id), ("at", at), ("by", world.Member), ("refs", other));
        // Keeping the first entry and adding one is accepted.
        var superset = "[" + firstRef + "," + Refs(Guid.CreateVersion7())[1..];
        (await scope.ExecuteAsync("update public.authoring_generation set accepted_at = @at, accepted_by = @by, accepted_refs = @refs::jsonb where id = @id", ("id", id), ("at", at), ("by", world.Member), ("refs", superset))).ShouldBe(1);
        await scope.CommitAsync();
    }

    [Fact]
    public async Task LateRecord_OnFailedAndCanceledRowsSetsCostAndCallOnce()
    {
        var world = await SeedAsync();
        foreach (var state in new[] { "failed", "canceled" })
        {
            var id = await RowAsync(world, state);
            await using (var scope = await OwnerAsync(world))
            {
                (await scope.ExecuteAsync(
                    "update public.authoring_generation set cost_micro = 500, ai_run_id = @call where id = @id",
                    ("id", id), ("call", world.Call))).ShouldBe(1);
                (await scope.ScalarAsync<long>("select cost_micro from public.authoring_generation where id = @id", ("id", id))).ShouldBe(500);
                await scope.CommitAsync();
            }

            await RefusesAsync(world, Update("cost_micro = 600"), ("id", id));
            await RefusesAsync(world, Update("cost_micro = 500, ai_run_id = null"), ("id", id));
        }
    }

    [Fact]
    public async Task LateRecord_IsRefusedOnSucceededBlockedUnstartedAndAfterFirstRecord()
    {
        var world = await SeedAsync();
        var succeeded = await RowAsync(world, "succeeded");
        await RefusesAsync(world, Update("cost_micro = 500"), ("id", succeeded));
        await RefusesAsync(world, Update("cost_micro = 500, ai_run_id = @call"), ("id", succeeded), ("call", world.Call));

        var blocked = await RowAsync(world, "blocked");
        await RefusesAsync(world, Update("cost_micro = 500"), ("id", blocked));
        await RefusesAsync(world, Update("cost_micro = 500, ai_run_id = @call"), ("id", blocked), ("call", world.Call));

        var queued = await RowAsync(world, "queued");
        await RefusesAsync(world, Update("cost_micro = 500"), ("id", queued));

        var already = await LateFailedRowAsync(world);
        await RefusesAsync(world, Update("cost_micro = 600"), ("id", already));
        await RefusesAsync(world, Update("cost_micro = 500, ai_run_id = null"), ("id", already));
    }

    [Fact]
    public async Task LateRecord_ChangingStateOutputOrErrorAlongsideIsRefused()
    {
        var world = await SeedAsync();
        var failed = await RowAsync(world, "failed");
        await RefusesAsync(world, Update("cost_micro = 500, state = 'succeeded', outcome_code = 'ok'"), ("id", failed));
        await RefusesAsync(world, Update("cost_micro = 500, output_refs = '[{\"entity_kind\":\"checklist_item\"}]'::jsonb"), ("id", failed));
        await RefusesAsync(world, Update("cost_micro = 500, error = '{\"code\":\"x\"}'::jsonb"), ("id", failed));
        await RefusesAsync(world, Update("cost_micro = 500, progress = '{\"stage\":\"validate\"}'::jsonb"), ("id", failed));
        await RefusesAsync(world, Update("cost_micro = 500, accepted_at = now(), accepted_refs = '[]'::jsonb"), ("id", failed));

        var canceled = await RowAsync(world, "canceled");
        await RefusesAsync(world, Update("cost_micro = 500, outcome_code = 'error'"), ("id", canceled));
        await RefusesAsync(world, Update("cost_micro = 500, accepted_at = now(), accepted_refs = '[]'::jsonb"), ("id", canceled));
    }

    [Fact]
    public async Task Accept_ChangingStateOutputOrErrorAlongsideIsRefused()
    {
        var world = await SeedAsync();
        var id = await RowAsync(world, "succeeded");
        await RefusesAsync(world, Update("accepted_at = now(), accepted_refs = '[]'::jsonb, state = 'failed', outcome_code = 'error'"), ("id", id));
        await RefusesAsync(world, Update("accepted_at = now(), accepted_refs = '[]'::jsonb, output_refs = '[{\"entity_kind\":\"checklist_item\"}]'::jsonb"), ("id", id));
        await RefusesAsync(world, Update("accepted_at = now(), accepted_refs = '[]'::jsonb, error = '{}'::jsonb"), ("id", id));
        await RefusesAsync(world, Update("accepted_at = now(), accepted_refs = '[]'::jsonb, cost_micro = 500"), ("id", id));
        await RefusesAsync(world, Update("accepted_at = now()"), ("id", id));
        await RefusesAsync(world, Update("accepted_refs = '[]'::jsonb"), ("id", id));
    }

    [Fact]
    public async Task AcceptColumns_OnRunningRowAreRefused()
    {
        var world = await SeedAsync();
        var id = await RowAsync(world, "running");
        await RefusesAsync(world, Update("accepted_at = now(), accepted_by = @by, accepted_refs = '[]'::jsonb"), ("id", id), ("by", world.Member));
        await RefusesAsync(world, Update("accepted_at = now()"), ("id", id));
        await RefusesAsync(world, Update("accepted_refs = '[]'::jsonb"), ("id", id));
    }

    [Fact]
    public async Task Grant_AppRoleCanUpdateOnlyTheAcceptColumns()
    {
        var world = await SeedAsync();
        var id = await RowAsync(world, "succeeded");
        await using var app = await TenantScope.BeginAsync(
            fixture.AppConnectionString(world.Database), world.Org, world.Project);
        (await app.ExecuteAsync(
            "update public.authoring_generation set accepted_at = now(), accepted_by = @by, accepted_refs = '[]'::jsonb where id = @id",
            ("id", id), ("by", world.Member))).ShouldBe(1);
        await app.CommitAsync();
    }
}
