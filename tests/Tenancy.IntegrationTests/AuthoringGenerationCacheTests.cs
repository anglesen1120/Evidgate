using System.Globalization;
using System.Net;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The generation answer cache against a real PostgreSQL: what hits, what misses and what a hit writes.</summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationCacheTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    [Fact]
    public async Task HitIsFreeAndPinsOwnRef()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var settingsHash = NewHash();
            await SeedSettingsAsync(world, 1, "payment", "cart", settingsHash);
            var first = await RunNewAsync(world, "key-1");
            (await RunStateAsync(world, first)).ShouldBe("succeeded ok 500 false false");

            // Same canonical content under another version number.
            await SeedSettingsAsync(world, 2, "payment", "cart", settingsHash);
            var ledger = await LedgerAsync(world);
            var calls = await CallRowsAsync(world);
            var uses = await UseRowsAsync(world);
            world.Spy.Credit = false;

            var second = await StartAsync(world, key: "key-2");
            second.IsSuccess.ShouldBeTrue();
            second.Value!.CacheHit.ShouldBeTrue();
            second.Value.CreditCostMicro.ShouldBe(0);
            await RunAsync(world, second.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await LedgerAsync(world)).ShouldBe(ledger);
            (await CallRowsAsync(world)).ShouldBe(calls);
            (await UseRowsAsync(world)).ShouldBe(uses + 1);
            (await CountAsync(world, $"select count(*)::int from public.role_profile_use where ai_run_id = '{second.Value.GenerationId:D}' and profile_id = '{world.Template:D}' and version_no = 1")).ShouldBe(1);
            (await RunStateAsync(world, second.Value.GenerationId)).ShouldBe("succeeded cache_hit 0 true true");
            (await Fixture.ScalarAsync<string>(
                world.Database,
                $"select string_agg(ai_settings_ref ->> 'version_no', ',' order by created_at, id) from public.authoring_generation where org_id = '{world.Org:D}'"))
                .ShouldBe("1,2");
            (await CacheRowsAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation_cache where org_id = '{world.Org:D}' and hits = 1 and last_hit_at is not null and producer_generation_id = '{first:D}'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(2);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task HitMaterialisesDrafts()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            await RunNewAsync(world, "key-1");
            using var client = world.Api.CreateClient();
            var second = await RunNewAsync(world, "key-2");

            (await ItemsAsync(world)).ShouldBe(4);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and state = 'draft' and source = 'ai'")).ShouldBe(4);
            (await CountAsync(world, $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai'")).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id is null")).ShouldBe(2);

            var detail = await client.SendAsync(HttpMethod.Get, Url(world, second), As(world));
            detail.Body.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
            var refs = detail.Body.GetProperty("output_refs").EnumerateArray()
                .Select(entry => new
                {
                    entity_kind = entry.GetProperty("entity_kind").GetString(),
                    entity_id = entry.GetProperty("entity_id").GetGuid(),
                    version_no = entry.GetProperty("version_no").GetInt32(),
                })
                .ToArray();
            refs.Length.ShouldBe(2);

            var accepted = await client.SendAsync(
                HttpMethod.Post,
                Url(world, second) + "/accept",
                As(world),
                new { refs },
                NewKey(),
                $"\"{detail.Body.GetProperty("version").GetInt32()}\"");
            accepted.Status.ShouldBe(HttpStatusCode.OK);
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and state = 'active'")).ShouldBe(2);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task ContentAddressedAndScoped()
    {
        var parts = new GenerationCacheKeyParts("a", "b", "c", "d", "checklist", "checklist", "v1", "v1", "model", "rules-1");
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var key = GenerationCacheKey.Compute(org, project, parts);
        GenerationCacheKey.Compute(org, project, parts).ShouldBe(key);
        GenerationCacheKey.Compute(Guid.CreateVersion7(), project, parts).ShouldNotBe(key);
        GenerationCacheKey.Compute(org, Guid.CreateVersion7(), parts).ShouldNotBe(key);
        GenerationCacheKeyParts[] changed =
        [
            parts with { InputHash = "x" },
            parts with { AiSettingsContentHash = "x" },
            parts with { RoleProfileContentHash = "x" },
            parts with { RunNoteHash = "x" },
            parts with { Action = "test_case" },
            parts with { OutputKind = "test_case" },
            parts with { OutputSchemaVersion = "v2" },
            parts with { PromptVersion = "v2" },
            parts with { Model = "other" },
            parts with { RedactionVersion = "rules-2" },
        ];
        changed.Select(other => GenerationCacheKey.Compute(org, project, other)).ShouldNotContain(key);

        await using var world = await SeedWorldAsync();
        await using var tenant = await SeedWorldAsync();
        try
        {
            await RunNewAsync(world, "key-1");

            // Another tenant with the same requirement text.
            await RunNewAsync(tenant, "key-1");
            tenant.Spy.InvokeCalls.ShouldBe(1);

            await SeedSettingsAsync(world, 1, "payment", "cart");
            await RunNewAsync(world, "key-2");
            world.Spy.InvokeCalls.ShouldBe(2);

            var profile = await SeedCustomProfileAsync(world, "checklist", retired: false);
            var custom = await StartAsync(world, key: "key-3", profile: profile, profileSource: RoleProfilePin.CustomSource);
            custom.Value!.CacheHit.ShouldBeFalse();

            (await CacheRowsAsync(world)).ShouldBe(2);
        }
        finally
        {
            await world.Api.DisposeAsync();
            await tenant.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnswerStoredForAnotherProjectIsNotServed()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var first = await RunNewAsync(world, "key-1");
            var (project, _) = await SeedOtherProjectAsync(world);
            var producer = Guid.CreateVersion7();

            // The same key, held only by another project of the organization.
            await Fixture.ExecuteAsync(
                world.Database,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"""
                    insert into public.authoring_generation
                        (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref, output_kind,
                         output_schema_version, prompt_version, model_tier, model, input_hash, cache_key, idempotency_key, request_hash)
                    select '{producer:D}', org_id, '{project:D}', action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                           output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                           'copied', request_hash
                      from public.authoring_generation where id = '{first:D}';
                    insert into public.authoring_generation_cache
                        (id, org_id, project_id, cache_key, action, output_kind, output_schema_version, prompt_version, model,
                         input_hash, ai_settings_content_hash, role_profile_content_hash, run_note_hash, output, output_hash,
                         producer_generation_id)
                    select '{Guid.CreateVersion7():D}', org_id, '{project:D}', cache_key, action, output_kind, output_schema_version,
                           prompt_version, model, input_hash, ai_settings_content_hash, role_profile_content_hash, run_note_hash,
                           output, output_hash, '{producer:D}'
                      from public.authoring_generation_cache where org_id = '{world.Org:D}';
                    set role evidgate_owner;
                    delete from public.authoring_generation_cache where project_id = '{world.Project:D}';
                    reset role;
                    """));

            var second = await StartAsync(world, key: "key-2");

            second.Value!.CacheHit.ShouldBeFalse();
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("opt_in")]
    [InlineData("kill_switch")]
    [InlineData("retired")]
    public async Task HitAfterTheGateClosedWritesNoDraft(string gate)
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var profile = await SeedCustomProfileAsync(world, "checklist", retired: false);
            var first = await StartAsync(world, key: "key-1", profile: profile, profileSource: RoleProfilePin.CustomSource);
            await RunAsync(world, first.Value!.GenerationId);
            var second = await StartAsync(world, key: "key-2", profile: profile, profileSource: RoleProfilePin.CustomSource);
            second.Value!.CacheHit.ShouldBeTrue();

            switch (gate)
            {
                case "opt_in":
                    world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
                    break;
                case "kill_switch":
                    world.Spy.Access = AuthoringLlmRefusal.KillSwitch;
                    break;
                default:
                    await RetireAsync(world, profile);
                    break;
            }

            await RunAsync(world, second.Value.GenerationId);

            (await ItemsAsync(world)).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where id = '{second.Value.GenerationId:D}' and state in ('blocked', 'failed') and cost_micro = 0 and output_refs = '[]'::jsonb")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation_cache where org_id = '{world.Org:D}' and hits = 0")).ShouldBe(1);
            world.Spy.InvokeCalls.ShouldBe(1);

            var third = await StartAsync(world, key: "key-3", profile: profile, profileSource: RoleProfilePin.CustomSource);
            third.IsSuccess.ShouldBeFalse();
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConcurrentWritersOfOneKeyLeaveOneRowAndTwoSuccessfulRuns()
    {
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var world = await SeedWorldAsync();
        try
        {
            world.Spy.OnInvoke = async _ =>
            {
                if (world.Spy.InvokeCalls == 2)
                {
                    both.TrySetResult();
                }

                await both.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
            };
            var first = await StartAsync(world, key: "key-1");
            var second = await StartAsync(world, key: "key-2");

            await Task.WhenAll(
                RunAsync(world, first.Value!.GenerationId),
                RunAsync(world, second.Value!.GenerationId));

            world.Spy.InvokeCalls.ShouldBe(2);
            (await RunStateAsync(world, first.Value!.GenerationId)).ShouldBe("succeeded ok 500 false false");
            (await RunStateAsync(world, second.Value!.GenerationId)).ShouldBe("succeeded ok 500 false false");
            (await CacheRowsAsync(world)).ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(4);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task StoredAnswerThatNoLongerPassesIsAMiss()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            await RunNewAsync(world, "key-1");

            // Only a restored or hand-edited row could differ from its digest; the guard stops every other write.
            await Fixture.ExecuteAsync(
                world.Database,
                $"""
                alter table public.authoring_generation_cache disable trigger authoring_generation_cache_guard;
                update public.authoring_generation_cache set output = jsonb_build_object('items', jsonb_build_array()) where org_id = '{world.Org:D}';
                alter table public.authoring_generation_cache enable trigger authoring_generation_cache_guard;
                """);

            var second = await StartAsync(world, key: "key-2");
            second.Value!.CacheHit.ShouldBeFalse();
            await RunAsync(world, second.Value.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(2);
            (await RunStateAsync(world, second.Value.GenerationId)).ShouldBe("succeeded ok 500 false false");
            (await CacheRowsAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnswerTooLargeToKeepStillWritesItsDrafts()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var answer = world.Spy.Content!;
            world.Spy.Content = answer + new string(' ', 600 * 1024);
            var first = await RunNewAsync(world, "key-1");

            (await RunStateAsync(world, first)).ShouldBe("succeeded ok 500 false false");
            (await CacheRowsAsync(world)).ShouldBe(0);

            world.Spy.Content = answer;
            await RunNewAsync(world, "key-2");
            var refused = await Should.ThrowAsync<PostgresException>(() => Fixture.ExecuteAsync(
                world.Database,
                $"""
                alter table public.authoring_generation_cache disable trigger authoring_generation_cache_guard;
                update public.authoring_generation_cache set output = jsonb_build_object('items', repeat('a', 1048576)) where org_id = '{world.Org:D}';
                """));
            refused.SqlState.ShouldBe("23514", refused.MessageText);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static string Url(World world, Guid generationId) =>
        $"/v1/projects/{world.Project:D}/authoring/generations/{generationId:D}";

    private static async Task<Guid> RunNewAsync(World world, string key)
    {
        var started = await StartAsync(world, key: key);
        started.IsSuccess.ShouldBeTrue();
        await RunAsync(world, started.Value!.GenerationId);
        return started.Value.GenerationId;
    }

    private Task<int> CacheRowsAsync(World world) =>
        CountAsync(world, $"select count(*)::int from public.authoring_generation_cache where org_id = '{world.Org:D}'");

    private Task<int> CallRowsAsync(World world) =>
        CountAsync(world, $"select count(*)::int from public.healing_llm_call where org_id = '{world.Org:D}'");

    private Task<int> UseRowsAsync(World world) =>
        CountAsync(world, $"select count(*)::int from public.role_profile_use where org_id = '{world.Org:D}'");

    private Task RetireAsync(World world, Guid profile) =>
        Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.role_profile_version
                    (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id)
                select '{Guid.CreateVersion7():D}', org_id, project_id, profile_id, 2, content, true, '{NewHash()}', author_membership_id
                  from public.role_profile_version where profile_id = '{profile:D}' and version_no = 1;
                """));
}
