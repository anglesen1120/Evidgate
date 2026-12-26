using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hosts.IntegrationTests;

/// <summary>The priced models and canned stream events the adapter's tests share.</summary>
internal static class AnthropicTestSupport
{
    internal const string ApiVersion = "2023-06-01";

    /// <summary>Two models: one that takes an output format and an effort, one that takes neither.</summary>
    internal const string Catalog =
        """
        [{"model":"m","inputUsdPerMTok":2,"outputUsdPerMTok":10,"cacheReadUsdPerMTok":0.5,"cacheWriteUsdPerMTok":3,
          "maxOutputTokens":1000,"structuredOutput":true,"effort":"low","priceDate":"2026-01-02",
          "priceSource":"https://prices.example/"},
         {"model":"plain","inputUsdPerMTok":2,"outputUsdPerMTok":10,"cacheReadUsdPerMTok":0.5,"cacheWriteUsdPerMTok":3,
          "maxOutputTokens":1000,"structuredOutput":false,"priceDate":"2026-01-02","priceSource":"https://prices.example/"}]
        """;

    internal static HealingLlmRequest Request(string model = "m", string? schema = null, string? system = null) =>
        new(Guid.CreateVersion7(), HealingLlmPurposes.AuthoringGeneration, null, null, model, "v1", "Design the checklist.", schema)
        {
            SystemPrompt = system,
        };

    /// <summary>The adapter alone over a given client, for tests that judge one handler or the body read.</summary>
    internal static AnthropicMessagesProvider Adapter(HttpClient client, HealingLlmOptions? options = null)
    {
        var provider = Options.Create(new HealingProviderOptions { Kind = HealingProviderKind.Anthropic });
        var catalog = new AiModelCatalog(
            Options.Create(new AiModelCatalogOptions { Catalog = Catalog, CatalogVersion = "t1" }), provider);

        return new AnthropicMessagesProvider(
            client, catalog, Options.Create(options ?? new HealingLlmOptions()), TimeProvider.System, provider);
    }

    internal static string Event(string json) => $"data: {json}\n\n";

    /// <summary>A whole answer: start usage, one text delta, the stop reason with final usage, and the closing event.</summary>
    /// <param name="stopReason">The reason as JSON text, or null for a JSON null.</param>
    /// <param name="text">The answer text.</param>
    internal static string Stream(string? stopReason = "end_turn", string text = "{}") =>
        Event("""{"type":"message_start","message":{"usage":{"input_tokens":0,"cache_read_input_tokens":4,"output_tokens":1}}}""")
        + Event("""{"type":"ping"}""")
        + Event("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""")
        + Event("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"not the answer"}}""")
        + Event(
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"""
            + System.Text.Json.JsonSerializer.Serialize(text) + "}}")
        + Event(
            """{"type":"message_delta","delta":{"stop_reason":""" + (stopReason is null ? "null" : $"\"{stopReason}\"")
            + """},"usage":{"input_tokens":100,"output_tokens":20,"cache_creation_input_tokens":6},"cost":"1"}""")
        + Event("""{"type":"message_stop"}""");

    internal static string Error(string type, string message = "synthetic", string? code = null) =>
        """{"type":"error","error":{"type":""" + $"\"{type}\",\"message\":\"{message}\""
        + (code is null ? string.Empty : ",\"details\":{\"error_code\":\"" + code + "\"}") + "}}";
}

/// <summary>A provider on a real TLS socket: it records what arrived and answers as each test scripts it.</summary>
internal sealed class TlsProviderStub : IAsyncDisposable
{
    private readonly List<Received> _received = [];
    private readonly X509Certificate2 _certificate;
    private WebApplication _app = null!;

    private TlsProviderStub(X509Certificate2 certificate) => _certificate = certificate;

    /// <summary>One request as it arrived.</summary>
    internal sealed record Received(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body);

    internal Uri Address { get; private set; } = null!;

    internal IReadOnlyList<Received> Requests
    {
        get
        {
            lock (_received)
            {
                return [.. _received];
            }
        }
    }

    internal static async Task<TlsProviderStub> StartAsync(Func<HttpContext, int, Task> answer)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var stub = new TlsProviderStub(X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(stub._certificate)));
        stub._app = builder.Build();
        stub._app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var received = new Received(
                context.Request.Method,
                context.Request.Path.Value!,
                context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                await reader.ReadToEndAsync(context.RequestAborted));
            int call;
            lock (stub._received)
            {
                stub._received.Add(received);
                call = stub._received.Count;
            }

            await answer(context, call);
        });
        await stub._app.StartAsync();
        stub.Address = new Uri(stub._app.Urls.First());
        return stub;
    }

    internal static async Task SseAsync(HttpContext context, string events)
    {
        context.Response.ContentType = "text/event-stream";
        await context.Response.WriteAsync(events, context.RequestAborted);
    }

    internal static async Task JsonAsync(HttpContext context, int status, string body, string? retryAfter = null)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        if (retryAfter is not null)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        await context.Response.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>The module's real client chain, trusting only this stub's certificate.</summary>
    internal SocketsHttpHandler TrustingHandler()
    {
        var handler = HealingLlmConnector.CreateHandler(pinPublicAddresses: false, HealingLlmConnector.SystemResolver);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            errors == SslPolicyErrors.None || certificate?.GetCertHashString() == _certificate.GetCertHashString();
        return handler;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _certificate.Dispose();
    }
}

/// <summary>The healing module composed as a host composes it, pointed at a stub.</summary>
internal static class AnthropicComposition
{
    internal static ServiceProvider Compose(
        TlsProviderStub stub,
        string key,
        string basePath = "",
        string? keyHeader = null,
        string? sessionHeader = null,
        ILoggerProvider? capture = null,
        HttpMessageHandler? transport = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Healing:Llm:Provider"] = "anthropic",
            ["EVIDGATE:Healing:Llm:BaseAddress"] = new Uri(stub.Address, basePath).ToString(),
            ["EVIDGATE:Healing:Llm:ApiKeySecret"] = SecretNames.HealingLlmApiKey,
            ["EVIDGATE:Healing:Llm:GlobalDailyCapMicro"] = "1000000",
            ["EVIDGATE:Healing:Llm:KeyHeader"] = keyHeader,
            ["EVIDGATE:Healing:Llm:SessionHeader"] = sessionHeader,
            ["EVIDGATE:Authoring:Generation:Routing:Catalog"] = AnthropicTestSupport.Catalog,
            ["EVIDGATE:Authoring:Generation:Routing:CatalogVersion"] = "t1",
        };
        var environment = new Env();
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            if (capture is not null)
            {
                logging.AddProvider(capture);
            }
        });
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton<ISecretProvider>(new Secrets(key));
        services.AddHealingModule(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), environment);
        services.AddHttpClient<AnthropicMessagesProvider>()
            .ConfigurePrimaryHttpMessageHandler(() => transport ?? stub.TrustingHandler());
        services.AddHttpClient(HealingLlmHttpClients.KeyCheck)
            .ConfigurePrimaryHttpMessageHandler(() => transport ?? stub.TrustingHandler());

        return services.BuildServiceProvider();
    }

    private sealed class Secrets(string value) : ISecretProvider
    {
        public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(value);
    }

    // Development, so the loopback stub is an allowed base address; TLS is still what carries the request.
    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "Evidgate.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
