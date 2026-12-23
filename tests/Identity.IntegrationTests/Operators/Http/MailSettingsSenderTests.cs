using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The live sender resolves the active mail provider revision per dispatch: one host switches pair without a
/// restart, a stale pin or unreadable secret refuses before the provider, and availability counts a published key.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailSettingsSenderTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_next_send_after_a_publish_on_the_same_host_uses_the_new_sender_and_key()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var firstKey = MailSettings.Marker("pair-one");
        var first = await MailSettings.PublishValidAsync(actor, firstKey);
        var sender = host.Services.GetRequiredService<IEmailSender>();
        var firstQueued = Message("first@example.test");
        var secondQueued = Message("second@example.test");

        var firstResult = await sender.SendAsync(firstQueued, "queued-1", Token);
        firstResult.Outcome.ShouldBe(EmailSendOutcome.Sent);
        handler.SendCalls.ShouldHaveSingleItem();
        handler.SendCalls[0].ApiKey.ShouldBe(firstKey);
        handler.SendCalls[0].From.ShouldBe(MailSettings.BaselineSender);

        var secondKey = MailSettings.Marker("pair-two");
        var second = await MailSettings.PublishAsync(
            actor, first.ETag, MailSettings.PublishJson(MailSettings.RotatedSender, key: secondKey));
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);

        var secondResult = await sender.SendAsync(secondQueued, "queued-2", Token);

        secondResult.Outcome.ShouldBe(EmailSendOutcome.Sent);
        handler.SendCalls.Count.ShouldBe(2);
        handler.SendCalls[1].ApiKey.ShouldBe(secondKey);
        handler.SendCalls[1].From.ShouldBe(MailSettings.RotatedSender);
    }

    [Fact]
    public async Task A_queued_mail_leaves_under_the_pair_in_force_when_the_worker_sends_it()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var first = await MailSettings.PublishValidAsync(actor, MailSettings.Marker("queued-old"));
        var mail = await QueuedMail.CreateAsync(world.Database, host);
        var retried = await mail.EnqueueAsync("retried@example.test");

        handler.Responder = (call, _) => Task.FromResult(call.IsDomainList
            ? MailProviderStubHandler.VerifiedBoth()
            : MailProviderStubHandler.Json(HttpStatusCode.InternalServerError, "{}"));
        await Should.ThrowAsync<TaskRetryException>(() => mail.RunAsync(retried));
        handler.SendCalls.ShouldHaveSingleItem().From.ShouldBe(MailSettings.BaselineSender);

        var secondKey = MailSettings.Marker("queued-new");
        var second = await MailSettings.PublishAsync(
            actor, first.ETag, MailSettings.PublishJson(MailSettings.RotatedSender, key: secondKey));
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        handler.Responder = null;
        await mail.RunAsync(retried);

        var sent = handler.SendCalls[^1];
        sent.ApiKey.ShouldBe(secondKey);
        sent.From.ShouldBe(MailSettings.RotatedSender);
        sent.IdempotencyKey.ShouldBe(retried.ToString("D"), "a retry keeps the key of the first attempt");
        (await mail.StateAsync(retried)).ShouldBe("sent");

        await mail.RunAsync(retried);
        handler.SendCalls.Count.ShouldBe(2, "a redelivered task sends nothing");

        await mail.SuppressAsync("blocked@example.test");
        var blocked = await mail.EnqueueAsync("blocked@example.test");
        await mail.RunAsync(blocked);
        handler.SendCalls.Count.ShouldBe(2, "a suppressed address is never sent to");
        (await mail.StateAsync(blocked)).ShouldBe("suppressed");
    }

    [Fact]
    public async Task Rejected_candidate_leaves_the_previous_pair_sending()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var activeKey = MailSettings.Marker("previous");
        var published = await MailSettings.PublishValidAsync(actor, activeKey);
        var badKey = MailSettings.Marker("rejected");
        handler.Responder = (call, _) => Task.FromResult(call.ApiKey == badKey
            ? MailProviderStubHandler.Json(
                HttpStatusCode.Unauthorized, """{"name":"restricted_api_key","message":"send only"}""")
            : call.IsDomainList ? MailProviderStubHandler.VerifiedBoth() : MailProviderStubHandler.Accepted());

        var refused = await MailSettings.PublishAsync(
            actor, published.ETag, MailSettings.PublishJson(MailSettings.RotatedSender, key: badKey));
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("send_only_key");

        var sender = host.Services.GetRequiredService<IEmailSender>();
        var result = await sender.SendAsync(Message(), "after-refusal", Token);

        result.Outcome.ShouldBe(EmailSendOutcome.Sent);
        var sent = handler.SendCalls.ShouldHaveSingleItem();
        sent.ApiKey.ShouldBe(activeKey);
        sent.From.ShouldBe(MailSettings.BaselineSender);
    }

    [Fact]
    public async Task Stale_pinned_revision_is_refused_without_a_provider_call()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var first = await MailSettings.PublishValidAsync(actor, MailSettings.Marker("rev-one"));
        var secondKey = MailSettings.Marker("rev-two");
        var second = await MailSettings.PublishAsync(
            actor, first.ETag, MailSettings.PublishJson(MailSettings.RotatedSender, key: secondKey));
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        var sender = host.Services.GetRequiredService<IEmailSender>();

        var stale = await sender.SendAsync(Message(revision: first.RevisionId), "stale-pin", Token);
        AssertRefused(stale, "configuration_changed");
        handler.SendCalls.ShouldBeEmpty();

        var unknown = await sender.SendAsync(Message(revision: Guid.CreateVersion7()), "unknown-pin", Token);
        AssertRefused(unknown, "configuration_changed");
        handler.SendCalls.ShouldBeEmpty();

        var current = await sender.SendAsync(Message(revision: second.RevisionId), "current-pin", Token);
        current.Outcome.ShouldBe(EmailSendOutcome.Sent);
        var request = handler.SendCalls.ShouldHaveSingleItem();
        request.ApiKey.ShouldBe(secondKey);
        request.From.ShouldBe(MailSettings.RotatedSender);
    }

    [Fact]
    public async Task Pin_on_the_current_revision_without_a_published_key_sends_under_the_deployment_pair()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var sender = host.Services.GetRequiredService<IEmailSender>();

        var sent = await sender.SendAsync(Message(revision: baseline.RevisionId), "seed-pin", Token);

        sent.Outcome.ShouldBe(EmailSendOutcome.Sent);
        (await KeyConfiguredAsync(actor)).ShouldBeTrue("the deployment key is the one in use");
        var seed = handler.SendCalls.ShouldHaveSingleItem();
        seed.From.ShouldBe(MailSettings.BaselineSender);
        seed.ApiKey.ShouldBe(MailSettings.DeploymentKey);

        var other = await sender.SendAsync(Message(revision: Guid.CreateVersion7()), "seed-stale-pin", Token);
        AssertRefused(other, "configuration_changed");
        handler.SendCalls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Unreadable_published_secret_fails_closed_without_calling_the_provider()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(
            handler,
            services: collection =>
            {
                collection.RemoveAll<IPlatformSecretProtector>();
                collection.AddSingleton<IPlatformSecretProtector>(new MailSettingsUnreadableProtector());
            }));
        var actor = await world.SignInOperatorAsync(host);
        await MailSettings.PublishValidAsync(actor, MailSettings.Marker("unreadable"));
        var sender = host.Services.GetRequiredService<IEmailSender>();

        var result = await sender.SendAsync(Message(), "unreadable-secret", Token);

        result.Outcome.ShouldBe(EmailSendOutcome.Retryable);
        result.ErrorCode.ShouldBe("provider_not_configured");
        handler.SendCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Magic_link_availability_counts_a_published_key()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler, extra: new Dictionary<string, string?>
        {
            [SecretNames.ToConfigurationKey(SecretNames.ResendApiKey)] = string.Empty,
        }));
        var actor = await world.SignInOperatorAsync(host);
        var mailer = host.Services.GetRequiredService<ISignInLinkMailer>();
        await SettingsConsumer.Of(host).RequireFreshAsync(MailSettings.Group, Token);

        (await mailer.IsAvailableAsync(Token)).ShouldBeFalse("no deployment key and no published key");
        (await KeyConfiguredAsync(actor)).ShouldBeFalse();

        await MailSettings.PublishValidAsync(actor, MailSettings.Marker("published-only"));

        (await SettingsConsumer.Of(host).RequireFreshAsync(MailSettings.Group, Token)).ShouldNotBeNull();
        (await mailer.IsAvailableAsync(Token)).ShouldBeTrue("a published key makes the mailer usable");
        host.Services.GetRequiredService<ISignInLinkMailer>().ShouldBeSameAs(mailer);
    }

    [Fact]
    public async Task Publishing_never_turns_mail_on()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler, emailEnabled: false));
        var actor = await world.SignInOperatorAsync(host);
        var published = await MailSettings.PublishValidAsync(actor, MailSettings.Marker("mail-off"));
        published.Status.ShouldBe(HttpStatusCode.OK);

        var sender = host.Services.GetRequiredService<IEmailSender>();
        var result = await sender.SendAsync(Message(), "mail-off-send", Token);
        var mailer = host.Services.GetRequiredService<ISignInLinkMailer>();

        result.Outcome.ShouldBe(EmailSendOutcome.Retryable);
        result.ErrorCode.ShouldBe("mail_disabled");
        handler.SendCalls.ShouldBeEmpty();
        (await mailer.IsAvailableAsync(Token)).ShouldBeFalse();
    }

    private static void AssertRefused(EmailSendResult result, string errorCode)
    {
        result.Outcome.ShouldBe(EmailSendOutcome.Permanent);
        result.ErrorCode.ShouldBe(errorCode);
    }

    private static async Task<bool> KeyConfiguredAsync(SettingsActor actor)
    {
        var view = await MailSettings.ViewAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        return view.Json.GetProperty("secrets").GetProperty(MailSettings.ApiKey).GetProperty("configured").GetBoolean();
    }

    private static EmailMessage Message(string recipient = "member@example.test", Guid? revision = null) => new()
    {
        Recipient = recipient,
        Subject = "Notification",
        Text = "Plain body",
        Html = "<p>Html body</p>",
        ConfigurationRevision = revision,
    };
}
