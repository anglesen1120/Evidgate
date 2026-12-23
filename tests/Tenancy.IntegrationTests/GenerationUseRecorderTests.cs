using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generation pin recorder against a real PostgreSQL: one row per run in both pin tables, the idempotent
/// repeat, the conflict on a different pin, the tenant refusal, the app role's lack of UPDATE/DELETE, and the
/// owner cascade that removes both pins with the generation.
/// </summary>
[Trait("Category", "Docker")]
public sealed class GenerationUseRecorderTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SettingsPin_RepeatIsNoOp_DifferentPinConflicts()
    {
        var world = await SeedWorldAsync();
        await using var app = OpenApp(world);
        await using var scope = await app.Begin(world.Org, world.Project);

        var saved = new SettingsPin(world.SettingsId, 1, world.SettingsHash, AiSettingsSources.Saved, null, null);
        (await app.Recorder.RecordSettingsAsync(world.Org, world.Project, world.GenerationId, saved, Token))
            .ShouldBeNull("the first settings pin is recorded");
        (await app.Recorder.RecordSettingsAsync(world.Org, world.Project, world.GenerationId, saved, Token))
            .ShouldBeNull("the same pin written again is a no-op");
        (await CountAsync(app.Db, "public.ai_settings_use", world.GenerationId)).ShouldBe(1L);

        var defaultTemplate = new SettingsPin(
            null, 0, Hash('d'), AiSettingsSources.DefaultTemplate, "default", 1);
        var otherGeneration = await InsertGenerationAsync(world.Database, world.Org, world.Project);
        (await app.Recorder.RecordSettingsAsync(world.Org, world.Project, otherGeneration, defaultTemplate, Token))
            .ShouldBeNull("a default-template pin is recorded without an ai_settings_use saved row");
        (await app.Recorder.RecordSettingsAsync(world.Org, world.Project, otherGeneration, defaultTemplate, Token))
            .ShouldBeNull("the same template pin written again is a no-op");
        (await CountAsync(app.Db, "public.ai_settings_use", otherGeneration)).ShouldBe(1L);

        var otherVersion = saved with { VersionNo = 2, ContentHash = Hash('e') };
        var conflict = await app.Recorder.RecordSettingsAsync(world.Org, world.Project, world.GenerationId, otherVersion, Token);
        conflict.ShouldNotBeNull();
        conflict!.Code.ShouldBe(ApiErrorCode.IdempotencyConflict);
        (await CountAsync(app.Db, "public.ai_settings_use", world.GenerationId)).ShouldBe(1L);

        var otherTemplate = defaultTemplate with { ContentHash = Hash('e') };
        var templateConflict = await app.Recorder.RecordSettingsAsync(
            world.Org, world.Project, otherGeneration, otherTemplate, Token);
        templateConflict.ShouldNotBeNull();
        templateConflict!.Code.ShouldBe(ApiErrorCode.IdempotencyConflict);
    }

    [Fact]
    public async Task ProfilePin_RepeatIsNoOp_DifferentPinOrNoteConflicts()
    {
        var world = await SeedWorldAsync();
        await using var app = OpenApp(world);
        await using var scope = await app.Begin(world.Org, world.Project);

        var note = "reviewed guidance";
        var noteHash = Hash('e');
        var custom = new RoleProfilePin(world.ProfileId, 1, world.ProfileHash, RoleProfilePin.CustomSource, null);
        (await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, world.GenerationId, custom, note, noteHash, Token)).ShouldBeNull();
        (await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, world.GenerationId, custom, note, noteHash, Token)).ShouldBeNull();
        (await CountAsync(app.Db, "public.role_profile_use", world.GenerationId)).ShouldBe(1L);

        var otherNoteHash = await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, world.GenerationId, custom, note, Hash('f'), Token);
        otherNoteHash.ShouldNotBeNull();
        otherNoteHash!.Code.ShouldBe(ApiErrorCode.IdempotencyConflict);

        var otherNote = await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, world.GenerationId, custom, "other note", noteHash, Token);
        otherNote.ShouldNotBeNull();
        otherNote!.Code.ShouldBe(ApiErrorCode.IdempotencyConflict);

        var otherVersion = custom with { VersionNo = 2 };
        var otherPin = await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, world.GenerationId, otherVersion, note, noteHash, Token);
        otherPin.ShouldNotBeNull();
        otherPin!.Code.ShouldBe(ApiErrorCode.IdempotencyConflict);

        var pinned = await app.Recorder.RunNoteAsync(world.Org, world.GenerationId, Token);
        pinned.ShouldNotBeNull();
        pinned!.Note.ShouldBe(note);
        pinned.Hash.ShouldBe(noteHash);
        pinned.ToString().ShouldNotContain(note);

        var seed = new RoleProfilePin(world.SeedId, 1, world.SeedHash, RoleProfilePin.SeedSource, "probe-role");
        var seedGeneration = await InsertGenerationAsync(world.Database, world.Org, world.Project);
        (await app.Recorder.RecordProfileAsync(
            world.Org, world.Project, seedGeneration, seed, null, Hash('f'), Token)).ShouldBeNull();
        var stored = await app.Db.QuerySingleOrDefaultAsync<string>(
            """
            select source || '|' || seed_template_id::text || '|' || profile_id::text
              from public.role_profile_use
             where org_id = @org_id and ai_run_id = @ai_run_id
            """,
            new { org_id = world.Org, ai_run_id = seedGeneration },
            Token);
        stored.ShouldBe($"seed|{world.SeedId:D}|{world.SeedId:D}");
        (await app.Recorder.RunNoteAsync(world.Org, seedGeneration, Token))!.Note.ShouldBeNull();
    }

    [Fact]
    public async Task BothUseTables_RefuseRunOfAnotherProjectOrOrg()
    {
        var world = await SeedWorldAsync();

        // Same org, another project's row naming this project's run: the run key refuses it.
        var crossProjectSettings = await OwnerErrorAsync(
            world,
            SettingsInsert,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("project_id", world.Project2),
            ("ai_run_id", world.GenerationId), ("hash", Hash('d')));
        crossProjectSettings.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossProjectSettings.ConstraintName.ShouldBe("ai_settings_use_run_fk");

        var crossProjectProfile = await OwnerErrorAsync(
            world,
            SeedProfileInsert,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("project_id", world.Project2),
            ("ai_run_id", world.GenerationId), ("profile_id", world.SeedId), ("hash", world.SeedHash));
        crossProjectProfile.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossProjectProfile.ConstraintName.ShouldBe("role_profile_use_run_fk");

        // Another org's row naming this org's run: the project is its own, so only the run key refuses it.
        var crossOrgSettings = await OwnerErrorAsync(
            world,
            SettingsInsert,
            ("id", Guid.CreateVersion7()), ("org_id", world.OtherOrg), ("project_id", world.OtherProject),
            ("ai_run_id", world.GenerationId), ("hash", Hash('d')));
        crossOrgSettings.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrgSettings.ConstraintName.ShouldBe("ai_settings_use_run_fk");

        var crossOrgProfile = await OwnerErrorAsync(
            world,
            SeedProfileInsert,
            ("id", Guid.CreateVersion7()), ("org_id", world.OtherOrg), ("project_id", world.OtherProject),
            ("ai_run_id", world.GenerationId), ("profile_id", world.SeedId), ("hash", world.SeedHash));
        crossOrgProfile.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrgProfile.ConstraintName.ShouldBe("role_profile_use_run_fk");
    }

    [Fact]
    public async Task AppRole_CannotUpdateOrDelete_OnBothUseTables()
    {
        var world = await SeedWorldAsync();
        await using var app = OpenApp(world);
        await using (var write = await app.Begin(world.Org, world.Project))
        {
            (await app.Recorder.RecordSettingsAsync(
                world.Org, world.Project, world.GenerationId,
                new SettingsPin(world.SettingsId, 1, world.SettingsHash, AiSettingsSources.Saved, null, null), Token)).ShouldBeNull();
            (await app.Recorder.RecordProfileAsync(
                world.Org, world.Project, world.GenerationId,
                new RoleProfilePin(world.ProfileId, 1, world.ProfileHash, RoleProfilePin.CustomSource, null),
                null, Hash('f'), Token)).ShouldBeNull();
            await write.CommitAsync(Token);
        }

        foreach (var table in new[] { "public.ai_settings_use", "public.role_profile_use" })
        {
            var update = await AppErrorAsync(
                world,
                $"update {table} set created_at = created_at where ai_run_id = @ai_run_id",
                ("ai_run_id", world.GenerationId));
            update.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: app UPDATE is refused");

            var delete = await AppErrorAsync(
                world,
                $"delete from {table} where ai_run_id = @ai_run_id", ("ai_run_id", world.GenerationId));
            delete.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: app DELETE is refused");
        }
    }

    [Fact]
    public async Task OwnerDelete_OfGeneration_CascadesBothUseRows()
    {
        var world = await SeedWorldAsync();
        await using var app = OpenApp(world);
        await using (var write = await app.Begin(world.Org, world.Project))
        {
            (await app.Recorder.RecordSettingsAsync(
                world.Org, world.Project, world.GenerationId,
                new SettingsPin(world.SettingsId, 1, world.SettingsHash, AiSettingsSources.Saved, null, null), Token)).ShouldBeNull();
            (await app.Recorder.RecordProfileAsync(
                world.Org, world.Project, world.GenerationId,
                new RoleProfilePin(world.ProfileId, 1, world.ProfileHash, RoleProfilePin.CustomSource, null),
                "note", Hash('f'), Token)).ShouldBeNull();
            await write.CommitAsync(Token);
        }

        await using (var verify = await app.Begin(world.Org, world.Project))
        {
            (await CountAsync(app.Db, "public.ai_settings_use", world.GenerationId)).ShouldBe(1L);
            (await CountAsync(app.Db, "public.role_profile_use", world.GenerationId)).ShouldBe(1L);
        }

        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await owner.ExecuteAsync(
            "delete from public.authoring_generation where id = @id", ("id", world.GenerationId))).ShouldBe(1);
        await owner.CommitAsync();

        await using (var verify = await app.Begin(world.Org, world.Project))
        {
            (await CountAsync(app.Db, "public.ai_settings_use", world.GenerationId)).ShouldBe(0L);
            (await CountAsync(app.Db, "public.role_profile_use", world.GenerationId)).ShouldBe(0L);
        }
    }

    // ------------------------------------------------------------------ world

    private const string SettingsInsert = """
        insert into public.ai_settings_use
            (id, org_id, project_id, ai_run_id, source, settings_id, version_no, content_hash,
             template_code, template_version)
        values (@id, @org_id, @project_id, @ai_run_id, 'default_template', null, 0, @hash, 'default', 1)
        """;

    private const string SeedProfileInsert = """
        insert into public.role_profile_use
            (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
             seed_template_id, run_note_hash)
        values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @hash, 'seed',
                @profile_id, @hash)
        """;

    private sealed record World(
        string Database,
        Guid Org,
        Guid Project,
        Guid Project2,
        Guid OtherOrg,
        Guid OtherProject,
        Guid GenerationId,
        Guid SettingsId,
        string SettingsHash,
        Guid ProfileId,
        string ProfileHash,
        Guid SeedId,
        string SeedHash);

    private sealed class AppSession(NpgsqlDataSource dataSource, ServiceProvider provider) : IAsyncDisposable
    {
        internal ITenantDb Db => provider.GetRequiredService<ITenantDb>();

        internal GenerationUseRecorder Recorder => new(Db);

        // The scope factory publishes its ambient scope synchronously on this call, so callers must
        // start the scope from the test's own async flow; wrapping it in an async helper loses it.
        internal Task<ITenantScope> Begin(Guid org, Guid project) =>
            provider.GetRequiredService<ITenantScopeFactory>().BeginAsync(org, project, false, Token);

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await dataSource.DisposeAsync();
        }
    }

    private AppSession OpenApp(World world)
    {
        var dataSource = NpgsqlDataSource.Create(_fixture.AppConnectionString(world.Database));
        var provider = new ServiceCollection().AddSingleton(dataSource).AddEvidgateTenancy().BuildServiceProvider();
        return new AppSession(dataSource, provider);
    }

    private async Task<World> SeedWorldAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var project2 = Guid.CreateVersion7();
        var otherOrg = Guid.CreateVersion7();
        var otherProject = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var settingsId = Guid.CreateVersion7();
        var profileId = Guid.CreateVersion7();
        var seedId = Guid.CreateVersion7();
        var generation = Guid.CreateVersion7();
        var settingsHash = Hash('a');
        var profileHash = Hash('c');
        var seedHash = Hash('b');

        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database));
        await scope.ExecuteAsync(
            "insert into public.organization (id, name, slug) values (@id, 'Org', @slug)",
            ("id", org), ("slug", Slug("org")));
        await scope.ExecuteAsync(
            "insert into public.organization (id, name, slug) values (@id, 'Other', @slug)",
            ("id", otherOrg), ("slug", Slug("org")));
        foreach (var (id, parent, prefix) in new[]
        {
            (project, org, "prj"), (project2, org, "prj"), (otherProject, otherOrg, "prj"),
        })
        {
            await scope.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, 'Project', @slug)",
                ("id", id), ("org_id", parent), ("slug", Slug(prefix)));
        }

        await scope.ExecuteAsync(
            "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", $"m-{member:N}"[..12] + "@example.test"));
        await scope.ExecuteAsync(
            """
            insert into public.project_ai_settings
                (id, org_id, project_id, version_no, languages, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, 1, array['en'], @hash, @author)
            """,
            ("id", settingsId), ("org_id", org), ("project_id", project), ("hash", settingsHash), ("author", member));
        await scope.ExecuteAsync(
            """
            insert into public.role_prompt_template
                (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values (@id, @code, 1, 'checklist', 'en', 'seed body',
                    '{"name":"Probe","description":"Probe role","language":"en","style_instructions":"Be precise","allowed_output_kinds":["checklist"]}'::jsonb,
                    @hash, 'probe source')
            """,
            ("id", seedId), ("code", "probe" + seedId.ToString("N", CultureInfo.InvariantCulture)[..12]),
            ("hash", seedHash));
        await scope.ExecuteAsync(
            "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", profileId), ("org_id", org), ("project_id", project));
        await scope.ExecuteAsync(
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, @profile_id, 1, '{}'::jsonb, @hash, @author)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", org), ("project_id", project),
            ("profile_id", profileId), ("hash", profileHash), ("author", member));
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, @idempotency_key, @hash)
            """,
            ("id", generation), ("org_id", org), ("project_id", project), ("hash", settingsHash),
            ("idempotency_key", "probe-" + generation.ToString("N", CultureInfo.InvariantCulture)));
        await scope.CommitAsync();

        return new World(
            database, org, project, project2, otherOrg, otherProject, generation,
            settingsId, settingsHash, profileId, profileHash, seedId, seedHash);
    }

    private async Task<Guid> InsertGenerationAsync(string database, Guid org, Guid project)
    {
        var id = Guid.CreateVersion7();
        await using var scope = await TenantScope.BeginAsync(
            _fixture.OwnerConnectionString(database), org, project);
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, @idempotency_key, @hash)
            """,
            ("id", id), ("org_id", org), ("project_id", project), ("hash", Hash('a')),
            ("idempotency_key", "probe-" + id.ToString("N", CultureInfo.InvariantCulture)));
        await scope.CommitAsync();
        return id;
    }

    private async Task<PostgresException> OwnerErrorAsync(
        World world, string sql, params (string Name, object Value)[] values)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        return await scope.CaptureErrorAsync(sql, values);
    }

    private async Task<PostgresException> AppErrorAsync(
        World world, string sql, params (string Name, object Value)[] values)
    {
        await using var scope = await TenantScope.BeginAsync(
            _fixture.AppConnectionString(world.Database), world.Org, world.Project);
        return await scope.CaptureErrorAsync(sql, values);
    }

    private static async Task<long> CountAsync(ITenantDb db, string table, Guid aiRunId) =>
        await db.ScalarAsync<long>(
            $"select count(*) from {table} where ai_run_id = @ai_run_id",
            new { ai_run_id = aiRunId },
            Token);

    private static string Hash(char fill) => "sha256:" + new string(fill, 64);

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";
}
