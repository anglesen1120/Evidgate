using System.Net;
using System.Text;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Hosts.IntegrationTests.AnthropicTestSupport;

namespace Hosts.IntegrationTests;

/// <summary>
/// How the adapter treats the provider's response body: it reads the event stream within two caps (bytes of the response
/// and characters of the answer), and anything else (too large, not events, never finished) is an error result with no
/// content and no usage, never an exception and never a partial answer.
/// </summary>
public sealed class HealingLlmResponseBodyTests
{
    [Fact]
    public async Task The_Text_Of_Every_Delta_Is_The_Answer_And_Unknown_Events_Are_Ignored()
    {
        var events = Event("""{"type":"message_start","message":{"usage":{"input_tokens":3,"output_tokens":1}}}""")
            + Event("""{"type":"brand_new_event"}""")
            + Event("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"{\"a\":"}}""")
            + Event("""{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"s"}}""")
            + Event("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"1}"}}""")
            + Event("""{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":7}}""")
            + Event("""{"type":"message_stop"}""");

        var result = await InvokeAsync(new StringContent(events, Encoding.UTF8, "text/event-stream"));

        result.Content.ShouldBe("""{"a":1}""");
        result.Usage.ShouldBe(new HealingLlmUsage(3, 7, 0, 0));
    }

    [Fact]
    public async Task A_Stream_Without_End_Is_Refused_At_The_Byte_Cap()
    {
        var body = new EndlessPings();

        var result = await InvokeAsync(new StreamContent(body));

        ShouldBeAnUnknownFailure(result);
        body.BytesRead.ShouldBeLessThan(
            HealingLlmHttpClients.MaxResponseBytes + (64 * 1024), "the read stops shortly after the cap instead of draining the stream");
    }

    [Fact]
    public async Task Text_Above_The_Character_Cap_Is_Refused()
    {
        var delta = Event(
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" """
            + new string('x', HealingLlmHttpClients.MaxTextChars) + "\"}}");

        var result = await InvokeAsync(
            new StringContent(delta + Event("""{"type":"message_stop"}"""), Encoding.UTF8, "text/event-stream"));

        ShouldBeAnUnknownFailure(result);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("data: not json\n\n")]
    [InlineData("data: [1,2]\n\n")]
    [InlineData("data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"\\ud800\"}}\n\ndata: {\"type\":\"message_stop\"}\n\n")]
    [InlineData("{\"content\":\"{}\",\"tokens\":1,\"cost\":0.01}")]
    [InlineData("")]
    public async Task A_Body_That_Is_Not_The_Event_Stream_Is_An_Error_Result(string body) =>
        ShouldBeAnUnknownFailure(await InvokeAsync(new StringContent(body, Encoding.UTF8, "text/event-stream")));

    private static void ShouldBeAnUnknownFailure(HealingLlmResult result)
    {
        result.Status.ShouldBe(HealingLlmStatuses.Error);
        result.Content.ShouldBeNull();
        result.Usage.ShouldBeNull();
        result.Unbilled.ShouldBeFalse("the request was sent, so it may have been charged");
    }

    private static async Task<HealingLlmResult> InvokeAsync(HttpContent responseBody)
    {
        using var client = new HttpClient(new Fixed(responseBody)) { BaseAddress = new Uri("https://api.provider.example/") };

        return await Adapter(client).InvokeAsync(Request(), TestContext.Current.CancellationToken);
    }

    private sealed class Fixed(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    /// <summary>A stream of valid ping events that never ends, so only the byte count can stop it.</summary>
    private sealed class EndlessPings : Stream
    {
        private static readonly byte[] Ping = Encoding.UTF8.GetBytes(Event("""{"type":"ping"}"""));

        internal long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Fill(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Fill(buffer.Span));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Fill(Span<byte> target)
        {
            for (var i = 0; i < target.Length; i++)
            {
                target[i] = Ping[(int)(BytesRead % Ping.Length)];
                BytesRead++;
            }

            return target.Length;
        }
    }
}
