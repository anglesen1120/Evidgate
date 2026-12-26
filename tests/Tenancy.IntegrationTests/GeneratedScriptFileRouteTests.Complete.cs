using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>Who may complete a script's page file, through which route, and until when.</summary>
public sealed partial class GeneratedScriptFileRouteTests
{
    [Fact]
    public async Task Complete_ByAnotherCallerOrForAnotherScript_AnswersUnknownAndLeavesTheFilePending()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var sibling = await ScriptAsync(world);
        var artifact = await PendingAsync(world, script, Page("owned"));
        var token = await TokenAsync(world, "script:generate");

        foreach (var (route, caller) in new[]
                 {
                     (script, await MemberAsync(world, "test_maintainer")),
                     (script, token),
                     (sibling, world.As),
                 })
        {
            var refused = await CompleteAsync(world, route, artifact, caller);
            refused.Status.ShouldBe(HttpStatusCode.NotFound, refused.ErrorMessage);
            refused.ErrorCode.ShouldBe("artifact_not_found");
        }

        var viewer = await CompleteAsync(world, script, artifact, await MemberAsync(world, "viewer"));
        viewer.Status.ShouldBe(HttpStatusCode.Forbidden, viewer.ErrorMessage);
        (await StateAsync(world, artifact)).ShouldBe("pending_upload");

        var owner = await CompleteAsync(world, script, artifact);
        owner.Status.ShouldBe(HttpStatusCode.OK, owner.ErrorMessage);
        owner.Text("state").ShouldBe("ready");
    }

    [Fact]
    public async Task Complete_ThroughAnotherFileRoute_AnswersUnknownForAScriptFile()
    {
        await using var world = await StartAsync();
        var seeded = await Harness.SeedStabilityScriptAsync(world, Unique.Slug("files"));
        var artifact = await PendingAsync(world, seeded.ScriptId, Page("routes"));
        var (run, runCase) = await ManualRunAsync(world, seeded.Env.ManualCaseId);

        foreach (var (path, caller) in new[]
                 {
                     ($"/v1/artifacts/{artifact:D}/complete", await CiAsync(world)),
                     ($"/v1/projects/{world.Project:D}/authoring/inputs/{artifact:D}/complete", world.As),
                     ($"/v1/manual-runs/{run:D}/cases/{runCase:D}/files/{artifact:D}/complete", world.As),
                 })
        {
            var refused = await world.Client.SendAsync(HttpMethod.Post, path, caller, null, NewKey());
            refused.Status.ShouldBe(HttpStatusCode.NotFound, path + " " + refused.ErrorMessage);
            refused.ErrorCode.ShouldBe("artifact_not_found", path);
        }

        (await StateAsync(world, artifact)).ShouldBe("pending_upload");
        var own = await CompleteAsync(world, seeded.ScriptId, artifact);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
    }

    [Fact]
    public async Task Complete_AfterTheScriptIsRetired_IsRefusedAndKeepsTheStoredOutcome()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var stored = await UploadAsync(world, script, Page("stored"));
        var late = await PendingAsync(world, script, Page("late"));
        await RetireAsync(world, script);

        var refused = await CompleteAsync(world, script, late);

        refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("invalid_transition");
        Reason(refused).ShouldBe("script_retired");
        (await StateAsync(world, late)).ShouldBe("pending_upload");
        (await store.ExistsAsync(ScriptFileSeed.Key(world.Org, world.Project, script, late))).ShouldBeFalse();
        (await Harness.AuditCountAsync(world, "artifact.complete", late)).ShouldBe(0);

        var replay = await CompleteAsync(world, script, stored);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Text("state").ShouldBe("ready");
    }

    [Fact]
    public async Task Complete_ScriptRetiredWhileTheObjectIsVerified_IsRefusedAtCommit()
    {
        var onStorageCall = () => Task.CompletedTask;
        await using var world = await StartAsync(services =>
        {
            var registration = services.Last(descriptor => descriptor.ServiceType == typeof(IObjectStorage));
            services.RemoveAll<IObjectStorage>();
            services.AddSingleton<IObjectStorage>(provider => new RetentionFaultStorage(
                (IObjectStorage)registration.Activate(provider), () => onStorageCall()));
        });
        var script = await ScriptAsync(world);
        await UploadAsync(world, script, Page("before"));
        var artifact = await PendingAsync(world, script, Page("racing"));
        var retired = false;
        onStorageCall = async () =>
        {
            if (!retired)
            {
                retired = true;
                await RetireAsync(world, script);
            }
        };

        var refused = await CompleteAsync(world, script, artifact);

        retired.ShouldBeTrue();
        refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.ErrorMessage);
        Reason(refused).ShouldBe("script_retired");
        (await StateAsync(world, artifact)).ShouldBe("pending_upload");
    }

    /// <summary>Walks a script to retired; the database allows no shortcut from draft or active.</summary>
    private async Task RetireAsync(World world, Guid script)
    {
        await Harness.SetScriptStateAsync(world, script, "active");
        await Harness.SetScriptStateAsync(world, script, "flaky");
        await Harness.SetScriptStateAsync(world, script, "retired");
    }

    /// <summary>An open manual run with one case, so the manual file route gets as far as the artifact's row.</summary>
    private async Task<(Guid Run, Guid RunCase)> ManualRunAsync(World world, Guid manualCase)
    {
        var version = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var runCase = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.authoring_version
              (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
            values ('{version:D}', '{world.Org:D}', '{world.Project:D}', 'manual_test_case', '{manualCase:D}', 1,
                    gen_random_uuid(), 'create', jsonb_build_object('title', 'Case'), 'sha256:' || repeat('a', 64), 'manual');
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values ('{run:D}', '{world.Org:D}', '{world.Project:D}', 'Run', 'build-1');
            insert into public.manual_run_case
              (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            values ('{runCase:D}', '{world.Org:D}', '{world.Project:D}', '{run:D}', '{manualCase:D}', '{version:D}', 1);
            """);
        return (run, runCase);
    }
}
