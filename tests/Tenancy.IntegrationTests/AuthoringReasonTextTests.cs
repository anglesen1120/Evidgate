using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The shared reason rule: NFC, trimmed, 1..500 code points and never secret-shaped, plus its optional body reader and
/// batch join. No database: the rule is pure.
/// </summary>
public sealed class AuthoringReasonTextTests
{
    // Assembled so the repository secret scan does not read the test as a key.
    private static readonly string FakeToken = "ghp_" + "0123456789abcdefghijABCDEFGHIJ456789";

    /// <summary>A required reason refuses an absent, blank or blank-looking text with <c>required</c> at <c>/reason</c>.</summary>
    [Fact]
    public void Check_RefusesBlankReasons()
    {
        foreach (var raw in new[] { null, string.Empty, "   ", "\t\n", "\u200B\u200B", "\u3164\u2800" })
        {
            var error = AuthoringReasonText.Check(raw, out var reason);

            error.ShouldNotBeNull($"'{raw}' is not a reason");
            error!.Code.ShouldBe(ApiErrorCode.RequestInvalid);
            error.Status.ShouldBe(422);
            reason.ShouldBeEmpty("the refusal never echoes or returns the text");
            error.Details.ShouldNotBeNull().ShouldContain(detail =>
                detail.Path == "/reason" && detail.Reason == "required");
        }
    }

    /// <summary>The length bound is 500 code points, not UTF-16 units, and NFC runs before it is counted.</summary>
    [Fact]
    public void Check_CountsCodePointsAfterNfc()
    {
        var atBound = new string('z', 500);
        AuthoringReasonText.Check(atBound, out var kept).ShouldBeNull();
        kept.ShouldBe(atBound);

        var tooLong = AuthoringReasonText.Check(new string('z', 501), out _);
        tooLong.ShouldNotBeNull();
        tooLong!.Details.ShouldNotBeNull().ShouldContain(detail =>
            detail.Path == "/reason" && detail.Reason == "too_long");

        // 500 astral code points are 1000 UTF-16 chars and still accepted; 501 are refused.
        var emoji = char.ConvertFromUtf32(0x1F600);
        var astral = string.Concat(Enumerable.Repeat(emoji, 500));
        AuthoringReasonText.Check(astral, out _).ShouldBeNull();
        var astralTooLong = AuthoringReasonText.Check(string.Concat(Enumerable.Repeat(emoji, 501)), out _);
        astralTooLong.ShouldNotBeNull();
        astralTooLong!.Details.ShouldNotBeNull().ShouldContain(detail =>
            detail.Path == "/reason" && detail.Reason == "too_long");

        // Decomposed e + U+0301 composes to U+00E9 before it is stored, and 500 composed pairs fit.
        var decomposed = string.Concat(Enumerable.Repeat("e\u0301", 500));
        AuthoringReasonText.Check(decomposed, out var composed).ShouldBeNull();
        composed.ShouldBe(new string('\u00E9', 500));
        composed.Length.ShouldBe(500);
    }

    /// <summary>Secret-shaped text is refused without echoing it, in its raw and wrapped forms.</summary>
    [Fact]
    public void Check_RefusesSecretShapedText()
    {
        var secrets = new[]
        {
            "-----BEGIN " + "PRIVATE KEY-----",
            $"checked with `{FakeToken}`",
            $"checked with \u201C{FakeToken}\u201D",
            "see {postgres://svc:" + "not-a-real-one@db/app}",
        };

        foreach (var raw in secrets)
        {
            var error = AuthoringReasonText.Check(raw, out _);

            error.ShouldNotBeNull();
            error!.Details.ShouldNotBeNull().ShouldContain(detail =>
                detail.Path == "/reason" && detail.Reason == "secret_value_detected");
            error.Message.ShouldNotContain(FakeToken);
        }
    }

    /// <summary>A control character other than tab/newline/carriage return is <c>invalid_text</c>.</summary>
    [Fact]
    public void Check_RefusesControlCharacters()
    {
        var control = AuthoringReasonText.Check("a\u0007b", out _);
        control.ShouldNotBeNull();
        control!.Details.ShouldNotBeNull().ShouldContain(detail =>
            detail.Path == "/reason" && detail.Reason == "invalid_text");
        AuthoringReasonText.Check("a\tb\nc\rd", out _).ShouldBeNull();
    }

    /// <summary>An absent, null or non-string member: absent stays null, a non-string is <c>invalid_type</c>.</summary>
    [Fact]
    public void ReadOptional_ReadsAbsentNullAndString()
    {
        AuthoringReasonText.ReadOptional(Json("{}"), out var absent).ShouldBeNull();
        absent.ShouldBeNull();

        AuthoringReasonText.ReadOptional(Json("""{"reason":null}"""), out var explicitNull).ShouldBeNull();
        explicitNull.ShouldBeNull();

        AuthoringReasonText.ReadOptional(Json("""{"reason":"  moved by the QA lead  "}"""), out var present).ShouldBeNull();
        present.ShouldBe("moved by the QA lead", "the accepted text is NFC and trimmed");

        AuthoringReasonText.ReadOptional(default, out var noBody).ShouldBeNull();
        noBody.ShouldBeNull();

        var wrongType = AuthoringReasonText.ReadOptional(Json("""{"reason":42}"""), out var none);
        wrongType.ShouldNotBeNull();
        wrongType!.Details.ShouldNotBeNull().ShouldContain(detail =>
            detail.Path == "/reason" && detail.Reason == "invalid_type");
        none.ShouldBeNull();
    }

    /// <summary>Compose joins a row's own reason and the batch reason within the column bound, never splitting a rune.</summary>
    [Fact]
    public void Compose_JoinsWithinTheBound()
    {
        AuthoringReasonText.Compose(null, null).ShouldBeNull();
        AuthoringReasonText.Compose("own", null).ShouldBe("own");
        AuthoringReasonText.Compose(null, "batch").ShouldBe("batch");
        AuthoringReasonText.Compose("own", "batch").ShouldBe("own — batch");

        var specific = new string('a', 500);
        var batch = new string('b', 500);
        var joined = AuthoringReasonText.Compose(specific, batch);

        joined.ShouldNotBeNull();
        AuthoringText.CodePointLength(joined).ShouldBeLessThanOrEqualTo(500);
        joined.ShouldStartWith("aaa");
        joined.ShouldContain(" — ");

        // A non-BMP batch reason is cut on a rune boundary: the result is valid UTF-16 with no lone surrogate.
        var emoji = char.ConvertFromUtf32(0x1F600);
        var joinedEmoji = AuthoringReasonText.Compose(new string('a', 300), string.Concat(Enumerable.Repeat(emoji, 400)));
        joinedEmoji.ShouldNotBeNull();
        AuthoringText.CodePointLength(joinedEmoji).ShouldBeLessThanOrEqualTo(500);
        Encoding.UTF8.GetByteCount(joinedEmoji).ShouldBeGreaterThan(0);
        joinedEmoji.ShouldNotContain('\uFFFD');
        char.IsSurrogate(joinedEmoji[^1]).ShouldBeFalse("a cut never leaves half a surrogate pair");
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
