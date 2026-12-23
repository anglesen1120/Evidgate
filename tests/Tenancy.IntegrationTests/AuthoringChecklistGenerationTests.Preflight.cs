using System.Globalization;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The read-only preflight of a generation start: the order of its refusals, the role profile refusals, routing
/// and input refusals, and the guarantee that a refused start leaves no row, no reserve, no call and no task behind.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    [Fact]
    public async Task Preflight_Order_KillSwitchWinsOverOptInOverProfileOverCredit()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var retired = await SeedCustomProfileAsync(world, "checklist", retired: true);

            world.Spy.Access = AuthoringLlmRefusal.KillSwitch;
            world.Spy.Credit = false;
            var kill = await StartAsync(world, key: "order-kill", profile: retired);
            kill.Error!.Code.ShouldBe("healing_unavailable");
            kill.Error.Status.ShouldBe(503);
            await AssertNoStartEffectsAsync(world);

            world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
            var optin = await StartAsync(world, key: "order-optin", profile: retired);
            optin.Error!.Code.ShouldBe("healing_provider_not_approved");
            optin.Error.Status.ShouldBe(403);
            await AssertNoStartEffectsAsync(world);

            world.Spy.Access = null;
            var profile = await StartAsync(world, key: "order-profile", profile: retired);
            profile.Error!.Details![0].Reason.ShouldBe("profile_retired");
            await AssertNoStartEffectsAsync(world);

            var credit = await StartAsync(world, key: "order-credit");
            credit.Error!.Code.ShouldBe("quota_exceeded");
            credit.Error.Status.ShouldBe(429);
            await AssertNoStartEffectsAsync(world);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task RoleProfile_Refusals_NotFoundRetiredAndKindNotAllowed()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var missing = await StartAsync(world, key: "profile-missing", profile: Guid.CreateVersion7());
            missing.Error!.Details![0].Path.ShouldBe("/role_profile_ref");
            missing.Error.Details[0].Reason.ShouldBe("profile_not_found");

            var sibling = Guid.CreateVersion7();
            await Fixture.ExecuteAsync(
                world.Database,
                $"insert into public.project (id, org_id, name, slug) values ('{sibling:D}', '{world.Org:D}', 'S', '{Unique.Slug("sibling")}')");
            var foreign = await SeedCustomProfileAsync(world, "checklist", retired: false, project: sibling);
            var foreignReply = await StartAsync(world, key: "profile-foreign", profile: foreign);
            foreignReply.Error!.Details![0].Reason.ShouldBe("profile_not_found");

            var retired = await SeedCustomProfileAsync(world, "checklist", retired: true);
            var retiredReply = await StartAsync(world, key: "profile-retired", profile: retired);
            retiredReply.Error!.Details![0].Reason.ShouldBe("profile_retired");

            var wrongKind = await SeedCustomProfileAsync(world, "test_case", retired: false);
            var wrongKindReply = await StartAsync(world, key: "profile-kind", profile: wrongKind);
            wrongKindReply.Error!.Details![0].Path.ShouldBe("/role_profile_ref");
            wrongKindReply.Error.Details[0].Reason.ShouldBe("output_kind_not_allowed");

            var wrongSeedKind = await SeedTestCaseTemplateAsync(world);
            var seedReply = await StartAsync(world, key: "profile-seed-kind", profile: wrongSeedKind);
            seedReply.Error!.Details![0].Reason.ShouldBe("output_kind_not_allowed");

            await AssertNoStartEffectsAsync(world);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Routing_Unconfigured_Refuses503AndWritesNoRow()
    {
        await using var world = await SeedWorldAsync(routed: false);
        try
        {
            var started = await StartAsync(world);

            started.Error!.Code.ShouldBe("unavailable");
            started.Error.Status.ShouldBe(503);
            started.Error.Details![0].Reason.ShouldBe("routing_unconfigured");
            await AssertNoStartEffectsAsync(world);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Input_TooLargeAndImageIntake_AreRefusedWithoutRow()
    {
        await using var world = await SeedWorldAsync(requirement: new string('a', AuthoringLlmLimits.MaxTotalChars + 1));
        try
        {
            var oversized = await StartAsync(world);
            oversized.Error!.Details![0].Path.ShouldBe("/intake_id");
            oversized.Error.Details[0].Reason.ShouldBe("input_too_large");
            await AssertNoStartEffectsAsync(world);

            var image = await SeedImageIntakeAsync(world);
            var imageReply = await StartAsync(world, intake: image, key: "image");
            imageReply.Error!.Details![0].Path.ShouldBe("/intake_id");
            imageReply.Error.Details[0].Reason.ShouldBe("image_input_not_supported");
            await AssertNoStartEffectsAsync(world);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Start_LeavesNoAuditEntryBeforeTheRunWritesOne()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);

            started.IsSuccess.ShouldBeTrue();
            (await AuditAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await GenerationsAsync(world)).ShouldBe(1);
            (await OutboxAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Start_NodeThatCannotHoldItems_IsRefusedBeforeAnyPaidWork()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            await Fixture.ExecuteAsync(world.Database, $"update public.feature_node set kind = 'module' where id = '{world.Node:D}'");

            var reply = await StartAsync(world);

            reply.Error!.Details![0].Path.ShouldBe("/feature_node_id");
            reply.Error.Details[0].Reason.ShouldBe("parent_kind_invalid");
            await AssertNoStartEffectsAsync(world);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private async Task AssertNoStartEffectsAsync(World world)
    {
        (await GenerationsAsync(world)).ShouldBe(0);
        (await LedgerAsync(world)).ShouldBe(0);
        (await OutboxAsync(world)).ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(0);
    }

    private async Task<Guid> SeedImageIntakeAsync(World world)
    {
        var run = await RunRowSeeder.SeedRunAsync(Fixture, world.Database, world.Org);
        var executionKey = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)
            + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        await RunRowSeeder.PlanExecutionAsync(Fixture, world.Database, world.Org, run, executionKey);
        var artifact = Guid.CreateVersion7();
        var intake = Guid.CreateVersion7();
        var key = $"org/{world.Org:D}/project/{world.Project:D}/run/{run:D}/attempt/{executionKey}/1/{artifact:D}";
        var checksum = "sha256:" + new string('a', 64);
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, checksum, sensitivity, scan_state, state, bytes, failure_code)
                values ('{artifact:D}', '{world.Org:D}', '{world.Project:D}', '{run:D}', '{executionKey}', 1,
                        'requirement_image', '{key}', 'image/png', '{checksum}', 'normal', 'pending', 'ready', 128, null);
                insert into public.authoring_intake (id, org_id, project_id, feature_node_id, kind, artifact_id, media_type, declared_bytes, caps)
                values ('{intake:D}', '{world.Org:D}', '{world.Project:D}', null, 'image', '{artifact:D}', 'image/png', 128, jsonb_build_object());
                """));
        return intake;
    }
}
