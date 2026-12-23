using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications.Email;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The mail provider group and the HTTP helpers its operator suites publish and view it with.</summary>
internal static class MailSettings
{
    internal const string Group = MailProviderSettings.Group;
    internal const string Provider = MailProviderSettings.ProviderField;
    internal const string Sender = MailProviderSettings.SenderField;
    internal const string ApiKey = MailProviderSettings.ApiKeySlot;
    internal const string BaselineSender = "Evidgate <no-reply@evidgate.test>";
    internal const string RotatedSender = "Evidgate <no-reply@mail.evidgate.test>";
    internal const string AllowedDomains = "evidgate.test, mail.evidgate.test";
    internal const string Pepper = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    internal const string DeploymentKey = "re_test_deployment_key";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static string Path => "/internal/operator/settings/" + Group;

    internal static string Marker(string label) =>
        "evidgate-synthetic-mail-key-" + label + "-" + Guid.CreateVersion7().ToString("N");

    internal static Dictionary<string, string?> Config(
        bool emailEnabled = true, string? allowedDomains = AllowedDomains, Dictionary<string, string?>? extra = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Notifications:EmailEnabled"] = emailEnabled ? "true" : "false",
            ["EVIDGATE:Notifications:From"] = BaselineSender,
            ["EVIDGATE:Notifications:SuppressionPepper"] = Pepper,
            ["EVIDGATE:Notifications:AllowedSenderDomains"] = allowedDomains,
            [SecretNames.ToConfigurationKey(SecretNames.ResendApiKey)] = DeploymentKey,
        };
        if (extra is not null)
        {
            foreach (var item in extra)
            {
                values[item.Key] = item.Value;
            }
        }

        return values;
    }

    internal static SettingsHostConfig HostConfig(
        MailProviderStubHandler handler,
        CapturingLoggerProvider? logs = null,
        bool emailEnabled = true,
        string? allowedDomains = AllowedDomains,
        Dictionary<string, string?>? extra = null,
        Action<IServiceCollection>? services = null) =>
        new()
        {
            Extra = Config(emailEnabled, allowedDomains, extra),
            Logs = logs,
            Services = collection =>
            {
                collection.AddHttpClient(ResendDomainProbe.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                collection.AddHttpClient(nameof(ResendEmailSender))
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                services?.Invoke(collection);
            },
        };

    internal static string PublishJson(
        string sender = BaselineSender, string provider = "resend", string? key = null)
    {
        var secrets = key is null
            ? string.Empty
            : ",\"secrets\":{\"" + ApiKey + "\":" + JsonSerializer.Serialize(key) + "}";
        return "{\"fields\":{\"" + Provider + "\":" + JsonSerializer.Serialize(provider)
            + ",\"" + Sender + "\":" + JsonSerializer.Serialize(sender) + "}" + secrets + "}";
    }

    internal static Task<SettingsAnswer> ViewAsync(SettingsActor actor) =>
        SettingsApi.SendOperatorAsync(actor, HttpMethod.Get, Path);

    internal static Task<SettingsAnswer> PublishAsync(SettingsActor actor, string? ifMatch, string json) =>
        SettingsApi.SendOperatorAsync(actor, HttpMethod.Put, Path, json, ifMatch);

    internal static Task<SettingsAnswer> HistoryAsync(SettingsActor actor, int limit = 50) =>
        SettingsApi.SendOperatorAsync(actor, HttpMethod.Get, Path + "/history?limit=" + limit);

    internal static async Task<SettingsAnswer> PublishValidAsync(SettingsActor actor, string key, string? sender = null)
    {
        var view = await ViewAsync(actor);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        var published = await PublishAsync(actor, view.ETag, PublishJson(sender ?? BaselineSender, key: key));
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        return published;
    }
}

/// <summary>A secret store whose key ring refuses every seal, so a publish cannot stage its secret.</summary>
internal sealed class MailSettingsThrowingProtector : IPlatformSecretProtector
{
    public byte[] Protect(string group, string slot, Guid versionId, string secret) =>
        throw new InvalidOperationException("synthetic secret store failure");

    public string Unprotect(string group, string slot, Guid versionId, byte[] ciphertext) =>
        throw new CryptographicException("synthetic secret store failure");
}

/// <summary>A secret store that seals secrets but cannot open them again, so a published secret cannot be used.</summary>
internal sealed class MailSettingsUnreadableProtector : IPlatformSecretProtector
{
    public byte[] Protect(string group, string slot, Guid versionId, string secret) =>
        Encoding.UTF8.GetBytes(secret);

    public string Unprotect(string group, string slot, Guid versionId, byte[] ciphertext) =>
        throw new CryptographicException("synthetic unreadable secret");
}

/// <summary>One request the stub provider received, with its bearer key and the sender the JSON body carried.</summary>
internal sealed record MailProviderCall(string Method, string Path, string? ApiKey, string? From, string? IdempotencyKey)
{
    internal bool IsDomainList => Method == "GET" && Path.StartsWith("/domains", StringComparison.Ordinal);
}

/// <summary>
/// The provider stand-in for the mail settings suites: records every request, answers the pinned domain list and
/// mail send, and lets one test replace either answer. It never records a body in the call.
/// </summary>
internal sealed class MailProviderStubHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<MailProviderCall> _calls = new();

    internal Func<MailProviderCall, CancellationToken, Task<HttpResponseMessage>>? Responder { get; set; }

    internal IReadOnlyList<MailProviderCall> Calls => [.. _calls];

    internal IReadOnlyList<MailProviderCall> DomainCalls => [.. _calls.Where(call => call.IsDomainList)];

    internal IReadOnlyList<MailProviderCall> SendCalls => [.. _calls.Where(call => call.Method == "POST")];

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    internal static HttpResponseMessage Domains(params (string Domain, string Status)[] entries) =>
        Domains(entries, hasMore: false);

    internal static HttpResponseMessage Domains(IReadOnlyList<(string Domain, string Status)> entries, bool hasMore)
    {
        var items = entries.Select(entry =>
            "{\"name\":" + JsonSerializer.Serialize(entry.Domain) + ",\"status\":" + JsonSerializer.Serialize(entry.Status) + "}");
        return Json(
            HttpStatusCode.OK,
            "{\"data\":[" + string.Join(',', items) + "],\"has_more\":" + (hasMore ? "true" : "false") + "}");
    }

    internal static HttpResponseMessage VerifiedBoth() =>
        Domains(("evidgate.test", "verified"), ("mail.evidgate.test", "verified"));

    internal static HttpResponseMessage Accepted() => Json(HttpStatusCode.OK, "{\"id\":\"email-1\"}");

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? from = null;
        if (request.Content is not null && request.Method == HttpMethod.Post)
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            from = document.RootElement.TryGetProperty("from", out var property) ? property.GetString() : null;
        }

        var call = new MailProviderCall(
            request.Method.Method,
            request.RequestUri?.PathAndQuery ?? string.Empty,
            request.Headers.Authorization?.Parameter,
            from,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.FirstOrDefault() : null);
        _calls.Enqueue(call);

        if (Responder is { } responder)
        {
            return await responder(call, cancellationToken);
        }

        return call.IsDomainList ? VerifiedBoth() : Accepted();
    }
}
