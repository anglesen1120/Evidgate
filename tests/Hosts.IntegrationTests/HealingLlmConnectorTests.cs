using System.Net;
using System.Net.Sockets;
using System.Text;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The provider connection judges the address it really uses: a public-looking host that resolves to a non-public
/// address is refused before any byte is sent, a mixed answer refuses the whole connection, a redirect is not followed,
/// and Development still reaches a local stub.
/// </summary>
public sealed class HealingLlmConnectorTests
{
    private const string PublicHost = "api.provider.example";

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("::ffff:10.0.0.1")]
    public async Task A_Host_Resolving_Into_The_Platform_Network_Is_Refused_Before_A_Connection(string address)
    {
        var blocked = IPAddress.Parse(address);
        var handler = HealingLlmConnector.CreateHandler(true, (_, _) => new ValueTask<IPAddress[]>([blocked]));
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://{PublicHost}/v1/") };
        var provider = new HttpHealingLlmProvider(client, Options.Create(new HealingLlmOptions()));

        var refused = await Should.ThrowAsync<HealingLlmNotSentException>(
            () => provider.InvokeAsync(Request(), TestContext.Current.CancellationToken));

        refused.Message.ShouldNotContain(address);
        refused.Message.ShouldNotContain(PublicHost);
        refused.Message.ShouldNotContain("http");
    }

    [Fact]
    public async Task A_Mixed_Public_And_Private_Answer_Refuses_The_Whole_Connection()
    {
        var handler = HealingLlmConnector.CreateHandler(
            true,
            (_, _) => new ValueTask<IPAddress[]>([IPAddress.Parse("8.8.8.8"), IPAddress.Parse("127.0.0.1")]));
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://{PublicHost}/v1/") };
        var provider = new HttpHealingLlmProvider(client, Options.Create(new HealingLlmOptions()));

        await Should.ThrowAsync<HealingLlmNotSentException>(
            () => provider.InvokeAsync(Request(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_Local_Listener_Reached_Through_The_Injected_Resolver_Accepts_Nothing_When_Refused()
    {
        await using var provider = await LocalProvider.StartAsync("""{"content":"{}","tokens":1,"cost":0.01}""");
        // The name is public-looking; only the resolved address is loopback. Judging the name would let it connect.
        var handler = HealingLlmConnector.CreateHandler(
            true,
            (_, _) => new ValueTask<IPAddress[]>([IPAddress.Loopback]));
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://{PublicHost}:{provider.Port}/v1/") };
        var adapter = new HttpHealingLlmProvider(client, Options.Create(new HealingLlmOptions()));

        await Should.ThrowAsync<HealingLlmNotSentException>(
            () => adapter.InvokeAsync(Request(), TestContext.Current.CancellationToken));

        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        provider.Accepted.ShouldBe(0);
    }

    [Fact]
    public async Task Development_Reaches_A_Local_Stub()
    {
        await using var provider = await LocalProvider.StartAsync("""{"content":"{}","tokens":1,"cost":0.01}""");
        var handler = HealingLlmConnector.CreateHandler(false, HealingLlmConnector.SystemResolver);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{provider.Port}/v1/"),
        };
        var adapter = new HttpHealingLlmProvider(client, Options.Create(new HealingLlmOptions()));

        var result = await adapter.InvokeAsync(Request(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealingLlmStatuses.Ok);
        provider.Accepted.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_Redirect_From_The_Provider_Is_Not_Followed()
    {
        await using var target = await LocalProvider.StartAsync("""{"content":"{}","tokens":1,"cost":0.01}""");
        await using var redirect = await LocalProvider.StartAsync(
            string.Empty,
            $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{target.Port}/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var handler = HealingLlmConnector.CreateHandler(false, HealingLlmConnector.SystemResolver);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{redirect.Port}/v1/"),
        };
        var adapter = new HttpHealingLlmProvider(client, Options.Create(new HealingLlmOptions()));

        var result = await adapter.InvokeAsync(Request(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealingLlmStatuses.Error);
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        target.Accepted.ShouldBe(0);
    }

    private static HealingLlmRequest Request() =>
        new(
            Guid.NewGuid(),
            HealingLlmPurposes.AuthoringGeneration,
            null,
            null,
            "m",
            "v1",
            "{}",
            null);

    private sealed class LocalProvider : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stopping = new();
        private readonly Task _loop;
        private int _accepted;

        private LocalProvider(TcpListener listener, string body, string? rawResponse)
        {
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _loop = Task.Run(() => ServeAsync(body, rawResponse));
        }

        internal int Port { get; }

        internal int Accepted => Volatile.Read(ref _accepted);

        internal static Task<LocalProvider> StartAsync(string body, string? rawResponse = null)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return Task.FromResult(new LocalProvider(listener, body, rawResponse));
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();
            _listener.Stop();
            try
            {
                // The listener loop runs on its own until the listener is stopped; awaiting it here only joins it.
#pragma warning disable VSTHRD003
                await _loop;
#pragma warning restore VSTHRD003
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            _stopping.Dispose();
        }

        private async Task ServeAsync(string body, string? rawResponse)
        {
            while (!_stopping.IsCancellationRequested)
            {
                TcpClient connection;
                try
                {
                    connection = await _listener.AcceptTcpClientAsync(_stopping.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }

                Interlocked.Increment(ref _accepted);
                using (connection)
                {
                    await using var stream = connection.GetStream();
                    var buffer = new byte[8192];
                    _ = await stream.ReadAsync(buffer, _stopping.Token);
                    var payload = Encoding.UTF8.GetBytes(body);
                    var response = rawResponse ?? $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n{body}";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(response), _stopping.Token);
                    await stream.FlushAsync(_stopping.Token);
                }
            }
        }
    }
}
