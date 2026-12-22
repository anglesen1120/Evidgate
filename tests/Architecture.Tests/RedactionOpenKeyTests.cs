using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// A private key with no END line has only its BEGIN line to be found by, so nothing that runs earlier may take
/// that line, and the body must not leave whatever stands in front of it.
/// </summary>
public sealed class RedactionOpenKeyTests
{
    private static readonly string Body = string.Concat("MIIEvQIBADANBg", "kqhkiG9w0BAQEFAASC");
    private static readonly string Value = string.Concat("opaque", "-fixture-text");
    private static readonly RedactionPipeline Pipeline = new();

    [Theory]
    [InlineData("")]
    [InlineData("password=abc ")]
    [InlineData("key: ")]
    [InlineData("token=")]
    [InlineData("SECRET = x ")]
    public void Redact_KeyWithoutAnEndLine_NeverLetsTheBodyOut(string prefix)
    {
        string[] kinds = ["PRIVATE KEY", "RSA PRIVATE KEY", "EC PRIVATE KEY", "OPENSSH PRIVATE KEY", "rsa private key", "PGP PRIVATE KEY BLOCK"];
        foreach (var kind in kinds)
        {
            foreach (var lineBreak in new[] { "\n", "\r\n" })
            {
                var payload = prefix + Header(kind) + lineBreak + Body;

                var outcome = Pipeline.Redact(payload);

                outcome.Text.ShouldNotContain(Body, Case.Sensitive, payload);
            }
        }
    }

    [Theory]
    [InlineData("password=\"", "\"")]
    [InlineData("token: '", "'")]
    [InlineData("secret = `", "`")]
    [InlineData("password=\\\"", "\\\"")]
    [InlineData("\"apiKey\": \"", "\"")]
    public void Redact_QuotedValueAfterAKeyWithoutAnEndLine_IsStillMasked(string open, string close)
    {
        var payload = Header("PRIVATE KEY") + "\n" + Body + "\n" + open + Value + close;

        var outcome = Pipeline.Redact(payload);

        outcome.Text.ShouldNotContain(Body);
        outcome.Text.ShouldNotContain(Value);
    }

    [Fact]
    public void Redact_KeyHeaderAcrossTheWindowEdge_NeverLetsTheBodyOut()
    {
        var line = "password=abc " + Header("RSA PRIVATE KEY");
        var words = string.Concat(Enumerable.Repeat("word ", 14_000));

        for (var back = 1; back <= line.Length; back++)
        {
            var filler = words[..(65_536 - back - 1)] + "\n";

            var outcome = Pipeline.Redact(filler + line + "\n" + Body);

            outcome.Text.ShouldNotContain(Body, Case.Sensitive, $"header starts {back} before the window end");
        }
    }

    private static string Header(string kind) => string.Concat("-----", "BEGIN ", kind, "-----");
}
