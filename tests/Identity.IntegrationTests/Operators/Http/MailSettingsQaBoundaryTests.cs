using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Notifications.Email;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// QA boundaries for the mail provider, magic-link default and diagnostic routes: the fifteen-minute sign-in
/// boundary on both groups' publish and the diagnostic, the one-hour diagnostic window, sender and key validation
/// edges, malformed and oversized provider answers, and redelivered or precondition-less diagnostic requests.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailSettingsQaBoundaryTests(DatabaseFixture fixture)
{
    private const string MagicLinkGroup = "signin.magic_link";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Half a minute of slack: the age is compared with the database clock while the request runs.
    private static readonly TimeSpan JustInside = TimeSpan.FromMinutes(14) + TimeSpan.FromSeconds(30);

    private static readonly TimeSpan JustOutside = TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Sign_in_just_inside_fifteen_minutes_publishes_both_groups_and_requests_a_diagnostic()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var defaultView = await SettingsApi.ViewAsync(world.Operator, MagicLinkGroup);
        defaultView.Status.ShouldBe(HttpStatusCode.OK, defaultView.Body);
        var mailView = await SettingsApi.ViewAsync(world.Operator, MailSettings.Group);
        mailView.Status.ShouldBe(HttpStatusCode.OK, mailView.Body);
        var domainCalls = world.Provider.DomainCalls;

        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, JustInside);
        MailDiagnosticWorld.AcceptedId(await world.RequestAsync());

        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, JustInside);
        var magicLink = await SettingsApi.PublishAsync(
            world.Operator, defaultView.ETag, """{"fields":{"default_enabled":false}}""", MagicLinkGroup);
        magicLink.Status.ShouldBe(HttpStatusCode.OK, magicLink.Body);
        magicLink.Fields.GetProperty("default_enabled").GetBoolean().ShouldBeFalse();

        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, JustInside);
        var mail = await MailSettings.PublishAsync(
            world.Operator, mailView.ETag, MailSettings.PublishJson("Evidgate Ops <no-reply@evidgate.test>"));
        mail.Status.ShouldBe(HttpStatusCode.OK, mail.Body);
        mail.Fields.GetProperty(MailSettings.Sender).GetString()
            .ShouldBe("Evidgate Ops <no-reply@evidgate.test>");
        world.Provider.DomainCalls.ShouldBe(domainCalls + 1, "the sender-only publish re-proves the stored key");
        (await world.DiagnosticCountAsync()).ShouldBe(1);
        (await world.TaskCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Sign_in_at_fifteen_minutes_one_second_refuses_both_groups_and_the_diagnostic_without_side_effects()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var defaultView = await SettingsApi.ViewAsync(world.Operator, MagicLinkGroup);
        defaultView.Status.ShouldBe(HttpStatusCode.OK, defaultView.Body);
        var mailView = await SettingsApi.ViewAsync(world.Operator, MailSettings.Group);
        mailView.Status.ShouldBe(HttpStatusCode.OK, mailView.Body);
        var defaultBefore = await SettingsDb.StateAsync(world.Database, MagicLinkGroup);
        var mailBefore = await SettingsDb.StateAsync(world.Database, MailSettings.Group);
        var domainCalls = world.Provider.DomainCalls;
        var emailCalls = world.Provider.EmailCalls;

        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, JustOutside);

        var magicLink = await SettingsApi.PublishAsync(
            world.Operator, defaultView.ETag, """{"fields":{"default_enabled":false}}""", MagicLinkGroup);
        magicLink.Status.ShouldBe(HttpStatusCode.Forbidden, magicLink.Body);
        magicLink.ErrorCode.ShouldBe("sign_in_required");

        var mail = await MailSettings.PublishAsync(
            world.Operator, mailView.ETag, MailSettings.PublishJson(MailSettings.RotatedSender));
        mail.Status.ShouldBe(HttpStatusCode.Forbidden, mail.Body);
        mail.ErrorCode.ShouldBe("sign_in_required");

        var diagnostic = await world.RequestAsync();
        diagnostic.Status.ShouldBe(HttpStatusCode.Forbidden, diagnostic.Body);
        diagnostic.ErrorCode.ShouldBe("sign_in_required");

        world.Provider.DomainCalls.ShouldBe(domainCalls, "no refused call reaches the provider");
        world.Provider.EmailCalls.ShouldBe(emailCalls);
        (await world.DiagnosticCountAsync()).ShouldBe(0);
        (await world.TaskCountAsync()).ShouldBe(0);
        (await SettingsDb.StateAsync(world.Database, MagicLinkGroup)).ShouldBe(defaultBefore);
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(mailBefore);
    }

    [Fact]
    public async Task Hourly_limit_counts_only_the_last_sixty_minutes()
    {
        await using (var recent = await MailDiagnosticWorld.CreateAsync(fixture))
        {
            await SeedDiagnosticsAsync(recent, "59 minutes 30 seconds", 3);

            using var refused = await recent.RawRequestAsync();

            refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            refused.Headers.TryGetValues("Retry-After", out var retryAfter).ShouldBeTrue();
            int.Parse(retryAfter!.Single(), CultureInfo.InvariantCulture).ShouldBeInRange(1, 60);
            (await recent.DiagnosticCountAsync()).ShouldBe(3);
            (await recent.TaskCountAsync()).ShouldBe(0);
        }

        await using (var expired = await MailDiagnosticWorld.CreateAsync(fixture))
        {
            await SeedDiagnosticsAsync(expired, "61 minutes", 2);
            await SeedDiagnosticsAsync(expired, "30 minutes", 1);

            var accepted = await expired.RequestAsync();

            MailDiagnosticWorld.AcceptedId(accepted);
            (await expired.DiagnosticCountAsync()).ShouldBe(4);
            (await expired.TaskCountAsync()).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Limit_is_platform_wide_and_refuses_a_second_operator()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        for (var index = 0; index < 3; index++)
        {
            MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        }

        var second = await world.World.SignInOperatorAsync(world.Host);
        second.Subject.ShouldNotBe(world.Operator.Subject);
        var refused = await SettingsApi.SendOperatorAsync(
            second,
            HttpMethod.Post,
            "/internal/operator/mail/diagnostics",
            ifMatch: $"\"{world.Revision:D}\"");

        refused.Status.ShouldBe(HttpStatusCode.TooManyRequests, refused.Body);
        refused.ErrorCode.ShouldBe("rate_limited");
        (await world.DiagnosticCountAsync()).ShouldBe(3);
        (await world.TaskCountAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task Missing_or_malformed_If_Match_on_the_diagnostic_writes_nothing()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);

        var missing = await SettingsApi.SendOperatorAsync(
            world.Operator, HttpMethod.Post, "/internal/operator/mail/diagnostics");
        missing.Status.ShouldBe(HttpStatusCode.PreconditionRequired, missing.Body);
        missing.ErrorCode.ShouldBe("precondition_required");

        var malformed = await SettingsApi.SendOperatorAsync(
            world.Operator, HttpMethod.Post, "/internal/operator/mail/diagnostics", ifMatch: "not-a-guid");
        malformed.Status.ShouldBe(HttpStatusCode.BadRequest, malformed.Body);

        var unquoted = await SettingsApi.SendOperatorAsync(
            world.Operator,
            HttpMethod.Post,
            "/internal/operator/mail/diagnostics",
            ifMatch: world.Revision.ToString("D"));
        unquoted.Status.ShouldBe(HttpStatusCode.BadRequest, unquoted.Body);

        (await world.DiagnosticCountAsync()).ShouldBe(0);
        (await world.TaskCountAsync()).ShouldBe(0);
        world.Provider.EmailCalls.ShouldBe(0);
        world.Provider.DomainCalls.ShouldBe(1, "only the setup publish probed the domain");
    }

    [Fact]
    public async Task Empty_allowed_sender_domains_refuses_every_publish_before_any_provider_call()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler, allowedDomains: string.Empty));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var refused = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("no-domains")));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/fields/sender");
        AiSettingsHttp.ProblemReason(refused).ShouldBe("domain_not_allowed");
        handler.Calls.ShouldBeEmpty();
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Fact]
    public async Task Allowed_domain_matches_trimmed_and_case_folded_and_bad_senders_and_keys_are_refused()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(
            handler, allowedDomains: "  EVIDGATE.TEST , mail.evidgate.test "));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);

        var accepted = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("upper-domain")));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.Body);
        handler.DomainCalls.ShouldHaveSingleItem();
        handler.SendCalls.ShouldBeEmpty();
        var afterAccepted = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var refusedSenders = new (string Sender, string Path, string Reason)[]
        {
            (string.Empty, "/fields/sender", "invalid"),
            (
                "Evidgate\r\nBcc: evil@evidgate.test <no-reply@evidgate.test>",
                "/fields/sender",
                "invalid"
            ),
            ("No Name <>", "/fields/sender", "invalid"),
            ("Evid\u2028gate <no-reply@evidgate.test>", "/fields/sender", "invalid"),
            ("Evidgate <no-reply@evidgate.test", "/fields/sender", "invalid"),
            ("Evidgate <no-reply@evil.test>", "/fields/sender", "domain_not_allowed"),
        };
        foreach (var attempt in refusedSenders)
        {
            var refused = await MailSettings.PublishAsync(
                actor, accepted.ETag, MailSettings.PublishJson(attempt.Sender, key: MailSettings.Marker("bad-sender")));
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, attempt.Sender);
            refused.ErrorCode.ShouldBe("settings_check_failed", attempt.Sender);
            AiSettingsHttp.ProblemPath(refused).ShouldBe(attempt.Path, attempt.Sender);
            AiSettingsHttp.ProblemReason(refused).ShouldBe(attempt.Reason, attempt.Sender);
            handler.Calls.Count.ShouldBe(1, "a refused sender never reaches the provider");
            (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(afterAccepted);
        }

        await AssertMalformedFieldsRefusedAsync(actor, accepted.ETag!, handler);
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(afterAccepted);
    }

    private static async Task AssertMalformedFieldsRefusedAsync(
        SettingsActor actor, string etag, MailProviderStubHandler handler)
    {
        var tooLong = new string('a', 400) + " <no-reply@evidgate.test>";
        var longRefused = await MailSettings.PublishAsync(
            actor, etag, MailSettings.PublishJson(tooLong, key: MailSettings.Marker("too-long")));
        longRefused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        longRefused.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(longRefused).ShouldBe("/fields/sender");
        AiSettingsHttp.ProblemReason(longRefused).ShouldBe("too_long");
        handler.Calls.Count.ShouldBe(1);

        var blankKey = await MailSettings.PublishAsync(
            actor, etag, MailSettings.PublishJson(key: " "));
        blankKey.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        blankKey.ErrorCode.ShouldBe("request_invalid");
        AiSettingsHttp.ProblemPath(blankKey).ShouldBe("/secrets/api_key");
        AiSettingsHttp.ProblemReason(blankKey).ShouldBe("required");
        handler.Calls.Count.ShouldBe(1);

        var badKey = await MailSettings.PublishAsync(
            actor, etag, MailSettings.PublishJson(key: "re_key\nX: y"));
        badKey.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badKey.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(badKey).ShouldBe("/secrets/api_key");
        AiSettingsHttp.ProblemReason(badKey).ShouldBe("invalid_credential");
        handler.Calls.Count.ShouldBe(1, "a key with a control character is refused before the provider check");
    }

    [Theory]
    [InlineData(
        "{\"data\":{\"name\":\"evidgate.test\",\"status\":\"verified\"}}",
        "/secrets/api_key",
        "not_verified")]
    [InlineData(
        "{\"data\":[{\"name\":\"evidgate.test\",\"status\":\"verified\"}],\"has_more\":\"yes\"}",
        "/secrets/api_key",
        "not_verified")]
    [InlineData(
        "{\"data\":[{\"name\":\"evidgate.test\",\"status\":42}]}",
        "/secrets/api_key",
        "not_verified")]
    [InlineData(
        "{\"data\":[{\"name\":\"evidgate.test\",\"status\":\"pending\"}]}",
        "/fields/sender",
        "unverified_sender")]
    [InlineData("{\"data\":[]}", "/fields/sender", "unverified_sender")]
    public async Task Malformed_domain_probe_shapes_refuse_the_candidate_without_sending(
        string body, string path, string reason)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new MailProviderStubHandler
        {
            Responder = (call, _) => Task.FromResult(call.IsDomainList
                ? MailProviderStubHandler.Json(HttpStatusCode.OK, body)
                : MailProviderStubHandler.Accepted()),
        };
        var host = world.NewHost(MailSettings.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var before = await SettingsDb.StateAsync(world.Database, MailSettings.Group);

        var refused = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("shape")));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe(path);
        AiSettingsHttp.ProblemReason(refused).ShouldBe(reason);
        handler.SendCalls.ShouldBeEmpty();
        (await SettingsDb.StateAsync(world.Database, MailSettings.Group)).ShouldBe(before);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"\"}")]
    [InlineData("{\"id\":123}")]
    [InlineData("[]")]
    public async Task Malformed_provider_send_response_ends_failed_with_a_fixed_code(string body)
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        world.Provider.EmailResponse = _ => DiagnosticProvider.Json(HttpStatusCode.OK, body);

        var id = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.DispatchAsync(id);

        var view = await world.GetAsync(id);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("state").GetString().ShouldBe("failed");
        view.Json.GetProperty("failure_code").GetString().ShouldBe("provider_response_unreadable");
        view.Json.GetProperty("finished_at").ValueKind.ShouldNotBe(JsonValueKind.Null);
        world.Provider.EmailCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Oversized_provider_send_response_stops_at_the_bound_and_ends_failed()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var oversize = "{\"id\":\"" + new string('x', ResendEmailSender.MaxResponseBytes + 1024) + "\"}";
        world.Provider.EmailResponse = _ => DiagnosticProvider.Json(HttpStatusCode.OK, oversize);

        var id = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.DispatchAsync(id);

        var view = await world.GetAsync(id);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("state").GetString().ShouldBe("failed");
        view.Json.GetProperty("failure_code").GetString().ShouldBe("provider_response_unreadable");
        world.Provider.EmailCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Redelivered_task_after_success_or_stale_failure_sends_at_most_once_and_keeps_the_row()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var accepted = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.DispatchAsync(accepted);
        var first = await world.GetAsync(accepted);
        first.Json.GetProperty("state").GetString().ShouldBe("provider_accepted");
        var finishedAt = first.Json.GetProperty("finished_at").GetDateTimeOffset();
        world.Provider.EmailCalls.ShouldBe(1);

        await world.DispatchAsync(accepted);
        await world.DispatchAsync(accepted);

        world.Provider.EmailCalls.ShouldBe(1, "an ended row never reaches the provider again");
        var afterRedelivery = await world.GetAsync(accepted);
        afterRedelivery.Json.GetProperty("state").GetString().ShouldBe("provider_accepted");
        afterRedelivery.Json.GetProperty("finished_at").GetDateTimeOffset().ShouldBe(finishedAt);

        var stale = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.PublishMailAsync(world.Key + "_second");
        await world.DispatchAsync(stale);
        var failed = await world.GetAsync(stale);
        failed.Json.GetProperty("state").GetString().ShouldBe("failed");
        failed.Json.GetProperty("failure_code").GetString().ShouldBe("configuration_changed");
        var calls = world.Provider.EmailCalls;

        await world.DispatchAsync(stale);

        world.Provider.EmailCalls.ShouldBe(calls, "a redelivered stale row never reaches the provider");
        (await world.GetAsync(stale)).Json.GetProperty("failure_code").GetString()
            .ShouldBe("configuration_changed");
    }

    private static Task SeedDiagnosticsAsync(MailDiagnosticWorld world, string age, int count) =>
        SettingsDb.ExecuteAsync(
            world.Database,
            $"""
            insert into public.mail_diagnostic (revision_id, requested_by, state, created_at)
            select @rev, o.id, 'queued', now() - interval '{age}'
              from public.platform_operator o
             cross join generate_series(1, {count})
             where o.subject = @subject
            """,
            ("rev", world.Revision), ("subject", world.Operator.Subject));
}
