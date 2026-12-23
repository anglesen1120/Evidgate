using System.Globalization;
using System.Text;
using Evidgate.Api.Middleware;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// AC2 on real Kestrel sockets: the server's own limits (header size and count, header timeout, minimum body data
/// rate) answer 431 or cut the client while another client on the same host is served, and a declared body over a
/// route's limit is refused 413 with the envelope from the headers alone, before any body byte is sent.
/// </summary>
public sealed class IngressTransportTests
{
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2";

    private const string Health = "/internal/health/live";

    private static readonly TimeSpan CutDeadline = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task Oversized_Headers_Answer_431()
    {
        await using var host = await StartAsync();

        var request = $"GET {Health} HTTP/1.1\r\nHost: probe\r\nX-Oversized: {new string('a', 4000)}\r\nConnection: close\r\n\r\n";
        var response = await RawHttp.SendRawAsync(host.Port, request);

        Assert.Equal(431, response.Status);
    }

    [Fact]
    public async Task Too_Many_Headers_Answer_431()
    {
        await using var host = await StartAsync();
        var head = new StringBuilder($"GET {Health} HTTP/1.1\r\nHost: probe\r\n");
        for (var i = 0; i < 12; i++)
        {
            head.Append("X-Count-").Append(i.ToString(CultureInfo.InvariantCulture)).Append(": 1\r\n");
        }

        head.Append("Connection: close\r\n\r\n");
        var response = await RawHttp.SendRawAsync(host.Port, head.ToString());

        Assert.Equal(431, response.Status);
    }

    [Fact]
    public async Task Slow_Headers_Are_Cut_While_Another_Client_Is_Served()
    {
        await using var host = await StartAsync();
        using var socket = await RawHttp.ConnectAsync("127.0.0.1", host.Port);
        await using var stream = socket.GetStream();

        // The request line and one header are sent; the blank line that ends the headers never arrives.
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"GET {Health} HTTP/1.1\r\nHost: probe\r\nX-Slow: 1"),
            TestContext.Current.CancellationToken);
        var slow = RawHttp.ReadUntilClosedAsync(stream, CutDeadline);

        var normal = await RawHttp.GetAsync(host.Host, host.Port, Health);
        Assert.Equal(200, normal.Status);

        var cut = await slow;
        Assert.True(cut.Closed, "a client that does not finish its headers within the headers timeout is cut");
        Assert.True(cut.Status is null or 408, $"a cut header read answers nothing or 408, got {cut.Status}");
    }

    [Fact]
    public async Task Slow_Body_On_Body_Reading_Route_Is_Cut_While_Another_Client_Is_Served()
    {
        await using var host = await StartAsync();

        var cut = await SlowBodyAsync(
            host.Port,
            $"POST /v1/test/transport HTTP/1.1\r\nHost: probe\r\nContent-Type: application/json\r\nContent-Length: 100000\r\n\r\n{{",
            host);
        Assert.True(cut.Closed, "a body sent below the minimum data rate is cut");
        Assert.False(cut.Status is >= 200 and < 300, $"a cut body never succeeds, got {cut.Status}");
    }

    [Fact]
    public async Task Slow_Body_On_Anonymous_Upload_Url_Is_Cut_While_Another_Client_Is_Served()
    {
        await using var host = await StartAsync();

        var cut = await SlowBodyAsync(
            host.Port,
            "POST /v1/artifacts/upload-url HTTP/1.1\r\nHost: probe\r\nContent-Type: application/json\r\nContent-Length: 4096\r\n\r\n{",
            host);
        Assert.True(cut.Closed, "an anonymous upload-url request whose body stalls is not kept open");
        Assert.False(cut.Status is >= 200 and < 300, $"a refused upload-url never succeeds, got {cut.Status}");
    }

    [Fact]
    public async Task Declared_Body_Above_Upload_Url_Limit_Answers_413_From_Headers_Alone()
    {
        await using var host = await StartAsync();

        var response = await RawHttp.SendDeclaredAsync(host.Port, "/v1/artifacts/upload-url", 1024 * 1024, "application/json");

        IngressAssertions.AssertEnvelope(response, 413, IngressAssertions.PayloadTooLarge);
    }

    [Fact]
    public async Task Declared_Body_Above_Json_Route_Limit_Answers_413_From_Headers_Alone()
    {
        await using var host = await StartAsync();

        // The rows never leave the client, so the refusal can only come from the declared length.
        var response = await RawHttp.SendDeclaredAsync(host.Port, "/v1/roles", (2 * 1024 * 1024) + 1, "application/json");

        IngressAssertions.AssertEnvelope(response, 413, IngressAssertions.PayloadTooLarge);
    }

    [Fact]
    public async Task Chunked_Body_Over_Json_Route_Limit_On_A_Signed_In_Route_Answers_413_Envelope()
    {
        await using var host = await StartAsync();

        // Positive control: a small chunked JSON body on this signed-in route reaches the pre-auth refusal.
        var small = await SendJsonChunkedAsync(host.Port, "/v1/roles", "{}"u8.ToArray());
        Assert.True(small.Status is 400 or 422, $"expected the input refusal, got {small.Status}");

        // The route's 1 MiB limit must hold for a chunked body (no Content-Length) as well as a declared one.
        var body = new byte[RequestBodyLimitMiddleware.DefaultBodyBytes + 1];
        var response = await SendJsonChunkedAsync(host.Port, "/v1/roles", body);

        IngressAssertions.AssertEnvelope(response, 413, IngressAssertions.PayloadTooLarge);
        Assert.Empty(response.Header("Retry-After"));
    }

    private static async Task<RawResponse> SendJsonChunkedAsync(int port, string route, byte[] body)
    {
        using var socket = await RawHttp.ConnectAsync("127.0.0.1", port);
        await using var stream = socket.GetStream();
        var head = $"POST {route} HTTP/1.1\r\nHost: probe\r\nContent-Type: application/json\r\n"
            + "Transfer-Encoding: chunked\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestContext.Current.CancellationToken);
        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"{body.Length:x}\r\n"),
            TestContext.Current.CancellationToken);
        await stream.WriteAsync(body, TestContext.Current.CancellationToken);
        await stream.WriteAsync("\r\n0\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
        return await RawHttp.ReadUntilClosedAsync(stream, RawHttp.ReadDeadline);
    }

    private static async Task<RawResponse> SlowBodyAsync(int port, string head, IngressKestrelHost host)
    {
        using var socket = await RawHttp.ConnectAsync("127.0.0.1", port);
        await using var stream = socket.GetStream();

        // Only the first byte of the declared body is sent; the connection stays open.
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestContext.Current.CancellationToken);
        var slow = RawHttp.ReadUntilClosedAsync(stream, CutDeadline);

        var normal = await RawHttp.GetAsync(host.Host, host.Port, Health);
        Assert.Equal(200, normal.Status);

        return await slow;
    }

    private static Task<IngressKestrelHost> StartAsync() => IngressKestrelHost.StartAsync(
        DeadConnectionString,
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Api:Ingress:MaxRequestHeaderBytes"] = "2048",
            ["EVIDGATE:Api:Ingress:MaxRequestHeaderCount"] = "8",
            ["EVIDGATE:Api:Ingress:RequestHeadersTimeoutSeconds"] = "2",
            ["EVIDGATE:Api:Ingress:MinDataBytesPerSecond"] = "1048576",
            ["EVIDGATE:Api:Ingress:MinDataGraceSeconds"] = "2",
        });
}
