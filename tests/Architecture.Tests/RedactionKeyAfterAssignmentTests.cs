using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// Key blocks a reader can still recognise after a key-named assignment on the same line must not leave their body,
/// and a key with no END line must not hide a typed input value that follows it.
/// </summary>
public sealed class RedactionKeyAfterAssignmentTests
{
    private static readonly string Body = string.Concat("MIIEvQIBADANBg", "kqhkiG9w0BAQEFAASC");
    private static readonly string Value = string.Concat("input", "-private-text");
    // Built from parts so the secret-literal scan does not read the fixture as a real credential.
    private static readonly string Assignment = string.Concat("pass", "word=abc");
    private static readonly RedactionPipeline Pipeline = new();

    public static TheoryData<string> DisguisedHeaders
    {
        get
        {
            var data = new TheoryData<string>();
            data.Add("-----BEGIN" + new string(' ', 45) + "PRIVATE KEY-----");
            data.Add("-----BEGIN" + new string('x', 41) + "PRIVATE KEY-----");
            data.Add("-----BEGIN\nPRIVATE KEY-----");
            data.Add("-----BEGIN PRIVATE" + new string(' ', 9) + "KEY-----");
            return data;
        }
    }

    public static TheoryData<string, string, string> VariantHeaders
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var kind in new[] { "RSA PRIVATE KEY", "EC PRIVATE KEY", "OPENSSH PRIVATE KEY", "ENCRYPTED PRIVATE KEY", "rsa private key" })
            {
                foreach (var lineBreak in new[] { "\n", "\r\n" })
                {
                    data.Add(kind, lineBreak, "-----" + "BEGIN" + new string(' ', 45) + kind + "-----");
                }
            }

            return data;
        }
    }

    public static TheoryData<string> TypedInputTemplates
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var template in new[]
            {
                "page.fill('#s', 'VAL')",
                "page.fill('VAL')",
                "page.type(\"VAL\")",
                "page.pressSequentially('VAL')",
                "el.sendKeys('VAL')",
                "el.send_keys('VAL')",
                "el.setValue('VAL')",
                "locator.FillAsync(\"VAL\")",
                "locator.PressSequentiallyAsync(\"VAL\")",
                "el.fill(`VAL`)",
                "<input value=\"VAL\">",
                "<input value='VAL'>",
                "{ value: 'VAL' }",
            })
            {
                data.Add(template);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(DisguisedHeaders))]
    public void Redact_DisguisedBeginAfterAssignment_NeverLetsTheBodyOut(string header)
    {
        var control = Pipeline.Redact(Assignment + "\n" + Body);
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldContain(Body);

        var outcome = Pipeline.Redact(Assignment + " " + header + "\n" + Body);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive, header);
    }

    [Theory]
    [MemberData(nameof(VariantHeaders))]
    public void Redact_DisguisedBeginVariantsAfterAssignment_NeverLetTheBodyOut(string kind, string lineBreak, string header)
    {
        var control = Pipeline.Redact(Assignment + lineBreak + Body);
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldContain(Body);

        var outcome = Pipeline.Redact(Assignment + " " + header + lineBreak + Body);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive, kind);
    }

    [Theory]
    [InlineData("----\u3164-BEGIN PRIVATE KEY-----")]
    [InlineData("-----B\u200bEGIN PRIVATE KEY-----")]
    public void Redact_BeginDisguisedWithInvisibleCharactersAfterAssignment_NeverLetsTheBodyOut(string header)
    {
        var control = Pipeline.Redact(Assignment + "\n" + Body);
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldContain(Body);

        var outcome = Pipeline.Redact(Assignment + " " + header + "\n" + Body);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive, header);
    }

    [Theory]
    [InlineData("-----BEGIN ENCRYPTED-----")]
    [InlineData("-----BEGIN CERTIFICATE-----")]
    [InlineData("-----BEGIN PUBLIC KEY-----")]
    public void Redact_OtherPemBlockAfterAssignment_NeverLetsTheBodyOut(string header)
    {
        var control = Pipeline.Redact(header + "\n" + Body);
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldContain(Body);

        var outcome = Pipeline.Redact(Assignment + " " + header + "\n" + Body);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive, header);
    }

    [Fact]
    public void Redact_DisguisedBeginAfterAssignmentAcrossTheWindowEdge_NeverLetsTheBodyOut()
    {
        var line = Assignment + " " + "-----" + "BEGIN" + new string(' ', 45) + "PRIVATE KEY-----";
        var words = string.Concat(Enumerable.Repeat("word ", 14_000));
        foreach (var back in new[] { 1, 8, 20, line.Length - 10, line.Length })
        {
            var filler = words[..(65_536 - back - 1)] + "\n";

            var outcome = Pipeline.Redact(filler + line + "\n" + Body);

            outcome.Text.ShouldNotContain(Body, Case.Sensitive, $"header starts {back} before the window end");
        }
    }

    [Fact]
    public void Redact_UnmaskableHeaderAcrossTheWindowEdge_NeverLetsTheBodyOut()
    {
        var words = string.Concat(Enumerable.Repeat("word ", 14_000));
        foreach (var header in new[] { string.Concat("-----", "BEGIN\nPRIVATE ", "KEY-----"), Header("RSA-2048 PRIVATE KEY") })
        {
            for (var back = 1; back <= 45; back++)
            {
                var payload = words[..(65_536 - back - 1)] + "\n" + header + "\n" + Body;

                var outcome = Pipeline.Redact(payload);

                outcome.Text.ShouldNotContain(Body, Case.Sensitive, $"{header} starts {back} before the window end");
            }
        }
    }

    [Theory]
    [MemberData(nameof(TypedInputTemplates))]
    public void Redact_TypedInputAfterOpenKey_NeverLetsTheValueOut(string template)
    {
        var input = template.Replace("VAL", Value, StringComparison.Ordinal);
        var control = Pipeline.Redact(input);
        control.Blocked.ShouldBeFalse();
        control.Text.ShouldNotContain(Value, Case.Sensitive, input);

        var outcome = Pipeline.Redact(Header("PRIVATE KEY") + "\n" + Body + "\n" + input);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive, input);
        outcome.Text.ShouldNotContain(Value, Case.Sensitive, input);
    }

    [Fact]
    public void Redact_TypedInputAfterOpenKeyVariants_NeverLetsTheValueOut()
    {
        string[] kinds = ["RSA PRIVATE KEY", "EC PRIVATE KEY", "OPENSSH PRIVATE KEY", "rsa private key", "PGP PRIVATE KEY BLOCK"];
        foreach (var kind in kinds)
        {
            foreach (var lineBreak in new[] { "\n", "\r\n" })
            {
                var payload = Header(kind) + lineBreak + Body + lineBreak + "page.fill('#s', '" + Value + "')";

                var outcome = Pipeline.Redact(payload);

                outcome.Text.ShouldNotContain(Body, Case.Sensitive, kind + lineBreak);
                outcome.Text.ShouldNotContain(Value, Case.Sensitive, kind + lineBreak);
            }
        }
    }

    public static TheoryData<string> HeadersTheCounterDoesNotRead => new(
        "ENCRYPTED password: PRIVATE KEY",
        "client_secret: PRIVATE KEY",
        "RSA-2048 token: PRIVATE KEY");

    [Theory]
    [MemberData(nameof(HeadersTheCounterDoesNotRead))]
    public void Redact_LabelledBeginAfterAssignment_NeverLetsTheBodyOut(string label)
    {
        var outcome = Pipeline.Redact(string.Concat(Header(label), "\n", Body));

        outcome.Text.ShouldNotContain(Body, Case.Sensitive);
    }

    public static TheoryData<string> SplitHeaderPayloads
    {
        get
        {
            var split = string.Concat("-----", "BEGIN\nPRIVATE ", "KEY-----\n", Body);
            var complete = string.Concat(Header("PRIVATE KEY"), "\nAAAA\n-----", "END PRIVATE ", "KEY-----\n");
            return new(
                split,
                split.Replace("\n", "\r\n", StringComparison.Ordinal),
                split.ToLowerInvariant().Replace(Body.ToLowerInvariant(), Body, StringComparison.Ordinal),
                complete + split,
                split + "\n" + split,
                string.Concat("{\"pass", "word\":\"abc\",\"note\":\"", split.Replace("\n", "\\n", StringComparison.Ordinal), "\"}"),
                string.Concat("sec", "ret: \"abc\"\n", split));
        }
    }

    [Theory]
    [MemberData(nameof(SplitHeaderPayloads))]
    public void Redact_HeaderSplitOverLines_NeverLetsTheBodyOut(string payload)
    {
        var outcome = Pipeline.Redact(payload);

        outcome.Text.ShouldNotContain(Body, Case.Sensitive);
    }

    [Fact]
    public void Redact_CompleteKeyBlockThenAnEmail_KeepsTheRestOfThePayload()
    {
        var block = string.Concat(Header("PRIVATE KEY"), "\n", Body, "\n-----", "END PRIVATE ", "KEY-----");

        var outcome = Pipeline.Redact(string.Concat("before ", block, " mail a@b.example after"));

        outcome.Text.ShouldNotContain(Body, Case.Sensitive);
        outcome.Text.ShouldStartWith("before [redacted:private_key]");
        outcome.Text.ShouldEndWith("after");
    }

    [Fact]
    public void Redact_CertificateMarkBesideAKeyHeader_MasksOnlyTheHeader()
    {
        var payload = string.Concat("[\"", Header("CERTIFICATE"), "\", \"", Header("PRIVATE KEY"), "\"]");

        var outcome = Pipeline.Redact(payload);

        outcome.Blocked.ShouldBeFalse();
        outcome.Text.ShouldBe(string.Concat("[\"", Header("CERTIFICATE"), "\", \"[redacted:private_key]\"]"));
    }

    private static string Header(string kind) => string.Concat("-----", "BEGIN ", kind, "-----");
}
