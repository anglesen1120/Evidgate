using System.Net;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Notifications.Email;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Publishing the mail provider group: domain and key proof, refusals that change nothing, recent sign-in and retirement.</summary>
[Trait("Category", "Docker")]
public sealed partial class MailSettingsPublishTests(DatabaseFixture fixture)
{
    private const string SecretPath = "/secrets/" + MailSettings.ApiKey;
    private const string SenderPath = "/fields/" + MailSettings.Sender;
    private const string ProviderPath = "/fields/" + MailSettings.Provider;

    [Fact]
    public async Task First_publish_with_a_key_verifies_the_domain_and_a_sender_only_change_reproves_the_stored_key()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);

        var key = MailSettings.Marker("first");
        var published = await MailSettings.PublishAsync(actor, baseline.ETag, MailSettings.PublishJson(key: key));
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        var probe = handler.DomainCalls.ShouldHaveSingleItem();
        probe.Method.ShouldBe("GET");
        probe.Path.ShouldBe("/domains?limit=100");
        probe.ApiKey.ShouldBe(key);
        handler.SendCalls.ShouldBeEmpty("the check sends nothing");

        var view = await MailSettings.ViewAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("secrets").GetProperty(MailSettings.ApiKey).GetProperty("configured")
            .GetBoolean().ShouldBeTrue();

        var changed = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.Body);
        changed.Fields.GetProperty(MailSettings.Sender).GetString().ShouldBe(MailSettings.RotatedSender);
        handler.DomainCalls.Count.ShouldBe(2);
        handler.DomainCalls[1].ApiKey.ShouldBe(key, "the stored key proves the new sender");
        handler.SendCalls.ShouldBeEmpty();

        var unchanged = await MailSettings.PublishAsync(
            actor, changed.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        unchanged.Status.ShouldBe(HttpStatusCode.OK, unchanged.Body);
        handler.DomainCalls.Count.ShouldBe(2, "an unchanged pair makes no provider call");
    }

    [Fact]
    public async Task First_publish_without_a_key_is_refused_as_required_before_any_provider_call()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var refused = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe(SecretPath);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("required");
        handler.Calls.ShouldBeEmpty();
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Fact]
    public async Task Invalid_provider_and_disallowed_domain_are_refused_before_any_provider_call()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var provider = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(provider: "sendgrid", key: MailSettings.Marker("p")));
        provider.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        provider.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(provider).ShouldBe(ProviderPath);
        AiSettingsHttp.ProblemReason(provider).ShouldBe("invalid");

        var sender = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson("Evidgate <no-reply@evil.test>", key: MailSettings.Marker("d")));
        sender.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        sender.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(sender).ShouldBe(SenderPath);
        AiSettingsHttp.ProblemReason(sender).ShouldBe("domain_not_allowed");

        var malformed = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson("not a sender", key: MailSettings.Marker("m")));
        malformed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        AiSettingsHttp.ProblemPath(malformed).ShouldBe(SenderPath);
        AiSettingsHttp.ProblemReason(malformed).ShouldBe("invalid");

        handler.Calls.ShouldBeEmpty();
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Fact]
    public async Task Unverified_or_unlisted_domain_is_refused_and_leaves_the_active_revision_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var published = await MailSettings.PublishValidAsync(actor, MailSettings.Marker("active"));

        handler.Responder = (call, _) => Task.FromResult(
            call.IsDomainList
                ? MailProviderStubHandler.Domains(("mail.evidgate.test", "pending"))
                : MailProviderStubHandler.Accepted());
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);
        var pending = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        pending.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        pending.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(pending).ShouldBe(SenderPath);
        AiSettingsHttp.ProblemReason(pending).ShouldBe("unverified_sender");
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);

        handler.Responder = (call, _) => Task.FromResult(
            call.IsDomainList
                ? MailProviderStubHandler.Domains([], hasMore: true)
                : MailProviderStubHandler.Accepted());
        var unlisted = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        unlisted.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unlisted.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(unlisted).ShouldBe(SecretPath);
        AiSettingsHttp.ProblemReason(unlisted).ShouldBe("not_verified");
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
        (await SettingsDb.SecretVersionCountAsync(world.Database, MailSettings.Group)).ShouldBe(1);
    }

    [Theory]
    [InlineData("send-only", "send_only_key", SecretPath)]
    [InlineData("invalid-key", "invalid_credential", SecretPath)]
    [InlineData("forbidden", "invalid_credential", SecretPath)]
    [InlineData("timeout", "validation_timeout", SecretPath)]
    [InlineData("malformed", "not_verified", SecretPath)]
    [InlineData("unlisted-with-more", "not_verified", SecretPath)]
    [InlineData("server-error", "not_verified", SecretPath)]
    [InlineData("redirect", "not_verified", SecretPath)]
    [InlineData("oversized", "not_verified", SecretPath)]
    public async Task Candidate_key_refusals_leave_the_active_revision_and_secrets_unchanged(
        string kind, string reason, string path)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var activeKey = MailSettings.Marker("active");
        await MailSettings.PublishValidAsync(actor, activeKey);
        var badKey = MailSettings.Marker(kind);
        handler.Responder = (call, _) =>
            Task.FromResult(call.ApiKey == badKey ? Answer(kind) : MailProviderStubHandler.VerifiedBoth());
        var view = await MailSettings.ViewAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var refused = await MailSettings.PublishAsync(actor, view.ETag, MailSettings.PublishJson(key: badKey));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe(path);
        AiSettingsHttp.ProblemReason(refused).ShouldBe(reason);
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
        (await SettingsDb.SecretVersionCountAsync(world.Database, MailSettings.Group)).ShouldBe(1);
        handler.SendCalls.ShouldBeEmpty();
        (await SettingsConsumer.ReadFreshSecretAsync(host, MailSettings.ApiKey, MailSettings.Group)).ShouldBe(activeKey);
    }

    [Fact]
    public async Task Stale_if_match_is_412_and_stores_nothing_without_a_provider_call()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var winner = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("winner")));
        winner.Status.ShouldBe(HttpStatusCode.OK, winner.Body);
        var calls = handler.DomainCalls.Count;
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var loser = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(MailSettings.RotatedSender, key: MailSettings.Marker("loser")));

        loser.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        loser.ErrorCode.ShouldBe("precondition_failed");
        handler.DomainCalls.Count.ShouldBe(calls);
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Fact]
    public async Task Sign_in_older_than_fifteen_minutes_is_refused_before_any_provider_request()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var published = await MailSettings.PublishValidAsync(actor, MailSettings.Marker("fresh"));
        var calls = handler.DomainCalls.Count;
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);
        await OperatorSignInAge.AgeAsync(host, actor.Subject, TimeSpan.FromMinutes(16));

        var newKey = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(key: MailSettings.Marker("old-key")));
        newKey.Status.ShouldBe(HttpStatusCode.Forbidden);
        newKey.ErrorCode.ShouldBe("sign_in_required");

        var senderOnly = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        senderOnly.Status.ShouldBe(HttpStatusCode.Forbidden);
        senderOnly.ErrorCode.ShouldBe("sign_in_required");

        handler.DomainCalls.Count.ShouldBe(calls, "an old sign-in never reaches the provider check");
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Fact]
    public async Task Audit_failure_keeps_the_active_revision_and_the_sweep_retires_the_staged_secret()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var activeKey = MailSettings.Marker("audit-active");
        var published = await MailSettings.PublishValidAsync(actor, activeKey);
        var stateBefore = await SettingsDb.StateAsync(world.Database, MailSettings.Group);
        var publishedRows = await PublishAuditCountAsync(world);

        try
        {
            await SettingsFaults.InjectAuditFailureAsync(host, MailSettings.Group);
            var failed = await MailSettings.PublishAsync(
                actor, published.ETag, MailSettings.PublishJson(key: MailSettings.Marker("audit-staged")));
            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
        }
        finally
        {
            await SettingsFaults.RemoveAsync(host);
        }

        var stateAfter = await SettingsDb.StateAsync(world.Database, MailSettings.Group);
        stateAfter.Revisions.ShouldBe(stateBefore.Revisions);
        stateAfter.CurrentRevision.ShouldBe(stateBefore.CurrentRevision);
        // Staging the secret keeps its own audit row; the refused publish adds none.
        (await PublishAuditCountAsync(world)).ShouldBe(publishedRows);
        var staged = await SettingsDb.ScalarAsync<Guid>(
            world.Database,
            "select id from public.platform_secret_version where group_name = @group and slot = @slot and state = 'staged'",
            ("group", MailSettings.Group), ("slot", MailSettings.ApiKey));
        staged.ShouldNotBe(Guid.Empty);
        await AgeUnusedSecretsAsync(world);

        await SettingsRetire.RunAsync(world.Database);

        (await SettingsDb.SecretStateAsync(world.Database, staged)).ShouldBe("retired");
        (await SettingsDb.CountAsync(
            world.Database,
            "select count(*) from public.platform_secret_version where id = @id and ciphertext is null",
            ("id", staged))).ShouldBe(1);
        (await SettingsDb.CurrentRevisionAsync(world.Database, MailSettings.Group)).ShouldBe(published.RevisionId);
        (await SettingsConsumer.ReadFreshSecretAsync(host, MailSettings.ApiKey, MailSettings.Group)).ShouldBe(activeKey);
    }

    [Fact]
    public async Task Secret_store_failure_on_publish_keeps_the_active_revision()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(
            handler,
            services: collection =>
            {
                collection.RemoveAll<IPlatformSecretProtector>();
                collection.AddSingleton<IPlatformSecretProtector>(new MailSettingsThrowingProtector());
            }));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var failed = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("unsealable")));

        ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
        (await SettingsDb.SecretVersionCountAsync(world.Database, MailSettings.Group)).ShouldBe(0);
    }

    private static HttpResponseMessage Answer(string kind) => kind switch
    {
        "send-only" => MailProviderStubHandler.Json(
            HttpStatusCode.Unauthorized, """{"name":"restricted_api_key","message":"This API key can only send emails"}"""),
        "invalid-key" => MailProviderStubHandler.Json(
            HttpStatusCode.Unauthorized, """{"name":"validation_error","message":"API key is invalid"}"""),
        "forbidden" => MailProviderStubHandler.Json(HttpStatusCode.Forbidden, """{"name":"forbidden"}"""),
        "timeout" => throw new TaskCanceledException("simulated provider timeout"),
        "malformed" => MailProviderStubHandler.Json(HttpStatusCode.OK, "not-json"),
        "unlisted-with-more" => MailProviderStubHandler.Domains([], hasMore: true),
        "server-error" => MailProviderStubHandler.Json(HttpStatusCode.ServiceUnavailable, "{}"),
        "redirect" => MailProviderStubHandler.Json(HttpStatusCode.Found, "{}"),
        _ => MailProviderStubHandler.Json(
            HttpStatusCode.OK,
            "{\"data\":[],\"pad\":\"" + new string('x', ResendDomainProbe.MaxResponseBytes + 100) + "\"}"),
    };

    private static Task<long> PublishAuditCountAsync(SettingsWorld world) => SettingsDb.CountAsync(
        world.Database,
        "select count(*) from public.platform_operator_audit where action = 'platform_setting.publish' and setting_group = @group",
        ("group", MailSettings.Group));

    private static async Task AgeUnusedSecretsAsync(SettingsWorld world)
    {
        await SettingsDb.ExecuteAsync(
            world.Database,
            "update public.platform_secret_version set created_at = now() - interval '2 hours' where group_name = @group",
            ("group", MailSettings.Group));
        await SettingsDb.ExecuteAsync(
            world.Database,
            """
            update public.platform_secret_version
               set superseded_at = now() - interval '2 hours'
             where group_name = @group and state = 'superseded'
            """,
            ("group", MailSettings.Group));
    }
}
