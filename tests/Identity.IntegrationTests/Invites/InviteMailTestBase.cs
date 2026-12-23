using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Identity.Invites;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Invites;

/// <summary>
/// Shared arrangement of the invite mail suites: the real Api host with mail switched on through
/// configuration, a spy <see cref="IEmailSender"/> that records every mail handed to the provider (never sends),
/// and the helpers that drive the two task handlers the invite mail crosses
/// (<c>identity.invite.notify</c>, then <c>notification.send</c>) through the host's task-handler registry.
/// </summary>
public abstract class InviteMailTestBase : InviteTestBase
{
    /// <summary>The public base URL the host is configured with; the invite link is built from its origin only.</summary>
    internal const string PublicBaseUrl = "https://app.evidgate.test";

    /// <summary>The outbox task type of a notification send.</summary>
    internal const string NotificationSendTaskType = "notification.send";

    private readonly HashSet<Guid> _dispatchedSends = [];

    protected InviteMailTestBase(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>A host with the invite link origin configured and mail on or off as asked.</summary>
    private protected IdentityApiFactory StartHost(
        Guid org,
        SpyEmailSender sender,
        CapturingLoggerProvider? logs,
        bool emailEnabled = true)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Login:PublicBaseUrl"] = PublicBaseUrl,
            ["EVIDGATE:Notifications:EmailEnabled"] = emailEnabled ? "true" : "false",
            ["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>",
            ["EVIDGATE:Notifications:SuppressionPepper"] = Convert.ToBase64String(new byte[32]),
        };

        return IdentityApiFactory.Start(
            Fixture,
            new IdentityHostSetup(
                org,
                Principal: RequestPrincipal.Member(IdentityApiFactory.DefaultActor(Fixture, org)),
                Evaluator: new GrantAllPermissionEvaluator(),
                Services: services =>
                {
                    services.AddSingleton<IEmailSender>(sender);

                    if (logs is not null)
                    {
                        services.AddSingleton<ILoggerProvider>(logs);
                    }
                },
                Configuration: settings));
    }

    /// <summary>Creates one invite through the route and returns its membership id and the one-time token.</summary>
    protected static async Task<(Guid Id, string Token)> CreateInviteAsync(
        HttpClient client,
        Guid org,
        string email,
        string idempotencyKey)
    {
        using var content = new StringContent(
            "{\"email\":" + JsonSerializer.Serialize(email) + "}",
            Encoding.UTF8,
            "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/orgs/{org}/memberships")
        {
            Content = content,
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);

        using var document = JsonDocument.Parse(body);
        var id = document.RootElement.GetProperty("id").GetGuid();
        var token = document.RootElement.GetProperty("invite_token").GetString();
        string.IsNullOrWhiteSpace(token).ShouldBeFalse("the create answers the token once");

        return (id, token!);
    }

    /// <summary>Runs <c>identity.invite.notify</c> for the outbox row of one mint.</summary>
    private protected async Task RunInviteNotifyAsync(
        IdentityApiFactory factory,
        Guid org,
        Guid membershipId,
        int inviteVersion)
    {
        var key = InviteNotifications.IdempotencyKey(membershipId, inviteVersion);
        var payload = await TextOwnerAsync(
            """
            select payload::text from public.outbox
             where org_id = @org and task_type = @task and idempotency_key = @key
            """,
            ("org", org), ("task", InviteNotifications.TaskType), ("key", key));

        payload.ShouldNotBeNullOrEmpty($"the mint left an {InviteNotifications.TaskType} outbox row");
        await RunScopedTaskAsync(factory, org, InviteNotifications.TaskType, payload);
    }

    /// <summary>Runs every not-yet-run <c>notification.send</c> outbox row of the org through its handler.</summary>
    /// <returns>How many rows were run.</returns>
    private protected async Task<int> RunNotificationSendsAsync(IdentityApiFactory factory, Guid org)
    {
        var json = await TextOwnerAsync(
            """
            select coalesce(
                jsonb_agg(jsonb_build_object('id', o.id, 'payload', o.payload) order by o.created_at, o.id),
                '[]'::jsonb)::text
              from public.outbox o
             where o.org_id = @org and o.task_type = @task
            """,
            ("org", org), ("task", NotificationSendTaskType));

        using var document = JsonDocument.Parse(json);
        var ran = 0;

        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (!_dispatchedSends.Add(row.GetProperty("id").GetGuid()))
            {
                continue;
            }

            await RunScopedTaskAsync(factory, org, NotificationSendTaskType, row.GetProperty("payload").GetRawText());
            ran++;
        }

        return ran;
    }

    /// <summary>
    /// The notification row filed for one mint, as a JSON object, or null when the notify handler wrote none.
    /// </summary>
    protected async Task<JsonElement?> NotificationAsync(Guid org, Guid membershipId, int inviteVersion)
    {
        var json = await TextOwnerAsync(
            "select to_jsonb(n)::text from public.notification n where n.org_id = @org and n.notification_key = @key",
            ("org", org), ("key", NotificationKey(membershipId, inviteVersion)));

        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>The request key of one invite mint (<c>invite:&lt;membershipId&gt;:&lt;invite_version&gt;</c>).</summary>
    protected static string NotificationKey(Guid membershipId, int inviteVersion) =>
        $"invite:{membershipId:D}:{inviteVersion}";

    /// <summary>How many sealed token rows the membership holds.</summary>
    protected Task<long> SealedCountAsync(Guid org, Guid membershipId) =>
        ScalarOwnerAsync<long>(
            "select count(*) from public.invite_mail_secret where org_id = @org and membership_id = @id",
            ("org", org), ("id", membershipId));

    /// <summary>The sealed row's invite version, or null when the row is gone.</summary>
    protected async Task<long?> SealedVersionAsync(Guid org, Guid membershipId) =>
        await ScalarOwnerAsync<long?>(
            "select invite_version from public.invite_mail_secret where org_id = @org and membership_id = @id",
            ("org", org), ("id", membershipId));

    /// <summary>Stages <paramref name="token"/> on the real <c>POST /v1/auth/invite-token</c> route.</summary>
    protected static async Task<HttpResponseMessage> StageInviteTokenAsync(
        HttpClient client,
        string token,
        CancellationToken cancellationToken)
    {
        using var content = new StringContent(
            "{\"invite_token\":" + JsonSerializer.Serialize(token) + "}",
            Encoding.UTF8,
            "application/json");

        return await client.PostAsync("/v1/auth/invite-token", content, cancellationToken);
    }

    /// <summary>The invite token carried by the one link in a captured mail, or null when no configured-origin link is present.</summary>
    protected static string? InviteTokenFromMail(EmailMessage mail)
    {
        var match = Regex.Match(
            mail.Text + "\n" + mail.Html,
            Regex.Escape(PublicBaseUrl) + @"/invite#invite_token=([A-Za-z0-9_%\-]+)",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : null;
    }

    /// <summary>One body-less POST with an <c>Idempotency-Key</c> (the resend and cancel routes).</summary>
    protected static async Task<HttpResponseMessage> PostIdempotentAsync(
        HttpClient client,
        string path,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>The name of the org, as the invite template's <c>organization_name</c> carries it.</summary>
    protected Task<string> OrganizationNameAsync(Guid org) =>
        TextOwnerAsync("select name from public.organization where id = @org", ("org", org));

    /// <summary>One text value on the owner connection (null reads as empty).</summary>
    protected async Task<string> TextOwnerAsync(string sql, params (string Name, object Value)[] parameters) =>
        await ScalarOwnerAsync<string?>(sql, parameters) ?? string.Empty;

    /// <summary>Seeds an existing account with <paramref name="locale"/> as its preferred language.</summary>
    protected Task SeedAccountAsync(string email, string locale) =>
        Fixture.SeedAsync(
            """insert into public."user" (id, email, preferred_locale) values (@id, @email, @locale)""",
            [("id", Guid.CreateVersion7()), ("email", email), ("locale", locale)],
            Token);

    // The Api host composes no task queue, so there is no handler registry to ask: the adapter the queue would use is
    // built around the module's own registered handler.
    private static async Task RunScopedTaskAsync(IdentityApiFactory factory, Guid org, string taskType, string payload)
    {
        if (taskType == NotificationSendTaskType)
        {
            var send = new TransactionlessTaskHandlerAdapter<NotificationSendPayload>(
                factory.Services.GetRequiredService<NotificationSendHandler>());
            await send.InvokeWithoutScopeAsync(payload, org, Token);
            return;
        }

        var notify = new TaskHandlerAdapter<InviteNotifyPayload>(
            factory.Services.GetRequiredService<InviteNotifyTaskHandler>());
        var scopes = factory.Services.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(org, cancellationToken: Token);
        await notify.InvokeAsync(payload, scope, Token);
        await scope.CommitAsync(Token);
    }
}

/// <summary>Stands in for the provider boundary: records every mail and never sends anything.</summary>
internal sealed class SpyEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    /// <summary>Every mail handed over, in order.</summary>
    public IReadOnlyList<EmailMessage> Sent => _sent.ToArray();

    /// <inheritdoc />
    public Task<EmailSendResult> SendAsync(
        EmailMessage message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        _sent.Enqueue(message);
        return Task.FromResult(new EmailSendResult(EmailSendOutcome.Sent, ProviderMessageId: "spy-" + idempotencyKey));
    }
}
