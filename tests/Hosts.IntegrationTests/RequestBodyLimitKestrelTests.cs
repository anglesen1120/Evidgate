using System.Globalization;
using Evidgate.Api.Middleware;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// N9 on a real Kestrel socket: the middleware pushes the route's limit into the server, so a chunked body is
/// stopped while it is read and a declared Content-Length of exactly the limit is accepted. The probe host runs the
/// production middleware; the full Api has no anonymous route that reads a body under the default limit.
/// </summary>
public sealed class RequestBodyLimitKestrelTests
{
    private const long RouteLimit = 1000;

    [Fact]
    public async Task Chunked_Body_Over_The_Route_Limit_Is_Refused_413()
    {
        await using var host = await StartAsync();

        var response = await SendAsync(host.Port, "/limited", new byte[RouteLimit + 1], chunked: true);

        Assert.StartsWith("HTTP/1.1 413", response, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Chunked_Body_Under_The_Route_Limit_Is_Accepted_In_Full()
    {
        await using var host = await StartAsync();

        var response = await SendAsync(host.Port, "/limited", new byte[RouteLimit / 2], chunked: true);

        Assert.StartsWith("HTTP/1.1 200", response, StringComparison.Ordinal);
        AssertBodyLength(response, RouteLimit / 2);
    }

    [Fact]
    public async Task Declared_Body_Of_Exactly_The_Route_Limit_Is_Accepted_And_One_More_Is_Refused()
    {
        await using var host = await StartAsync();

        var exact = await SendAsync(host.Port, "/limited", new byte[RouteLimit], chunked: false);
        var over = await SendHeadersOnlyAsync(host.Port, "/limited", RouteLimit + 1);

        Assert.StartsWith("HTTP/1.1 200", exact, StringComparison.Ordinal);
        AssertBodyLength(exact, RouteLimit);
        Assert.StartsWith("HTTP/1.1 413", over, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_Limit_Accepts_A_Full_Body_And_Refuses_One_Byte_More()
    {
        await using var host = await StartAsync();
        var limit = RequestBodyLimitMiddleware.DefaultBodyBytes;

        var exact = await SendAsync(host.Port, "/default", new byte[limit], chunked: false);
        var over = await SendHeadersOnlyAsync(host.Port, "/default", limit + 1);

        Assert.StartsWith("HTTP/1.1 200", exact, StringComparison.Ordinal);
        AssertBodyLength(exact, limit);
        Assert.StartsWith("HTTP/1.1 413", over, StringComparison.Ordinal);
    }

    // The probe answers chunked: the byte count is the only chunk, then the terminator.
    private static void AssertBodyLength(string response, long length) =>
        Assert.Contains(
            string.Create(CultureInfo.InvariantCulture, $"\r\n{length}\r\n0\r\n"),
            response,
            StringComparison.Ordinal);

    private static async Task<ProbeHost> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.Limits.MaxRequestBodySize = RequestBodyLimitMiddleware.DefaultBodyBytes);
        builder.Services.TryAddEvidgateContractValidation();

        var app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<RequestBodyLimitMiddleware>();
        app.MapPost("/limited", DrainAsync).WithBodyLimit(RouteLimit);
        app.MapPost("/default", DrainAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);

        // Port 0 lets the OS pick at bind time; the bound address is read back, so no free-port probe can race.
        var bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new ProbeHost(app, new Uri(bound).Port);
    }

    private static async Task DrainAsync(HttpContext context)
    {
        long total = 0;
        var buffer = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
        {
            total += read;
        }

        await context.Response.WriteAsync(total.ToString(CultureInfo.InvariantCulture), context.RequestAborted);
    }

    private static Task<string> SendAsync(int port, string route, byte[] body, bool chunked) =>
        RawHttp.SendAsync(port, route, body, chunked);

    private static Task<string> SendHeadersOnlyAsync(int port, string route, long contentLength) =>
        RawHttp.SendHeadersOnlyAsync(port, route, contentLength);

    private sealed class ProbeHost(WebApplication app, int port) : IAsyncDisposable
    {
        public int Port { get; } = port;

        public async ValueTask DisposeAsync() => await app.DisposeAsync();
    }
}
