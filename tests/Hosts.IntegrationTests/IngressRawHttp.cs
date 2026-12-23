using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>One response read from a raw socket: the status line, the headers and the body with chunking removed.</summary>
/// <param name="Text">Everything the server sent.</param>
/// <param name="Closed">True when the server ended the connection before the read deadline.</param>
internal sealed record RawResponse(string Text, bool Closed)
{
    /// <summary>The status code, or null when the server sent no status line (a cut connection).</summary>
    public int? Status
    {
        get
        {
            if (!Text.StartsWith("HTTP/1.1 ", StringComparison.Ordinal) || Text.Length < 12)
            {
                return null;
            }

            return int.TryParse(Text.AsSpan(9, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var status) ? status : null;
        }
    }

    /// <summary>The values of a response header, or an empty list.</summary>
    public IReadOnlyList<string> Header(string name)
    {
        var end = Text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var head = end < 0 ? Text : Text[..end];
        var prefix = name + ":";

        return
        [
            .. head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(line => line[prefix.Length..].Trim()),
        ];
    }

    /// <summary>The response body, de-chunked when the server chunked it.</summary>
    public string Body
    {
        get
        {
            var end = Text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0)
            {
                return string.Empty;
            }

            var body = Text[(end + 4)..];
            if (!Header("Transfer-Encoding").Any(value => value.Contains("chunked", StringComparison.OrdinalIgnoreCase)))
            {
                return body;
            }

            var decoded = new StringBuilder();
            var position = 0;
            while (position < body.Length)
            {
                var lineEnd = body.IndexOf("\r\n", position, StringComparison.Ordinal);
                if (lineEnd < 0
                    || !int.TryParse(body.AsSpan(position, lineEnd - position), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var size)
                    || size == 0
                    || lineEnd + 2 + size > body.Length)
                {
                    break;
                }

                decoded.Append(body, lineEnd + 2, size);
                position = lineEnd + 2 + size + 2;
            }

            return decoded.ToString();
        }
    }
}

/// <summary>Raw-socket requests: the tests that need to control exactly which bytes reach the server, and when.</summary>
internal static class RawHttp
{
    /// <summary>The longest any read waits; a server that never answers fails the test instead of hanging it.</summary>
    public static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(20);

    /// <summary>Connects to a listening server.</summary>
    public static async Task<TcpClient> ConnectAsync(string host, int port)
    {
        var socket = new TcpClient();
        try
        {
            await socket.ConnectAsync(host, port, TestContext.Current.CancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return socket;
    }

    /// <summary>Sends one complete request with a body, either chunked or with a Content-Length, and reads the answer.</summary>
    public static async Task<string> SendAsync(int port, string route, byte[] body, bool chunked)
    {
        using var socket = await ConnectAsync("127.0.0.1", port);
        await using var stream = socket.GetStream();

        var framing = chunked ? "Transfer-Encoding: chunked" : $"Content-Length: {body.Length}";
        var head = $"POST {route} HTTP/1.1\r\nHost: probe\r\nContent-Type: application/octet-stream\r\n{framing}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestContext.Current.CancellationToken);
        if (chunked)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{body.Length:x}\r\n"), TestContext.Current.CancellationToken);
            await stream.WriteAsync(body, TestContext.Current.CancellationToken);
            await stream.WriteAsync("\r\n0\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
        }
        else
        {
            await stream.WriteAsync(body, TestContext.Current.CancellationToken);
        }

        return await ReadAllAsync(stream);
    }

    /// <summary>Sends only the headers of a POST that declares <paramref name="contentLength"/> bytes, and reads the answer.</summary>
    public static async Task<string> SendHeadersOnlyAsync(
        int port, string route, long contentLength, string contentType = "application/octet-stream") =>
        (await SendDeclaredAsync(port, route, contentLength, contentType)).Text;

    /// <summary>Sends the headers of a POST that declares a Content-Length and never sends the body.</summary>
    public static async Task<RawResponse> SendDeclaredAsync(
        int port, string route, long contentLength, string contentType = "application/octet-stream")
    {
        using var socket = await ConnectAsync("127.0.0.1", port);
        await using var stream = socket.GetStream();

        await stream.WriteAsync(
            Encoding.ASCII.GetBytes(DeclaredBodyHead(route, contentLength, contentType)),
            TestContext.Current.CancellationToken);

        return await ReadUntilClosedAsync(stream, ReadDeadline);
    }

    /// <summary>The head of a POST with a Content-Length, ending the headers.</summary>
    public static string DeclaredBodyHead(string route, long contentLength, string contentType) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"POST {route} HTTP/1.1\r\nHost: probe\r\nContent-Type: {contentType}\r\nContent-Length: {contentLength}\r\nConnection: close\r\n\r\n");

    /// <summary>Reads until the server closes the connection; a server that never does fails the read.</summary>
    public static async Task<string> ReadAllAsync(NetworkStream stream)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(ReadDeadline);
        var received = new StringBuilder();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, deadline.Token)) > 0)
        {
            received.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }

        return received.ToString();
    }

    /// <summary>
    /// Reads until the server closes or resets the connection, or until <paramref name="limit"/> passes. A server
    /// that cut the client is a <see cref="RawResponse.Closed"/> answer; the limit only bounds the wait.
    /// </summary>
    public static async Task<RawResponse> ReadUntilClosedAsync(NetworkStream stream, TimeSpan limit)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(limit);
        var received = new StringBuilder();
        var buffer = new byte[4096];

        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, deadline.Token)) > 0)
            {
                received.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }

            return new RawResponse(received.ToString(), Closed: true);
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return new RawResponse(received.ToString(), Closed: false);
        }
        catch (IOException)
        {
            // A reset is how a server that aborts a connection looks to a client still writing to it.
            return new RawResponse(received.ToString(), Closed: true);
        }
    }

    /// <summary>Sends one complete raw request and reads the answer until the server closes it.</summary>
    public static async Task<RawResponse> SendRawAsync(int port, string request, TimeSpan? limit = null)
    {
        using var socket = await ConnectAsync("127.0.0.1", port);
        await using var stream = socket.GetStream();

        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), TestContext.Current.CancellationToken);
        return await ReadUntilClosedAsync(stream, limit ?? ReadDeadline);
    }

    /// <summary>One complete GET on its own connection, parsed.</summary>
    public static async Task<RawResponse> GetAsync(string host, int port, string route)
    {
        using var socket = await ConnectAsync(host, port);
        await using var stream = socket.GetStream();

        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"GET {route} HTTP/1.1\r\nHost: probe\r\nConnection: close\r\n\r\n"),
            TestContext.Current.CancellationToken);

        return await ReadUntilClosedAsync(stream, ReadDeadline);
    }
}
