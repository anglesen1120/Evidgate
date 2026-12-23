using System.Globalization;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The checklist generation start and run path against a real PostgreSQL with a recording gateway spy: preflight
/// refusals, the one-call draft batch, redelivery, in-job kill switch, invalid output, cancel/revoke during the call,
/// and the no-text rule on audit rows and logs.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringChecklistGenerationTests(PostgresTenancyFixture database) : AuthoringGenerationTestBase(database)
{
    [Fact]
    public async Task Preflight_Refusals_WriteNoRow()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            (await StartAsync(world, action: "rebuild")).Error!.Status.ShouldBe(422);
            (await StartAsync(world, note: new string('a', 501))).Error!.Details![0].Path.ShouldBe("/run_note");
            (await StartAsync(world, key: " ")).Error!.Details![0].Path.ShouldBe("/idempotency_key");
            (await StartAsync(world, intake: Guid.CreateVersion7())).Error!.Details![0].Reason.ShouldBe("input_not_found");

            world.Spy.Access = AuthoringLlmRefusal.ProviderDisabled;
            var unavailable = await StartAsync(world);
            unavailable.Error!.Code.ShouldBe("healing_unavailable");
            unavailable.Error.Status.ShouldBe(503);

            world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
            var notApproved = await StartAsync(world, key: "key-2");
            notApproved.Error!.Code.ShouldBe("healing_provider_not_approved");
            notApproved.Error.Status.ShouldBe(403);

            world.Spy.Access = null;
            world.Spy.Credit = false;
            var credit = await StartAsync(world, key: "key-3");
            credit.Error!.Code.ShouldBe("quota_exceeded");
            credit.Error.Status.ShouldBe(429);

            (await GenerationsAsync(world)).ShouldBe(0);
            world.Spy.InvokeCalls.ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Start_ReplaysSameKeyAndConflictsOnDifferentRequest()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var first = await StartAsync(world);
            first.IsSuccess.ShouldBeTrue();
            first.Value!.State.ShouldBe("queued");
            first.Value.ModelTier.ShouldBe("small");

            var replay = await StartAsync(world);
            replay.IsSuccess.ShouldBeTrue();
            replay.Value!.GenerationId.ShouldBe(first.Value.GenerationId);
            (await GenerationsAsync(world)).ShouldBe(1);

            var conflict = await StartAsync(world, node: Guid.CreateVersion7());
            conflict.Error!.Code.ShouldBe("idempotency_conflict");
            conflict.Error.Status.ShouldBe(409);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_Success_OneCallDraftsOneBatchOneAuditAndNoSentinel()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            started.IsSuccess.ShouldBeTrue();
            world.Spy.InvokeCalls.ShouldBe(0);

            var generationId = started.Value!.GenerationId;
            await RunAsync(world, generationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            world.Spy.RequestedCallIds.ShouldBe([generationId]);
            (await Fixture.ScalarAsync<string>(world.Database, $"select concat_ws(' ', state, outcome_code, error::text) from public.authoring_generation where org_id = '{world.Org:D}'")).ShouldBe("succeeded ok");
            (await CountAsync(world, $"select count(*)::int from public.checklist_item where org_id = '{world.Org:D}' and state = 'draft' and source = 'ai' and feature_node_id = '{world.Node:D}'")).ShouldBe(2);
            (await CountAsync(world, $"select count(distinct batch_id)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id = '{generationId:D}'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}' and source = 'ai' and ai_run_id = '{generationId:D}'")).ShouldBe(2);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'succeeded' and outcome_code = 'ok' and ai_run_id = '{generationId:D}' and cost_micro = 500 and jsonb_array_length(output_refs) = 2")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log a where a.org_id = '{world.Org:D}' and a.action = 'authoring.generation.create' and a.metadata ->> 'membership_id' = '{world.Membership:D}'")).ShouldBe(1);
            (await CountAsync(world, $"select count(*)::int from public.audit_log a where a.org_id = '{world.Org:D}' and a::text like '%{Sentinel}%'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation g where g.org_id = '{world.Org:D}' and g::text like '%{Sentinel}%'")).ShouldBe(0);

            world.Logs.Messages.ShouldNotContain(message => message.Contains(Sentinel, StringComparison.Ordinal));

            await RunAsync(world, started.Value!.GenerationId);
            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(2);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_LiveRunningLease_DefersWithoutCalling()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'running', started_at = now() where id = '{started.Value!.GenerationId:D}'");

            await Should.ThrowAsync<Evidgate.BuildingBlocks.Persistence.Tasks.TaskDeferredException>(
                () => RunAsync(world, started.Value.GenerationId));

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_InJobKillSwitch_NoCall()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.Access = AuthoringLlmRefusal.KillSwitch;

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(0);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'blocked_kill_switch' and error ->> 'code' = 'healing_unavailable'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_InvalidOutput_WritesNoItemAndNoVersion()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = "{\"items\":[]}");
        try
        {
            var started = await StartAsync(world);
            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_version where org_id = '{world.Org:D}'")).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'failed' and outcome_code = 'llm_schema_violation'")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_CanceledDuringCall_WritesNoDraftAndRecordsLateCallOnce()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = _ => Fixture.ExecuteAsync(
                world.Database,
                $"update public.authoring_generation set state = 'canceled', outcome_code = 'canceled', finished_at = now() where id = '{started.Value!.GenerationId:D}'");

            await RunAsync(world, started.Value!.GenerationId);

            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'canceled' and ai_run_id = '{started.Value!.GenerationId:D}' and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);

            await RunAsync(world, started.Value!.GenerationId);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Run_RevokedDuringCall_WritesNoDraft()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            var started = await StartAsync(world);
            world.Spy.OnInvoke = _ =>
            {
                world.Spy.Access = AuthoringLlmRefusal.NotOptedIn;
                return Task.CompletedTask;
            };

            await RunAsync(world, started.Value!.GenerationId);

            world.Spy.InvokeCalls.ShouldBe(1);
            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.authoring_generation where org_id = '{world.Org:D}' and state = 'blocked' and outcome_code = 'blocked_no_optin' and error is null")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
