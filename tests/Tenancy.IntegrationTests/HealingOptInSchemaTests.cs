using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database-side rules of the healing opt-in tables: the two-person check, the transition trigger, the
/// app-role column grants, the append-only evidence table and the tenant boundary.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class HealingOptInSchemaTests : IAsyncLifetime
{
    private readonly PostgresTenancyFixture _fixture;
    private DedicatedDatabase? _dedicated;

    public HealingOptInSchemaTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync() => _dedicated = await _fixture.CreateDedicatedDatabaseAsync();

    public async ValueTask DisposeAsync()
    {
        if (_dedicated is not null)
        {
            await _dedicated.DisposeAsync();
        }
    }

    private sealed record World(string Database, Guid OrgA, Guid OrgB, Guid ProjectA, Guid ProjectB);

    private async Task<World> SeedAsync()
    {
        var database = _dedicated!.Name;
        var world = new World(database, Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database));
        foreach (var (org, project, slug) in new[]
                 {
                     (world.OrgA, world.ProjectA, "optin-a"),
                     (world.OrgB, world.ProjectB, "optin-b"),
                 })
        {
            await owner.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
                ("id", org), ("name", slug), ("slug", slug));
            await owner.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
                ("id", project), ("org_id", org), ("name", slug), ("slug", slug));
        }

        await owner.CommitAsync();
        return world;
    }

    private static Task<int> InsertRequestAsync(
        TenantScope scope,
        Guid org,
        Guid id,
        Guid requester,
        string provider,
        string scopeJson = "{\"all\": true}") =>
        scope.ExecuteAsync(
            """
            insert into public.healing_optin
                (id, org_id, provider, scope, requested_by, requested_expires_at)
            values (@id, @org_id, @provider, @scope::jsonb, @requested_by, now() + interval '1 hour')
            """,
            ("id", id), ("org_id", org), ("provider", provider), ("scope", scopeJson),
            ("requested_by", requester));

    private static Task<int> ApproveRowAsync(TenantScope scope, Guid id, Guid approver) =>
        scope.ExecuteAsync(
            """
            update public.healing_optin
               set state = 'active', approved_by = @approver, approved_at = now(),
                   test_data_only_acknowledged = true
             where id = @id
            """,
            ("id", id), ("approver", approver));

    private string App(World world) => _fixture.AppConnectionString(world.Database);

    private string Owner(World world) => _fixture.OwnerConnectionString(world.Database);

    private async Task<Guid> RequestAsync(World world, Guid org, string? provider = null)
    {
        var id = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        await using var app = await TenantScope.BeginAsync(App(world), org);
        await InsertRequestAsync(app, org, id, requester, provider ?? ("mock" + Guid.NewGuid().ToString("N")[..8]));
        await app.CommitAsync();
        return id;
    }

    [Fact]
    public async Task App_Role_Cannot_Insert_Born_Approved_Row()
    {
        var world = await SeedAsync();
        var id = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        var approver = Guid.CreateVersion7();

        await using var app = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
            """
            insert into public.healing_optin
                (id, org_id, provider, state, scope, requested_by, requested_expires_at,
                 approved_by, approved_at, test_data_only_acknowledged)
            values (@id, @org_id, 'mock', 'active', '{"all": true}'::jsonb, @requested_by, now() + interval '1 hour',
                    @approved_by, now(), true)
            """,
            ("id", id), ("org_id", world.OrgA), ("requested_by", requester), ("approved_by", approver)));

        error.SqlState.ShouldBe("42501");
    }

    [Fact]
    public async Task Requester_Cannot_Approve_Direct_App_Update_Refused_By_Check()
    {
        var world = await SeedAsync();
        var id = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await InsertRequestAsync(app, world.OrgA, id, requester, "mock");
            await app.CommitAsync();
        }

        await using var updater = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await Should.ThrowAsync<PostgresException>(() => ApproveRowAsync(updater, id, requester));
        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Aged_Request_Never_Becomes_Active_Db_Trigger()
    {
        var world = await SeedAsync();
        var id = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        var approver = Guid.CreateVersion7();

        // The app role cannot choose requested_at, so the aged row is seeded by the owner.
        await using (var owner = await TenantScope.BeginAsync(Owner(world)))
        {
            await owner.ExecuteAsync(
                """
                insert into public.healing_optin
                    (id, org_id, provider, scope, requested_by, requested_at, requested_expires_at)
                values (@id, @org_id, 'mock-aged', '{"all": true}'::jsonb, @requested_by,
                        now() - interval '2 hours', now() - interval '1 hour')
                """,
                ("id", id), ("org_id", world.OrgA), ("requested_by", requester));
            await owner.CommitAsync();
        }

        await using var updater = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await Should.ThrowAsync<PostgresException>(() => ApproveRowAsync(updater, id, approver));
        error.SqlState.ShouldBe("23514");

        await using var read = await TenantScope.BeginAsync(App(world), world.OrgA);
        (await read.ScalarAsync<string>("select state from public.healing_optin where id = @id", ("id", id)))
            .ShouldBe("requested");
    }

    [Fact]
    public async Task Scope_Check_Refuses_Other_Shapes()
    {
        var world = await SeedAsync();
        var requester = Guid.CreateVersion7();
        string[] invalid =
        [
            "{}",
            "{\"all\": false}",
            "{\"projects\": []}",
            "{\"all\": true, \"projects\": [\"00000000-0000-0000-0000-000000000001\"]}",
        ];

        foreach (var scope in invalid)
        {
            await using var app = await TenantScope.BeginAsync(App(world), world.OrgA);
            var error = await Should.ThrowAsync<PostgresException>(() => InsertRequestAsync(
                app, world.OrgA, Guid.CreateVersion7(), requester,
                "mock" + Guid.NewGuid().ToString("N")[..8], scopeJson: scope));
            error.SqlState.ShouldBe("23514", $"scope {scope} must be refused");
        }

        await using var valid = await TenantScope.BeginAsync(App(world), world.OrgA);
        await InsertRequestAsync(valid, world.OrgA, Guid.CreateVersion7(), requester,
            "mock-project", scopeJson: $"{{\"projects\": [\"{world.ProjectA:D}\"]}}");
        await valid.CommitAsync();
    }

    [Fact]
    public async Task Evidence_Is_AppendOnly()
    {
        var world = await SeedAsync();
        var optinId = await RequestAsync(world, world.OrgA, "mock-evidence");
        var approver = Guid.CreateVersion7();
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await ApproveRowAsync(app, optinId, approver);
            await app.CommitAsync();
        }

        var callId = Guid.CreateVersion7();
        var otherProject = Guid.CreateVersion7();
        await using (var owner = await TenantScope.BeginAsync(Owner(world)))
        {
            await owner.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, 'optin-a2', 'optin-a2')",
                ("id", otherProject), ("org_id", world.OrgA));
            await owner.ExecuteAsync(
                """
                insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
                values (@id, @org_id, @project_id, 'authoring_generation', 'probe-model', 'v1', 'ok')
                """,
                ("id", callId), ("org_id", world.OrgA), ("project_id", world.ProjectA));
            await owner.CommitAsync();
        }

        var evidenceId = Guid.CreateVersion7();
        const string InsertEvidence = """
            insert into public.cross_border_transfer_evidence
                (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
            values (@id, @org_id, @project_id, 'mock-evidence', @optin_id, @call_id, @hash, array['prompt'])
            """;
        (string, object)[] Evidence(Guid project) =>
        [
            ("id", evidenceId), ("org_id", world.OrgA), ("project_id", project),
            ("optin_id", optinId), ("call_id", callId), ("hash", "sha256:" + new string('a', 64)),
        ];

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            (await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(InsertEvidence, Evidence(otherProject))))
                .SqlState.ShouldBe("23503", "the evidence names the project of its call");
        }

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await app.ExecuteAsync(InsertEvidence, Evidence(world.ProjectA));
            await app.CommitAsync();
        }

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            (await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
                "update public.cross_border_transfer_evidence set provider = 'other' where id = @id", ("id", evidenceId))))
                .SqlState.ShouldBe("42501");
        }

        // A refused statement aborts its transaction, so the delete needs one of its own.
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            (await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
                "delete from public.cross_border_transfer_evidence where id = @id", ("id", evidenceId))))
                .SqlState.ShouldBe("42501");
        }

        await using var ownerUpdate = await TenantScope.BeginAsync(Owner(world));
        (await Should.ThrowAsync<PostgresException>(() => ownerUpdate.ExecuteAsync(
            "update public.cross_border_transfer_evidence set provider = 'other' where id = @id", ("id", evidenceId))))
            .SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Cross_Tenant_App_Role_Read_And_Write_Give_Nothing()
    {
        var world = await SeedAsync();
        _ = await RequestAsync(world, world.OrgA, "mock-cross-a");
        var foreignId = await RequestAsync(world, world.OrgB, "mock-cross-b");

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            (await app.ScalarAsync<long>("select count(*) from public.healing_optin")).ShouldBe(1);
            (await app.ScalarAsync<long>(
                "select count(*) from public.healing_optin where org_id = @org_id", ("org_id", world.OrgB)))
                .ShouldBe(0);
            (await app.ExecuteAsync(
                "update public.healing_optin set state = 'rejected', closed_by = @by, closed_at = now(), close_reason = 'x' where id = @id",
                ("by", Guid.CreateVersion7()), ("id", foreignId))).ShouldBe(0);
            (await Should.ThrowAsync<PostgresException>(() => InsertRequestAsync(
                app, world.OrgB, Guid.CreateVersion7(), Guid.CreateVersion7(), "mock-cross-write")))
                .SqlState.ShouldBe("42501");
        }
    }
}
