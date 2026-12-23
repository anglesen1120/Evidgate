using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Evidgate.Testing;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A real PostgreSQL tenant database with the notifications module registered, a spy provider sender, a fake
/// closed clock and captured logs. Nothing here reaches the network.
/// </summary>
internal sealed class NotificationTestWorld : IAsyncDisposable
{
    private readonly NpgsqlDataSource _app;

    private NotificationTestWorld(
        PostgresTenancyFixture fixture,
        string database,
        NpgsqlDataSource app,
        FakeTimeProvider clock,
        SpyEmailSender sender,
        CapturingLoggerProvider logs,
        MutableNotificationSettings settings,
        ServiceProvider provider)
    {
        Fixture = fixture;
        Database = database;
        _app = app;
        Clock = clock;
        Sender = sender;
        Logs = logs;
        Settings = settings;
        Provider = provider;
    }

    internal PostgresTenancyFixture Fixture { get; }

    internal string Database { get; }

    internal FakeTimeProvider Clock { get; }

    internal SpyEmailSender Sender { get; }

    internal CapturingLoggerProvider Logs { get; }

    internal MutableNotificationSettings Settings { get; }

    internal ServiceProvider Provider { get; }

    internal string AppConnectionString => Fixture.AppConnectionString(Database);

    internal const string TestPepper = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    internal static NotificationTestWorld Start(
        PostgresTenancyFixture fixture,
        string database,
        bool emailEnabled = true,
        FakeNotificationLinkSource? linkSource = null,
        string? pepper = TestPepper)
    {
        var app = NpgsqlDataSource.Create(fixture.AppConnectionString(database));
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
        var sender = new SpyEmailSender();
        var logs = new CapturingLoggerProvider();
        var settings = new MutableNotificationSettings { EmailEnabled = emailEnabled };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EVIDGATE:Notifications:EmailEnabled"] = emailEnabled ? "true" : "false",
                ["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>",
                ["EVIDGATE:Notifications:SuppressionPepper"] = pepper,
                ["EVIDGATE:Login:PublicBaseUrl"] = "https://app.evidgate.test",
            })
            .Build();
        var environment = HealingLlmTestConfiguration.Host(Environments.Development);

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(logs);
        });
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton(app);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IWorkerSchedDataSource>(new SweepRoleSource(fixture, database));
        services.AddEvidgateTenancy();
        services.AddEvidgateOutbox();
        if (linkSource is not null)
        {
            services.AddSingleton<INotificationLinkSource>(linkSource);
        }

        services.AddNotificationsModule(config, environment);
        services.RemoveAll<IEmailSender>();
        services.AddSingleton<IEmailSender>(sender);
        services.RemoveAll<INotificationDeliverySettings>();
        services.AddSingleton<INotificationDeliverySettings>(settings);

        var provider = services.BuildServiceProvider();
        return new NotificationTestWorld(fixture, database, app, clock, sender, logs, settings, provider);
    }

    internal async Task<Guid> SeedOrganizationAsync(string name = "Acme", string? slug = null)
    {
        var org = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(Database));
        await seed.ExecuteAsync(
            "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org),
            ("name", name),
            ("slug", slug ?? Unique.Slug("notif")));
        await seed.CommitAsync();
        return org;
    }

    internal async Task<Guid> SeedMembershipAsync(Guid org, string email = "invitee@example.test")
    {
        var id = Guid.CreateVersion7();
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(Database));
        await seed.ExecuteAsync(
            "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", id),
            ("org_id", org),
            ("email", email));
        await seed.CommitAsync();
        return id;
    }

    internal async Task SuppressAddressAsync(string address)
    {
        var suppressions = Provider.GetRequiredService<EmailSuppressions>();
        var eventId = "evt-" + Guid.NewGuid().ToString("N");
        var payloadHash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(eventId));
        var outcome = await suppressions.RecordAsync(address, "bounce", eventId, payloadHash, TestContext.Current.CancellationToken);
        if (outcome != "recorded")
        {
            throw new InvalidOperationException($"the suppression was not recorded: {outcome}");
        }
    }

    internal async Task SetPreferenceAsync(Guid org, bool enabled)
    {
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(Database));
        await seed.ExecuteAsync(
            """
            insert into public.notification_preference (org_id, category, enabled)
            values (@org_id, 'quota_warning', @enabled)
            on conflict (org_id, category) do update set enabled = excluded.enabled
            """,
            ("org_id", org),
            ("enabled", enabled));
        await seed.CommitAsync();
    }

    internal async Task EnqueueAsync(Guid org, NotificationRequest request, bool commit = true)
    {
        await using var services = Provider.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        var requester = services.ServiceProvider.GetRequiredService<INotificationRequester>();
        await using var scope = await factory.BeginAsync(org, null, false, TestContext.Current.CancellationToken);
        await requester.EnqueueAsync(request, TestContext.Current.CancellationToken);
        if (commit)
        {
            await scope.CommitAsync(TestContext.Current.CancellationToken);
        }
    }

    internal async Task<Guid> EnqueueAndGetIdAsync(Guid org, NotificationRequest request)
    {
        await using var services = Provider.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        var requester = services.ServiceProvider.GetRequiredService<INotificationRequester>();
        await using var scope = await factory.BeginAsync(org, null, false, TestContext.Current.CancellationToken);
        var id = await requester.EnqueueAsync(request, TestContext.Current.CancellationToken);
        await scope.CommitAsync(TestContext.Current.CancellationToken);
        return id;
    }

    internal async Task RunSendAsync(Guid org, Guid notificationId)
    {
        var invoker = Provider.GetServices<ITaskHandlerInvoker>()
            .Single(i => i.TaskType == NotificationSendHandler.TaskTypeName);
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["notification_id"] = notificationId });
        await invoker.InvokeWithoutScopeAsync(payload, org, TestContext.Current.CancellationToken);
    }

    internal async Task RunRetentionAsync(int limit = 1000)
    {
        var invoker = Provider.GetServices<ITaskHandlerInvoker>()
            .Single(i => i.TaskType == NotificationRetentionSweeps.TaskTypeName);
        await invoker.InvokeAsync(JsonSerializer.Serialize(new { limit }), null, TestContext.Current.CancellationToken);
    }

    internal async Task<NotificationSnapshot?> ReadAsync(Guid id)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select state, attempts, last_error_code, provider_message_id, sent_at, recipient_email, params::text,
                   locale, expires_at
              from public.notification
             where id = @id
            """;
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        if (!await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            return null;
        }

        return new NotificationSnapshot(
            reader.GetString(0),
            reader.GetInt64(1),
            await reader.IsDBNullAsync(2, TestContext.Current.CancellationToken) ? null : reader.GetString(2),
            await reader.IsDBNullAsync(3, TestContext.Current.CancellationToken) ? null : reader.GetString(3),
            await reader.IsDBNullAsync(4, TestContext.Current.CancellationToken)
                ? null
                : await reader.GetFieldValueAsync<DateTimeOffset>(4, TestContext.Current.CancellationToken),
            await reader.IsDBNullAsync(5, TestContext.Current.CancellationToken) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            await reader.GetFieldValueAsync<DateTimeOffset>(8, TestContext.Current.CancellationToken));
    }

    internal async Task SeedNotificationAsync(
        Guid org,
        Guid id,
        string state,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        string? recipientEmail = "probe@example.test",
        string template = NotificationTemplates.SupportGrant,
        string parameters = """{"organization_name":"Acme","expires_at":"2026-12-24T12:00:00Z"}""")
    {
        var expiresAt = createdAt.AddHours(24);
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(Database));
        await seed.ExecuteAsync(
            """
            insert into public.notification
              (id, org_id, notification_key, template, locale, recipient_email, params, state, attempts,
               provider_message_id, last_error_code, expires_at, created_at, sent_at, updated_at)
            values
              (@id, @org_id, @key, @template, 'en', @recipient_email, cast(@params as jsonb), @state, 0,
               null, null, @expires_at, @created_at, @sent_at, @updated_at)
            """,
            ("id", id),
            ("org_id", org),
            ("key", "seed:" + id.ToString("D", CultureInfo.InvariantCulture)),
            ("template", template),
            ("recipient_email", recipientEmail!),
            ("params", parameters),
            ("state", state),
            ("expires_at", expiresAt),
            ("created_at", createdAt),
            ("sent_at", state == "sent" ? (object)updatedAt : DBNull.Value),
            ("updated_at", updatedAt));
        await seed.CommitAsync();
    }

    internal async Task SeedSealedInviteAsync(Guid org, Guid membershipId, string sealedToken, DateTimeOffset createdAt)
    {
        await using var seed = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(Database));
        await seed.ExecuteAsync(
            """
            insert into public.invite_mail_secret (org_id, membership_id, invite_version, sealed_token, created_at)
            values (@org_id, @membership_id, 1, @sealed_token, @created_at)
            """,
            ("org_id", org),
            ("membership_id", membershipId),
            ("sealed_token", sealedToken),
            ("created_at", createdAt));
        await seed.CommitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        await _app.DisposeAsync();
    }
}

internal sealed record NotificationSnapshot(
    string State,
    long Attempts,
    string? LastErrorCode,
    string? ProviderMessageId,
    DateTimeOffset? SentAt,
    string? RecipientEmail,
    string ParamsJson,
    string Locale,
    DateTimeOffset ExpiresAt);

internal sealed class MutableNotificationSettings : INotificationDeliverySettings
{
    public bool EmailEnabled { get; set; }
}

internal sealed class SpyEmailSender : IEmailSender
{
    private readonly List<CapturedSend> _sends = [];

    internal Func<EmailMessage, string, CancellationToken, Task<EmailSendResult>>? Callback { get; set; }

    internal EmailSendResult Next { get; set; } = new(EmailSendOutcome.Sent, ProviderMessageId: "msg_probe");

    internal IReadOnlyList<CapturedSend> Sends
    {
        get
        {
            lock (_sends)
            {
                return _sends.ToArray();
            }
        }
    }

    public async Task<EmailSendResult> SendAsync(
        EmailMessage message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        lock (_sends)
        {
            _sends.Add(new CapturedSend(message, idempotencyKey));
        }

        return Callback is { } callback
            ? await callback(message, idempotencyKey, cancellationToken)
            : Next;
    }
}

internal sealed record CapturedSend(EmailMessage Message, string IdempotencyKey)
{
    public override string ToString() => nameof(CapturedSend);
}

internal sealed class FakeNotificationLinkSource : INotificationLinkSource
{
    private readonly List<IReadOnlyDictionary<string, string>> _released = [];
    private int _resolveCalls;
    private int _releaseCalls;

    public string Template { get; set; } = NotificationTemplates.Invite;

    internal NotificationLink Next { get; set; } =
        NotificationLink.Ready(new Uri("https://app.evidgate.test/invite#invite_token=evgi_TESTTOKEN123_"));

    internal int ResolveCalls => Volatile.Read(ref _resolveCalls);

    internal int ReleaseCalls => Volatile.Read(ref _releaseCalls);

    internal IReadOnlyList<IReadOnlyDictionary<string, string>> Released
    {
        get
        {
            lock (_released)
            {
                return _released.ToArray();
            }
        }
    }

    public Task<NotificationLink> ResolveAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _resolveCalls);
        return Task.FromResult(Next);
    }

    public Task ReleaseAsync(
        Guid orgId,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _releaseCalls);
        lock (_released)
        {
            _released.Add(new Dictionary<string, string>(parameters, StringComparer.Ordinal));
        }

        return Task.CompletedTask;
    }
}
