using System.Text;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The one cleaning rule every tracker import source applies to provider text.</summary>
public sealed class TrackerImportTextTests
{
    [Theory]
    [InlineData("<script>alert(1)</script>x", "alert(1)x")]
    [InlineData("<img src=\"https://foreign.example/p.png\" onerror=\"x()\">after", "after")]
    [InlineData("<!-- hidden -->visible", "visible")]
    [InlineData("&lt;b&gt;bold&lt;/b&gt;", "bold")]
    [InlineData("&amp;lt;b&amp;gt;bold&amp;lt;/b&amp;gt;", "bold")]
    public void Normalize_MarkupInAnyEncodingLayer_IsStripped(string raw, string expected)
    {
        TrackerImportText.Normalize(raw, 100).ShouldBe(expected);
        TrackerImportText.Normalize("plain text", 100).ShouldBe("plain text");
    }

    [Theory]
    [InlineData("a &amp; b", "a &amp; b")]
    [InlineData("a &amp;amp; b", "a &amp;amp; b")]
    [InlineData("1 < 2 and 3 > 2", "1 < 2 and 3 > 2")]
    [InlineData("x <= y => z", "x <= y => z")]
    public void Normalize_HonestPunctuation_IsKeptUnchanged(string raw, string expected)
    {
        TrackerImportText.Normalize(raw, 100).ShouldBe(expected);
    }

    [Fact]
    public void Normalize_NulLoneSurrogatesAndLineEnds_AreCleaned()
    {
        TrackerImportText.Normalize("a\0b\ud800c\udc00d\r\ne\rf", 100).ShouldBe("abcd\ne\nf");
        TrackerImportText.Normalize("ok " + char.ConvertFromUtf32(0x1F680), 100).ShouldBe("ok " + char.ConvertFromUtf32(0x1F680));
    }

    [Fact]
    public void Normalize_DecomposedLetters_BecomeNfc()
    {
        TrackerImportText.Normalize("e\u0301", 10).ShouldBe("\u00e9");
        TrackerImportText.Normalize("\u00e9", 10).ShouldBe("\u00e9");
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(0, 0)]
    [InlineData(10, 4)]
    public void Normalize_Cap_CountsCodePointsAndNeverSplitsAPair(int cap, int expectedRunes)
    {
        var raw = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F680), 4));

        var result = TrackerImportText.Normalize(raw, cap);

        result.EnumerateRunes().Count().ShouldBe(expectedRunes);
        new UTF8Encoding(false, true).GetByteCount(result).ShouldBe(expectedRunes * 4);
    }

    [Fact]
    public void Normalize_NullEmptyOrWhitespace_IsEmpty()
    {
        TrackerImportText.Normalize(null, 10).ShouldBeEmpty();
        TrackerImportText.Normalize(string.Empty, 10).ShouldBeEmpty();
        TrackerImportText.Normalize("  \n ", 10).ShouldBeEmpty();
        TrackerImportText.Normalize(" x ", 10).ShouldBe("x");
    }

    [Fact]
    public void Normalize_ThousandsOfUnclosedAngleBrackets_FinishesWithinTheTimeBudget()
    {
        var raw = new string('<', 200_000) + "a";

        var result = TrackerImportText.Normalize(raw, 50);

        result.EnumerateRunes().Count().ShouldBeLessThanOrEqualTo(50);
    }

    [Theory]
    [InlineData("<im<a<a<a<a<a<a>>>>>>g src=x onerror=1>")]
    [InlineData("<im<a<a<a<a<a<a<a<a<a<a>>>>>>>>>>g src=x onerror=1>")]
    public void Normalize_NestedTagFragments_NeverLeaveMarkupDelimiters(string raw)
    {
        var result = TrackerImportText.Normalize(raw, 1_000);

        result.ShouldNotContain("<");
        result.ShouldNotContain(">");
        TrackerImportText.Normalize("<b>safe</b>", 1_000).ShouldBe("safe");
    }

    [Theory]
    [InlineData("<\0img src=x onerror=alert(1)>after", "after")]
    [InlineData("&lt;\0img src=x onerror=alert(1)&gt;after", "after")]
    [InlineData("&amp;lt;\0img src=x onerror=alert(1)&amp;gt;after", "after")]
    public void Normalize_NulInsideATagStart_NeverRevealsTheTag(string raw, string expected)
    {
        TrackerImportText.Normalize(raw, 100).ShouldBe(expected);
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public void Normalize_LoneSurrogateInsideATagStart_NeverRevealsTheTag(int codeUnit)
    {
        var raw = "<" + (char)codeUnit + "img src=x onerror=alert(1)>after";

        TrackerImportText.Normalize(raw, 100).ShouldBe("after");
    }
}
