using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Evidgate.Testing;

/// <summary>Synthetic Messages API answers and priced catalogs for the suites that compose the real adapter.</summary>
internal static class MessagesApiFixtures
{
    /// <summary>A complete streamed answer with the given text and usage.</summary>
    internal static HttpResponseMessage Answer(string text, int inputTokens, int outputTokens) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(Events(text, inputTokens, outputTokens), Encoding.UTF8, "text/event-stream"),
        };

    /// <summary>The events of that answer.</summary>
    internal static string Events(string text, int inputTokens, int outputTokens)
    {
        var delta = JsonSerializer.Serialize(new { type = "content_block_delta", delta = new { type = "text_delta", text } });
        return $$$$"""
            event: message_start
            data: {"type":"message_start","message":{"usage":{"input_tokens":{{{{inputTokens}}}}}}}

            event: content_block_delta
            data: {{{{delta}}}}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":{{{{outputTokens}}}}}}

            event: message_stop
            data: {"type":"message_stop"}


            """;
    }

    /// <summary>
    /// A catalog in which one attempt of a short prompt holds exactly the given micro-credit: the answer's 1,000 tokens
    /// carry the price and the prompt's share rounds up to the last one.
    /// </summary>
    internal static string PricedAt(params (string Model, long HoldMicro)[] models) =>
        "[" + string.Join(',', models.Select(model => string.Create(
            CultureInfo.InvariantCulture,
            $$"""
            {"model":"{{model.Model}}","inputUsdPerMTok":0.000001,"outputUsdPerMTok":{{(model.HoldMicro - 1) / 1000m}},
             "cacheReadUsdPerMTok":0,"cacheWriteUsdPerMTok":0,"maxOutputTokens":1000,"structuredOutput":true,
             "priceDate":"2026-01-02","priceSource":"https://prices.example/models"}
            """))) + "]";
}
