using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;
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
        const string Name = "Save order';--";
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
        var drift = await SeedAsync(world);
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

    private Task DisableAsync(World world, string scope)
    {
        var project = scope == "project" ? $"'{world.Project:D}'" : "null";
        return fixture.ExecuteAsync(
            world.Database,
            "insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at) "
            + $"values (gen_random_uuid(), '{scope}', '{world.Org:D}', {project}, 'disabled', null, gen_random_uuid(), now())");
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
