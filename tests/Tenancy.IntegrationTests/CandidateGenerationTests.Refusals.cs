using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Every gate that stops a generation, and what a hostile page name can reach.</summary>
public sealed partial class CandidateGenerationTests
{
    // disabled_switch_blocks_generation, generation_disabled_no_side_effects
    [Theory]
    [InlineData("tenant")]
    [InlineData("project")]
    public async Task disabled_switch_blocks_generation_with_no_side_effects(string scope)
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        await DisableAsync(world, scope);

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "healing_disabled");
        world.Storage.Objects.ShouldBeEmpty();
        world.Retrieval.Calls.ShouldBe(0);
        world.Outline.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task project_shadow_allows_generation_and_tenant_disabled_overrides()
    {
        await using var world = await StartAsync();
        var allowed = await SeedAsync(world);
        await SetSwitchAsync(world, "project", "shadow");

        await GenerateAsync(world, allowed);

        (await CandidatesAsync(world, allowed)).ShouldBe(1);
        await SetSwitchAsync(world, "tenant", "disabled");
        var blocked = await SeedAsync(world);
        await GenerateAsync(world, blocked);

        (await CandidatesAsync(world, blocked)).ShouldBe(0);
        Stopped(world, blocked, "healing_disabled");
        (await CountAsync(
            world,
            $"public.outbox where org_id = '{world.Org:D}' and task_type = 'healing.candidate_changed' "
            + $"and payload->>'incident_id' = '{blocked.Incident:D}'")).ShouldBe(0);
        (await CandidatesAsync(world, allowed)).ShouldBe(1);
        world.Storage.Objects.Count.ShouldBe(1);
        world.Retrieval.Calls.ShouldBe(1);
        world.Outline.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task unavailable_switch_blocks_generation_with_no_side_effects()
    {
        await using var world = await StartAsync(extra: services =>
            services.AddSingleton<IHealingAvailabilityResolver>(new UnavailableSwitch()));
        var drift = await SeedAsync(world);

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "healing_disabled");
        world.Storage.Objects.ShouldBeEmpty();
        world.Retrieval.Calls.ShouldBe(0);
        world.Outline.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task switch_turned_off_before_the_write_transaction_leaves_no_row()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        world.Outline.OnRead = _ => DisableAsync(world, "tenant");

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "healing_disabled");
        // The file was already stored: it stays unreferenced for the orphan sweep.
        world.Storage.Objects.Count.ShouldBe(1);
        (await CountAsync(world, $"public.artifact where org_id = '{world.Org:D}' and kind = 'patch'")).ShouldBe(0);
    }

    [Fact]
    public async Task context_artifact_not_ready_blocks_generation_until_it_is()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(LinkedTraceState: "pending_upload"));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "context_not_ready");
        world.Outline.Calls.ShouldBe(0);
        world.Retrieval.Calls.ShouldBe(0);
        world.Storage.Objects.ShouldBeEmpty();
        await fixture.ExecuteAsync(
            world.Database,
            $"update public.artifact set state = 'ready' where org_id = '{world.Org:D}' and kind = 'trace'");
        await GenerateAsync(world, drift);
        (await CandidatesAsync(world, drift)).ShouldBe(1);
    }

    [Fact]
    public async Task no_locator_blocks_generation()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(Locator: false));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "no_locator");
        world.Outline.Calls.ShouldBe(0);
        world.Retrieval.Calls.ShouldBe(0);
        world.Storage.Objects.ShouldBeEmpty();
    }

    [Fact]
    public async Task generation_waits_ready_context()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(Captured: false));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "context_not_ready");
        world.Outline.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("product_defect")]
    [InlineData(null)]
    public async Task unknown_blocks_generation(string? label)
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(Label: label));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "label_not_test_drift");
    }

    [Fact]
    public async Task label_older_than_context_blocks_generation()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(LabelBeforeContext: true));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "label_older_than_context");
    }

    [Fact]
    public async Task no_base_script_blocks_generation()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(Pinned: false));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "no_base_script");
    }

    [Fact]
    public async Task old_locator_twice_in_the_script_blocks_generation()
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(StepsWithLocator: 2));

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "old_locator_not_in_script");
    }

    [Theory]
    [InlineData("element_removed", "no_close_node")]
    [InlineData("two_same_name_buttons", "ambiguous_nodes")]
    [InlineData("price_and_confirm_buttons", "no_close_node")]
    [InlineData("login_page", "no_close_node")]
    [InlineData("error_page", "no_close_node")]
    [InlineData("outline_cut", "outline_truncated")]
    [InlineData("old_locator_present", "old_locator_present")]
    [InlineData("element_scope", "outline_unavailable")]
    public async Task traps_stop_generation_with_counted_reasons(string trap, string reason)
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        switch (trap)
        {
            case "element_removed":
                world.Outline.Names = _ => ["Cancel", "Back"];
                break;
            case "two_same_name_buttons":
                world.Outline.Names = _ => ["Save the order", "Save the order"];
                break;
            case "price_and_confirm_buttons":
                world.Outline.Names = _ => ["Pay $12.00", "Pay now", "Confirm order"];
                break;
            case "login_page":
                world.Outline.Names = _ => ["Sign in", "Email", "Password"];
                break;
            case "error_page":
                world.Outline.Names = _ => ["Try again", "Back to home"];
                break;
            case "outline_cut":
                world.Outline.Truncated = true;
                world.Outline.Names = _ => ["Save the order"];
                break;
            case "old_locator_present":
                world.Outline.Names = _ => [HealingCandidateSeeder.OldName];
                break;
            case "element_scope":
                world.Outline.Scope = IncidentSnapshotScope.Element;
                world.Outline.Names = _ => ["Save the order"];
                break;
        }

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, reason);
        world.Storage.Objects.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Save order\")")]
    [InlineData("Save order\\")]
    [InlineData("Save order`")]
    public async Task hostile_name_is_never_proposed(string name)
    {
        await using var world = await StartAsync();
        var drift = await SeedAsync(world);
        world.Outline.Names = _ => [name];

        await GenerateAsync(world, drift);

        await NothingMintedAsync(world, drift, "hostile_name");
        world.Storage.Objects.ShouldBeEmpty();
        world.Logs.Lines.ShouldNotContain(line => line.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task sql_like_name_stays_data_in_every_sink()
    {
        const string OldName = "Save order';--";
        const string Name = "Save the order';--";
        var tags = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == EvidgateTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meters.SetMeasurementEventCallback<long>((_, _, measured, _) =>
        {
            foreach (var tag in measured)
            {
                tags.Add(tag.Value?.ToString() ?? string.Empty);
            }
        });
        meters.Start();
        await using var world = await StartAsync();
        var drift = await SeedAsync(world, new DriftSpec(OldName: OldName));
        world.Outline.Names = _ => [Name];
        var script = await ScriptContentAsync(world, drift);

        await GenerateAsync(world, drift);

        (await RowAsync(world, drift, "c.new_locator->>'name'")).ShouldBe(Name);
        (await ScriptContentAsync(world, drift)).ShouldBe(script);
        world.Logs.Lines.ShouldNotContain(line => line.Contains("';--", StringComparison.Ordinal));
        tags.ShouldContain("role");
        tags.ShouldNotContain(tag => tag.Contains("';--", StringComparison.Ordinal));
    }

    private Task<string> ScriptContentAsync(World world, DriftIncident drift) =>
        fixture.ScalarAsync<string>(
            world.Database, $"select content from public.script_revision where id = '{drift.ScriptRevision:D}'");

    private Task DisableAsync(World world, string scope) => SetSwitchAsync(world, scope, "disabled");

    private Task SetSwitchAsync(World world, string scope, string mode)
    {
        var project = scope == "project" ? $"'{world.Project:D}'" : "null";
        return fixture.ExecuteAsync(
            world.Database,
            "insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at) "
            + $"values (gen_random_uuid(), '{scope}', '{world.Org:D}', {project}, '{mode}', null, gen_random_uuid(), now())");
    }

    private sealed class UnavailableSwitch : IHealingAvailabilityResolver
    {
        public ValueTask<HealingAvailability> ResolveAsync(Guid? projectId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(HealingAvailability.Unavailable);
    }

    private async Task NothingMintedAsync(World world, DriftIncident drift, string reason)
    {
        (await CandidatesAsync(world, drift)).ShouldBe(0);
        (await CountAsync(
            world,
            $"public.outbox where org_id = '{world.Org:D}' and task_type = 'healing.candidate_changed'")).ShouldBe(0);
        (await CountAsync(
            world, $"public.audit_log where org_id = '{world.Org:D}' and action = 'healing_candidate.proposed'"))
            .ShouldBe(0);
        Stopped(world, drift, reason);
    }
}
