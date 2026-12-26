using System.Net.ServerSentEvents;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>What one streamed answer said.</summary>
/// <param name="Completed">
/// Whether the stream reached its closing event. Without it (cut, error event, too long) nothing else may be trusted,
/// and what the provider billed is unknown.
/// </param>
/// <param name="StopReason">Why the model stopped, as reported; null when it said nothing.</param>
/// <param name="Text">The text blocks joined; thinking blocks are not part of the answer.</param>
/// <param name="Usage">The last value the stream reported for each count; null when it reported none.</param>
internal sealed record AnthropicStreamAnswer(bool Completed, string? StopReason, string Text, HealingLlmUsage? Usage);

/// <summary>Reads the server-sent events of a Messages API answer under a byte and a text cap.</summary>
internal static class AnthropicStreamReader
{
    private const int MaxStopReasonLength = 64;

    private static readonly AnthropicStreamAnswer Broken = new(false, null, string.Empty, null);

    /// <summary>Reads events until the message ends, an error event arrives or the stream does.</summary>
    /// <param name="body">The response stream; the caller owns it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="JsonException">An event's data is not JSON.</exception>
    /// <exception cref="IOException">The connection broke, or the response passed its byte cap.</exception>
    internal static async Task<AnthropicStreamAnswer> ReadAsync(Stream body, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadEventsAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // A lone surrogate escape parses as JSON and throws only when read as text: malformed data like any other.
            return Broken;
        }
    }

    private static async Task<AnthropicStreamAnswer> ReadEventsAsync(Stream body, CancellationToken cancellationToken)
    {
        var capped = new CappedReadStream(body, HealingLlmHttpClients.MaxResponseBytes);
        var events = SseParser.Create(capped, static (_, data) =>
        {
            var reader = new Utf8JsonReader(data);
            return JsonElement.ParseValue(ref reader);
        });

        var text = new StringBuilder();
        var counts = new Counts();
        string? stopReason = null;

        await foreach (var item in events.EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            var data = item.Data;
            switch (Text(data, "type"))
            {
                case "message_start":
                    counts.Read(Member(Member(data, "message"), "usage"));
                    break;
                case "content_block_delta" when Text(Member(data, "delta"), "type") == "text_delta":
                    var piece = Text(Member(data, "delta"), "text");
                    if (text.Length + (piece?.Length ?? 0) > HealingLlmHttpClients.MaxTextChars)
                    {
                        return Broken;
                    }

                    text.Append(piece);
                    break;
                case "message_delta":
                    counts.Read(Member(data, "usage"));
                    if (Text(Member(data, "delta"), "stop_reason") is { } reason)
                    {
                        stopReason = reason.Length > MaxStopReasonLength ? reason[..MaxStopReasonLength] : reason;
                    }

                    break;
                case "message_stop":
                    return new AnthropicStreamAnswer(true, stopReason, text.ToString(), counts.ToUsage());
                case "error":
                    return Broken;
                default:
                    break;
            }
        }

        return Broken;
    }

    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var member) ? member : default;

    private static string? Text(JsonElement element, string name) =>
        Member(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    // Counts are cumulative and a later event repeats or corrects an earlier one, so the last value of each wins.
    private struct Counts
    {
        private long? _input;
        private long? _output;
        private long? _cacheRead;
        private long? _cacheWrite;

        internal void Read(JsonElement usage)
        {
            _input = Count(usage, "input_tokens") ?? _input;
            _output = Count(usage, "output_tokens") ?? _output;
            _cacheRead = Count(usage, "cache_read_input_tokens") ?? _cacheRead;
            _cacheWrite = Count(usage, "cache_creation_input_tokens") ?? _cacheWrite;
        }

        internal readonly HealingLlmUsage? ToUsage() =>
            (_input ?? _output ?? _cacheRead ?? _cacheWrite) is null
                ? null
                : new HealingLlmUsage(_input ?? 0, _output ?? 0, _cacheRead ?? 0, _cacheWrite ?? 0);

        // Capped well above any real count, so a nonsense figure cannot overflow the cost arithmetic.
        private static long? Count(JsonElement usage, string name) =>
            Member(usage, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var count) && count >= 0
                ? Math.Min(count, int.MaxValue)
                : null;
    }

    // Fails the read as a broken connection does, so an endless or oversized response is never buffered or parsed on.
    private sealed class CappedReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            _read += read;
            return _read > maxBytes ? throw new IOException("the provider response passed its size cap") : read;
        }
    }
}
