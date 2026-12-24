using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Notifications.Email;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One request the provider would have received; kept in memory for assertions about calls.</summary>
internal sealed record DiagnosticProviderRequest(string Method, string Path, string? IdempotencyKey, string Body);

/// <summary>
/// The HTTP handler of the pinned provider host. It answers the domain probe as a verified sender and each mail
/// send as the test chooses, and records every call so a test can prove a send was never attempted.
/// </summary>
internal sealed class DiagnosticProvider : HttpMessageHandler
{
    private readonly ConcurrentQueue<DiagnosticProviderRequest> _requests = new();

    internal IReadOnlyList<DiagnosticProviderRequest> Requests => [.. _requests];

    internal int EmailCalls => _requests.Count(request => request.Method == "POST");

    internal int DomainCalls => _requests.Count(request => request.Method == "GET");

    /// <summary>What a POST answers; the default accepts the message.</summary>
    internal Func<string, HttpResponseMessage> EmailResponse { get; set; } =
        _ => Json(HttpStatusCode.OK, "{\"id\":\"re-provider-id\"}");

    internal DomainProbeState DomainState { get; set; } = DomainProbeState.Verified;

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal void Reset()
    {
        while (_requests.TryDequeue(out _))
        {
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
        _requests.Enqueue(new DiagnosticProviderRequest(
            request.Method.Method, request.RequestUri!.AbsoluteUri, key, body));

        if (request.Method == HttpMethod.Get)
        {
            return DomainState == DomainProbeState.Verified
                ? Json(HttpStatusCode.OK, "{\"data\":[{\"name\":\"evidgate.test\",\"status\":\"verified\"}],\"has_more\":false}")
                : Json(HttpStatusCode.OK, "{\"data\":[{\"name\":\"evidgate.test\",\"status\":\"pending\"}],\"has_more\":false}");
        }

        return EmailResponse(body);
    }
}

internal enum DomainProbeState
{
    Verified,
    Pending,
}

/// <summary>
/// A private database, the real Api host with mail switched on and the provider host behind a local handler, and one
/// signed-in operator with the <c>mail.provider</c> group published to a key containing <see cref="Marker"/>.
/// </summary>
internal sealed class MailDiagnosticWorld : IAsyncDisposable
{
    private const string Sender = "Evidgate <no-reply@evidgate.test>";

    private MailDiagnosticWorld(
        SettingsWorld world,
        OperatorHttpTestHost host,
        DiagnosticProvider provider,
        CapturingLoggerProvider logs,
        SettingsActor actor)
    {
        World = world;
        Host = host;
        Provider = provider;
        Logs = logs;
        Operator = actor;
    }

    internal SettingsWorld World { get; }

    internal OperatorHttpTestHost Host { get; }

    internal DiagnosticProvider Provider { get; }

    internal CapturingLoggerProvider Logs { get; }

    internal SettingsActor Operator { get; }

    internal string Marker { get; private set; } = string.Empty;

    internal string Recipient { get; private set; } = string.Empty;

    internal string Key { get; private set; } = string.Empty;

    internal Guid Revision { get; private set; }

    internal DatabaseFixture Database => World.Database;

    internal static async Task<MailDiagnosticWorld> CreateAsync(
        DatabaseFixture fixture, bool emailEnabled = true, bool recipientConfigured = true, bool tenantSurface = false)
    {
        var world = await SettingsWorld.CreateAsync(fixture);
        var marker = "mk" + Guid.CreateVersion7().ToString("N");
        var recipient = marker + "@diagnostic.evidgate.test";
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Notifications:EmailEnabled"] = emailEnabled ? "true" : "false",
            ["EVIDGATE:Notifications:From"] = Sender,
            ["EVIDGATE:Notifications:AllowedSenderDomains"] = "evidgate.test",
            ["EVIDGATE:Notifications:DiagnosticRecipient"] = recipientConfigured ? recipient : null,
            ["EVIDGATE:Notifications:SuppressionPepper"] = Convert.ToBase64String(new byte[32]),
        };
        var provider = new DiagnosticProvider();
        var logs = new CapturingLoggerProvider();
        var host = world.NewHost(new SettingsHostConfig
        {
            Extra = configuration,
            TenantSurface = tenantSurface,
            Logs = logs,
            PollInterval = TimeSpan.FromMilliseconds(100),
            Services = services =>
            {
                services.AddHttpClient("ResendDomainProbe").ConfigurePrimaryHttpMessageHandler(() => provider);
                services.AddHttpClient<ResendEmailSender>().ConfigurePrimaryHttpMessageHandler(() => provider);
            },
        });
        var actor = await world.SignInOperatorAsync(host);
        var created = new MailDiagnosticWorld(world, host, provider, logs, actor)
        {
            Marker = marker,
            Recipient = recipient,
            Key = "re_" + marker + "_key",
        };
        created.Revision = await created.PublishMailAsync(created.Key);
        return created;
    }

    /// <summary>Publishes a new mail provider revision and returns its id.</summary>
    internal async Task<Guid> PublishMailAsync(string apiKey)
    {
        var view = await SettingsApi.ViewAsync(Operator, "mail.provider");
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        var fields = $$"""{"provider":"resend","sender":{{JsonSerializer.Serialize(Sender)}}}""";
        var answer = await SettingsApi.PublishAsync(
            Operator,
            view.ETag,
            SettingsApi.PublishJson(fields, new Dictionary<string, string>(StringComparer.Ordinal) { ["api_key"] = apiKey }),
            "mail.provider");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        Revision = answer.RevisionId;
        return Revision;
    }

    internal Task<SettingsAnswer> RequestAsync(Guid? expectedRevision = null) =>
        SettingsApi.SendOperatorAsync(
            Operator,
            HttpMethod.Post,
            "/internal/operator/mail/diagnostics",
            ifMatch: $"\"{(expectedRevision ?? Revision):D}\"");

    /// <summary>The raw response of one command, for headers the parsed answer does not keep.</summary>
    internal async Task<HttpResponseMessage> RawRequestAsync(Guid? expectedRevision = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/mail/diagnostics");
        request.Headers.TryAddWithoutValidation("Cookie", Operator.Signed.CookieHeader);
        request.Headers.TryAddWithoutValidation("Origin", OperatorHttpTestHost.Origin);
        request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", Operator.Signed.XsrfToken);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{(expectedRevision ?? Revision):D}\"");
        return await Operator.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    internal Task<SettingsAnswer> GetAsync(Guid id) =>
        SettingsApi.SendOperatorAsync(Operator, HttpMethod.Get, $"/internal/operator/mail/diagnostics/{id:D}");

    internal static Guid AcceptedId(SettingsAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.Body);
        return answer.Json.GetProperty("id").GetGuid();
    }

    /// <summary>Runs the registered worker handler once, as the consumer would after a claim.</summary>
    internal async Task DispatchAsync(Guid diagnosticId)
    {
        var handler = Host.Services.GetRequiredService<MailDiagnosticTaskHandler>();
        await handler.HandleAsync(new MailDiagnosticPayload(diagnosticId), null, TestContext.Current.CancellationToken);
    }

    internal Task<long> DiagnosticCountAsync() =>
        SettingsDb.ScalarAsync<long>(Database, "select count(*) from public.mail_diagnostic");

    internal Task<long> TaskCountAsync() =>
        SettingsDb.ScalarAsync<long>(
            Database, "select count(*) from public.task where task_type = 'mail.diagnostic.send'");

    internal async Task<string?> JsonAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(Database);
        return await SettingsDb.ScalarAsync<string?>(connection, sql, parameters);
    }

    internal Task<DateTimeOffset> SessionCreatedAtAsync() =>
        SettingsDb.ScalarAsync<DateTimeOffset>(
            Database,
            """
            select s.created_at
              from public.platform_operator_session s
              join public.platform_operator o on o.id = s.operator_id
             where o.subject = @subject and s.revoked_at is null
             order by s.created_at desc
             limit 1
            """,
            ("subject", Operator.Subject));

    internal Task<byte[]> SessionHashAsync() =>
        SettingsDb.ScalarAsync<byte[]>(
            Database,
            """
            select s.token_hash
              from public.platform_operator_session s
              join public.platform_operator o on o.id = s.operator_id
             where o.subject = @subject and s.revoked_at is null
             order by s.created_at desc
             limit 1
            """,
            ("subject", Operator.Subject));

    internal NpgsqlConnection OperatorAuthConnection() =>
        new(Database.OperatorAuthConnectionString);

    public async ValueTask DisposeAsync() => await World.DisposeAsync();
}
