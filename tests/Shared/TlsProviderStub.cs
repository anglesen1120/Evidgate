using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Evidgate.Modules.Healing.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Evidgate.Testing;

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

    /// <summary>
    /// The same trust for a base address with a public-looking name: every connection goes to the stub, so a host in
    /// Production can name a provider no machine resolves.
    /// </summary>
    internal SocketsHttpHandler RedirectingHandler()
    {
        var handler = TrustingHandler();
        handler.ConnectCallback = async (_, cancellationToken) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(IPAddress.Loopback, Address.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        };
        return handler;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _certificate.Dispose();
    }
}
