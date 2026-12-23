using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The operator's mail test through the real operator host, the published mail settings revision and the real
/// Resend sender over a local HTTP handler: admission, refusals, the hourly limit and the four end states.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailDiagnosticRouteTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_four_states_are_observed_through_the_read_route()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);

        // queued: admitted, not yet dispatched.
        var queued = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        var queuedView = await world.GetAsync(queued);
        queuedView.Status.ShouldBe(HttpStatusCode.OK, queuedView.Body);
        queuedView.Json.GetProperty("state").GetString().ShouldBe("queued");
        queuedView.Json.GetProperty("failure_code").ValueKind.ShouldBe(JsonValueKind.Null);
        queuedView.Json.GetProperty("finished_at").ValueKind.ShouldBe(JsonValueKind.Null);
        queuedView.Json.GetProperty("created_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));

        // provider_accepted: the provider took the message; the answer never calls it delivered.
        await world.DispatchAsync(queued);
        var acceptedView = await world.GetAsync(queued);
        acceptedView.Status.ShouldBe(HttpStatusCode.OK, acceptedView.Body);
        acceptedView.Json.GetProperty("state").GetString().ShouldBe("provider_accepted");
        acceptedView.Json.GetProperty("failure_code").ValueKind.ShouldBe(JsonValueKind.Null);
        acceptedView.Json.GetProperty("finished_at").ValueKind.ShouldNotBe(JsonValueKind.Null);
        acceptedView.Body.ShouldNotContain("delivered", Case.Insensitive);
        world.Provider.EmailCalls.ShouldBe(1);
        world.Provider.Requests.Single(request => request.Method == "POST")
            .IdempotencyKey!.ShouldContain(queued.ToString("D"));

        // failed: a provider refusal ends failed with its fixed code, never the provider's text.
        world.Provider.EmailResponse = _ => DiagnosticProvider.Json(
            HttpStatusCode.UnprocessableEntity,
            "{\"name\":\"validation_error\",\"message\":\"" + world.Marker + "\"}");
        var failed = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.DispatchAsync(failed);
        var failedView = await world.GetAsync(failed);
        failedView.Status.ShouldBe(HttpStatusCode.OK, failedView.Body);
        failedView.Json.GetProperty("state").GetString().ShouldBe("failed");
        failedView.Json.GetProperty("failure_code").GetString().ShouldBe("provider_rejected_422");
        failedView.Body.ShouldNotContain(world.Marker, Case.Insensitive);

        // suppressed: an address on the platform suppression list ends suppressed without a provider call.
        var callsBefore = world.Provider.EmailCalls;
        var hash = HMACSHA256.HashData(new byte[32], Encoding.UTF8.GetBytes(world.Recipient.Trim().ToLowerInvariant()));
        await SettingsDb.ExecuteAsync(
            world.Database,
            """
            insert into public.email_suppression (address_hash, reason, provider_event_id, payload_hash)
            values (@hash, 'bounce', @event, @payload)
            """,
            ("hash", hash), ("event", "evt-" + Guid.CreateVersion7().ToString("N")),
            ("payload", SHA256.HashData(Encoding.UTF8.GetBytes("suppressed"))));
        var suppressed = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        await world.DispatchAsync(suppressed);
        var suppressedView = await world.GetAsync(suppressed);
        suppressedView.Status.ShouldBe(HttpStatusCode.OK, suppressedView.Body);
        suppressedView.Json.GetProperty("state").GetString().ShouldBe("suppressed");
        suppressedView.Json.GetProperty("failure_code").GetString().ShouldBe("address_suppressed");
        world.Provider.EmailCalls.ShouldBe(callsBefore, "a suppressed address must not reach the provider");
    }

    [Fact]
    public async Task Stale_revision_at_dispatch_fails_configuration_changed_and_never_calls_the_provider()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var first = world.Revision;
        var id = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());

        var second = await world.PublishMailAsync(world.Key + "_next");
        second.ShouldNotBe(first);
        var callsBefore = world.Provider.EmailCalls;

        await world.DispatchAsync(id);

        var view = await world.GetAsync(id);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        view.Json.GetProperty("state").GetString().ShouldBe("failed");
        view.Json.GetProperty("failure_code").GetString().ShouldBe("configuration_changed");
        world.Provider.EmailCalls.ShouldBe(callsBefore, "the pinned revision is no longer active, so the provider is not called");
    }

    [Fact]
    public async Task Publishing_before_the_request_refuses_with_412_and_writes_no_row()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var observed = world.Revision;
        await world.PublishMailAsync(world.Key + "_next");

        var answer = await world.RequestAsync(observed);

        answer.Status.ShouldBe(HttpStatusCode.PreconditionFailed, answer.Body);
        (await world.DiagnosticCountAsync()).ShouldBe(0);
        (await world.TaskCountAsync()).ShouldBe(0);
        world.Provider.EmailCalls.ShouldBe(0);
    }

    [Fact]
    public async Task The_fourth_request_within_the_hour_is_refused_with_429_and_Retry_After()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        for (var index = 0; index < 3; index++)
        {
            MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        }

        using var refused = await world.RawRequestAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.TryGetValues("Retry-After", out var retryAfter).ShouldBeTrue();
        var seconds = int.Parse(retryAfter!.Single(), System.Globalization.CultureInfo.InvariantCulture);
        seconds.ShouldBeInRange(1, 3600);
        var body = await refused.Content.ReadAsStringAsync(Token);
        using (var document = JsonDocument.Parse(body))
        {
            document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("rate_limited");
        }

        (await world.DiagnosticCountAsync()).ShouldBe(3);
        (await world.TaskCountAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task Twenty_parallel_requests_admit_exactly_three()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => world.RequestAsync()));

        answers.Count(answer => answer.Status == HttpStatusCode.Accepted).ShouldBe(3);
        answers.Count(answer => answer.Status == HttpStatusCode.TooManyRequests).ShouldBe(17);
        (await world.DiagnosticCountAsync()).ShouldBe(3);
        (await world.TaskCountAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task Marker_in_recipient_key_and_provider_error_never_reaches_a_response_row_log_or_key()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        world.Provider.EmailResponse = _ => DiagnosticProvider.Json(
            HttpStatusCode.UnprocessableEntity,
            "{\"name\":\"validation_error\",\"message\":\"boom " + world.Marker + "\"}");

        var request = await world.RequestAsync();
        var id = MailDiagnosticWorld.AcceptedId(request);
        await world.DispatchAsync(id);
        var read = await world.GetAsync(id);

        request.Body.ShouldNotContain(world.Marker, Case.Insensitive);
        read.Body.ShouldNotContain(world.Marker, Case.Insensitive);
        read.Json.GetProperty("failure_code").GetString().ShouldBe("provider_rejected_422");

        var audit = await world.JsonAsync(
            "select row_to_json(a)::text from public.platform_operator_audit a where action = 'mail.diagnostic.request'");
        var task = await world.JsonAsync(
            "select row_to_json(t)::text from public.task t where task_type = 'mail.diagnostic.send'");
        var row = await world.JsonAsync("select row_to_json(d)::text from public.mail_diagnostic d");
        audit.ShouldNotBeNull();
        audit!.ShouldNotContain(world.Marker, Case.Insensitive);
        task!.ShouldNotContain(world.Marker, Case.Insensitive);
        row!.ShouldNotContain(world.Marker, Case.Insensitive);

        var logs = world.Logs.Entries;
        logs.ShouldNotBeEmpty("the handler logs its outcome");
        foreach (var entry in logs)
        {
            entry.Message.ShouldNotContain(world.Marker, Case.Insensitive);
            (entry.Exception ?? string.Empty).ShouldNotContain(world.Marker, Case.Insensitive);
            entry.State.ShouldAllBe(value => !value.Contains(world.Marker, StringComparison.OrdinalIgnoreCase));
            entry.Scopes.ShouldAllBe(value => !value.Contains(world.Marker, StringComparison.OrdinalIgnoreCase));
        }

        world.Provider.Requests.Single(call => call.Method == "POST")
            .IdempotencyKey!.ShouldNotContain(world.Marker, Case.Insensitive);
    }

    [Fact]
    public async Task Recipient_missing_and_mail_disabled_are_refused_before_any_write()
    {
        await using (var missing = await MailDiagnosticWorld.CreateAsync(fixture, recipientConfigured: false))
        {
            var answer = await missing.RequestAsync();
            answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body);
            answer.ErrorCode.ShouldBe("diagnostic_recipient_missing");
            (await missing.DiagnosticCountAsync()).ShouldBe(0);
            (await missing.TaskCountAsync()).ShouldBe(0);
            missing.Provider.EmailCalls.ShouldBe(0);
        }

        await using (var disabled = await MailDiagnosticWorld.CreateAsync(fixture, emailEnabled: false))
        {
            var answer = await disabled.RequestAsync();
            answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.Body);
            answer.ErrorCode.ShouldBe("mail_disabled");
            (await disabled.DiagnosticCountAsync()).ShouldBe(0);
            (await disabled.TaskCountAsync()).ShouldBe(0);
            disabled.Provider.EmailCalls.ShouldBe(0);
        }
    }

    [Fact]
    public async Task Old_sign_in_is_refused_like_a_settings_publish_with_no_row()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, TimeSpan.FromMinutes(16));

        var answer = await world.RequestAsync();

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body);
        answer.ErrorCode.ShouldBe("sign_in_required");
        (await world.DiagnosticCountAsync()).ShouldBe(0);
        world.Provider.EmailCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Tenant_billing_and_wrong_host_credentials_are_refused_with_no_row()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture, tenantSurface: true);
        var client = world.Host.CreateTenantClient();
        var org = await OperatorHttpSupportHelpers.SeedOrgAsync(world.Host, "mail");
        var project = await OperatorHttpSupportHelpers.SeedProjectAsync(world.Host, org, "mail-project");
        var admin = await world.Host.SignInMemberAsync(client, org, project, "tenant_admin");
        var credentials = await OperatorHttpTenantCredentials.MintAsync(client, admin, DateTimeOffset.UtcNow.AddHours(1));
        var callsBefore = world.Provider.EmailCalls;

        using var operatorClient = world.Host.CreateOperatorClient();

        using (var tenant = await operatorClient.SendAsync(
                   OperatorHttpTenantCredentials.Request(
                       HttpMethod.Post, "/internal/operator/mail/diagnostics", admin, mutation: true),
                   Token))
        {
            tenant.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach (var bearer in new[] { credentials.ApiToken, credentials.CiToken })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/mail/diagnostics");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            using var response = await operatorClient.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        await LeaveOnlyABillingRoleAsync(world, org, admin.UserId);
        using (var billing = await operatorClient.SendAsync(
                   OperatorHttpTenantCredentials.Request(
                       HttpMethod.Post, "/internal/operator/mail/diagnostics", admin, mutation: true),
                   Token))
        {
            billing.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var wrongHost = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/mail/diagnostics"))
        {
            wrongHost.Headers.TryAddWithoutValidation("Cookie", world.Operator.Signed.CookieHeader);
            wrongHost.Headers.TryAddWithoutValidation("Origin", OperatorHttpTenantCredentials.CustomerOrigin);
            using var response = await client.SendAsync(wrongHost, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, "the customer origin serves no operator route");
        }

        (await world.DiagnosticCountAsync()).ShouldBe(0);
        (await world.TaskCountAsync()).ShouldBe(0);
        world.Provider.EmailCalls.ShouldBe(callsBefore);
    }

    // The evaluator filters staff permissions out of a member, so the effective grant is empty; still a member
    // with that role.
    private static async Task LeaveOnlyABillingRoleAsync(MailDiagnosticWorld world, Guid org, Guid userId)
    {
        var billingRole = Guid.CreateVersion7();
        await SettingsDb.ExecuteAsync(
            world.Database,
            "insert into public.role (id, org_id, code, name, is_builtin, kind) values (@id, @org, 'billing_reader', 'Billing reader', false, 'member')",
            ("id", billingRole), ("org", org));
        await SettingsDb.ExecuteAsync(
            world.Database,
            "insert into public.role_permission (id, org_id, role_id, permission_code) values (@id, @org, @role, 'billing:read')",
            ("id", Guid.CreateVersion7()), ("org", org), ("role", billingRole));
        await SettingsDb.ExecuteAsync(
            world.Database,
            "delete from public.membership_role where org_id = @org and membership_id in (select id from public.membership where user_id = @user and org_id = @org)",
            ("org", org), ("user", userId));
        await SettingsDb.ExecuteAsync(
            world.Database,
            """
            insert into public.membership_role (id, org_id, membership_id, role_id, granted_at, created_at, updated_at, version)
            select gen_random_uuid(), @org, m.id, @role, now(), now(), now(), 1
              from public.membership m
             where m.user_id = @user and m.org_id = @org
            """,
            ("org", org), ("user", userId), ("role", billingRole));
    }

    [Fact]
    public async Task No_recorded_MFA_refuses_the_operator_before_any_row()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Notifications:EmailEnabled"] = "true",
            ["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>",
            ["EVIDGATE:Notifications:AllowedSenderDomains"] = "evidgate.test",
            ["EVIDGATE:Notifications:DiagnosticRecipient"] = "someone@diagnostic.evidgate.test",
            ["EVIDGATE:Notifications:SuppressionPepper"] = Convert.ToBase64String(new byte[32]),
        };
        var provider = new DiagnosticProvider();
        using var host = new OperatorHttpTestHost(
            world.Database,
            extraConfiguration: extra,
            includeAssurance: false,
            clockStart: DateTimeOffset.UtcNow,
            configureServices: services =>
            {
                services.AddHttpClient("ResendDomainProbe").ConfigurePrimaryHttpMessageHandler(() => provider);
                services.AddHttpClient<Evidgate.Modules.Notifications.Email.ResendEmailSender>()
                    .ConfigurePrimaryHttpMessageHandler(() => provider);
            });
        await host.SeedOperatorAsync("no-mfa-" + Guid.CreateVersion7().ToString("N"));
        using var client = host.CreateOperatorClient();
        using var start = await client.GetAsync("/internal/operator/auth/start", Token);
        start.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var post = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/mail/diagnostics");
        using var answer = await client.SendAsync(post, Token);
        answer.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SettingsDb.ScalarAsync<long>(world.Database, "select count(*) from public.mail_diagnostic")).ShouldBe(0);
        provider.EmailCalls.ShouldBe(0);
    }
}
