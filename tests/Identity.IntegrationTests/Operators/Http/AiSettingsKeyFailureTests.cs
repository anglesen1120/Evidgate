using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Refused provider-key checks, stale tags and a failed audit leave the active revision and key untouched.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsKeyFailureTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Wrong_provider_key_is_refused_as_not_verified_and_leaves_state_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var candidate = AiSettingsDefaults.Marker("wrong");
        var handler = new FakeProviderHandler
        {
            Responder = (call, _, _) => Task.FromResult(
                call.IsKeyCheck && call.Key == candidate
                    ? FakeProviderHandler.Json(HttpStatusCode.Unauthorized, """{"error":"invalid"}""")
                    : FakeProviderHandler.DefaultResponse(call)),
        };
        var envKey = AiSettingsDefaults.Marker("env");
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler, AiSettingsDefaults.Config(envKey)));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);

        var refused = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            candidate);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/provider_key");
        AiSettingsHttp.ProblemReason(refused).ShouldBe("not_verified");
        handler.Calls.Count(call => call.Key == candidate).ShouldBe(1);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        (await AiSettingsDb.ActiveSecretCountAsync(world.Database)).ShouldBe(0);
        var admitted = await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.BaselineSmall);
        admitted.Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(envKey);
    }

    [Fact]
    public async Task Validation_timeout_is_refused_as_validation_timeout_and_leaves_state_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var candidate = AiSettingsDefaults.Marker("timeout");
        var handler = new FakeProviderHandler
        {
            Responder = async (call, _, cancellationToken) =>
            {
                if (call.IsKeyCheck && call.Key == candidate)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
                }

                return FakeProviderHandler.DefaultResponse(call);
            },
        };
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);

        var refused = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            candidate);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/provider_key");
        AiSettingsHttp.ProblemReason(refused).ShouldBe("validation_timeout");
        handler.KeyChecks.Count(call => call.Key == candidate).ShouldBe(1);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
    }

    [Fact]
    public async Task Stale_etag_is_refused_with_412_and_the_active_revision_and_key_stay_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var firstKey = AiSettingsDefaults.Marker("first");
        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            firstKey);
        published.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var staleKey = AiSettingsDefaults.Marker("stale");

        var refused = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            staleKey);

        refused.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        refused.ErrorCode.ShouldBe("precondition_failed");
        handler.KeyChecks.ShouldNotContain(call => call.Key == staleKey);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        (await SettingsConsumer.ReadFreshSecretAsync(
            host, AiSettingsContract.ProviderKey, AiSettingsContract.Group)).ShouldBe(firstKey);
    }

    [Fact]
    public async Task Injected_audit_failure_leaves_the_active_revision_and_key_untouched()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var envKey = AiSettingsDefaults.Marker("env");
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler, AiSettingsDefaults.Config(envKey)));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var previousKey = AiSettingsDefaults.Marker("previous");
        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            previousKey);
        published.Status.ShouldBe(HttpStatusCode.OK);
        var previous = await AiSettingsHttp.ViewAiAsync(actor);
        var beforeRevision = await SettingsDb.CurrentRevisionAsync(world.Database, AiSettingsContract.Group);
        var beforeSecret = await AiSettingsDb.ActiveSecretIdAsync(world.Database);
        var beforeAudits = await SettingsDb.AuditCountAsync(world.Database, AiSettingsContract.Group, "platform_setting.publish");
        var candidate = AiSettingsDefaults.Marker("audit");

        try
        {
            await AiSettingsDb.InjectAiAuditFailureAsync(host);
            var failed = await AiSettingsHttp.PublishAiAsync(
                actor,
                AiSettingsHttp.SettingsEtag(previous),
                AiSettingsDefaults.NewSmall,
                AiSettingsDefaults.NewLarge,
                candidate);

            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
            (await SettingsDb.CurrentRevisionAsync(world.Database, AiSettingsContract.Group)).ShouldBe(beforeRevision);
            (await AiSettingsDb.ActiveSecretIdAsync(world.Database)).ShouldBe(beforeSecret);
            (await SettingsDb.AuditCountAsync(world.Database, AiSettingsContract.Group, "platform_setting.publish")).ShouldBe(beforeAudits);
            (await SettingsConsumer.ReadFreshSecretAsync(
                host, AiSettingsContract.ProviderKey, AiSettingsContract.Group)).ShouldBe(previousKey);
            (await AiSettingsDb.ActiveSecretCountAsync(world.Database)).ShouldBe(1);
            (await AiSettingsDb.SecretStatesAsync(world.Database)).ShouldBe("active:1,staged:1");
        }
        finally
        {
            await AiSettingsDb.RemoveAiAuditFailureAsync(host);
        }

        var retried = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(previous),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            candidate);
        retried.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(
            host, AiSettingsContract.ProviderKey, AiSettingsContract.Group)).ShouldBe(candidate);
    }

    [Fact]
    public async Task Provider_server_error_on_key_check_is_not_retried()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var candidate = AiSettingsDefaults.Marker("server-error");
        var handler = new FakeProviderHandler
        {
            Responder = (call, _, _) => Task.FromResult(
                call.IsKeyCheck && call.Key == candidate
                    ? FakeProviderHandler.Json(HttpStatusCode.InternalServerError, """{"error":"boom"}""")
                    : FakeProviderHandler.DefaultResponse(call)),
        };
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);

        var refused = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            candidate);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/provider_key");
        AiSettingsHttp.ProblemReason(refused).ShouldBe("not_verified");
        handler.KeyChecks.Count(call => call.Key == candidate).ShouldBe(1);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        (await AiSettingsDb.ActiveSecretCountAsync(world.Database)).ShouldBe(0);
    }
}
