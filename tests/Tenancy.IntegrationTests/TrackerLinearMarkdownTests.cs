using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class TrackerLinearMarkdownTests
{
    [Theory]
    [InlineData("## Acceptance criteria")]
    [InlineData("### ACCEPTANCE CRITERIA:")]
    [InlineData("#### Acceptance criteria ####")]
    [InlineData("**Acceptance criteria**")]
    [InlineData("**Acceptance Criteria:**")]
    [InlineData("__Acceptance criteria__")]
    public void Split_AcceptanceHeading_YieldsListItemsAndKeepsTheRestAsBody(string heading)
    {
        var parts = LinearMarkdown.Split($"Intro\n\n{heading}\n- first\n* second\n\n## Other\nTail");

        parts.Criteria.ShouldBe(["first", "second"]);
        parts.Body.ShouldBe("Intro\n\n## Other\nTail");
    }

    [Fact]
    public void Split_OtherHeadingWithSameWords_IsNotTheSection()
    {
        var parts = LinearMarkdown.Split("## Acceptance criteria met?\n- first");

        parts.Criteria.ShouldBeEmpty();
        parts.Body.ShouldContain("- first");
    }

    [Fact]
    public void Split_NumberedItemsAndCheckboxes_AreCriteria()
    {
        var parts = LinearMarkdown.Split("## Acceptance criteria\n1. first\n2) second\n- [x] third\n- [ ] fourth");

        parts.Criteria.ShouldBe(["first", "second", "third", "fourth"]);
    }

    [Fact]
    public void Split_IndentedContinuation_JoinsTheItemAndPlainLinesStandAlone()
    {
        var parts = LinearMarkdown.Split("## Acceptance criteria\n- first\n  more of first\nplain line");

        parts.Criteria.ShouldBe(["first more of first", "plain line"]);
    }

    [Fact]
    public void Split_HeadingInsideCodeFence_IsNotASection()
    {
        var parts = LinearMarkdown.Split("Intro\n```\n## Acceptance criteria\n- inside\n```\nOutro");

        parts.Criteria.ShouldBeEmpty();
        parts.Body.ShouldContain("- inside");
    }

    [Fact]
    public void Split_BoldOnlyLine_EndsTheSection()
    {
        var parts = LinearMarkdown.Split("**Acceptance criteria**\n- first\n**Notes**\n- not a criterion");

        parts.Criteria.ShouldBe(["first"]);
        parts.Body.ShouldBe("**Notes**\n- not a criterion");
    }

    [Fact]
    public void Split_HtmlAndImages_BecomePlainText()
    {
        var parts = LinearMarkdown.Split(
            "<img src=x onerror=alert(1)>Intro ![chart](https://evil.test/c.png)\n## Acceptance criteria\n- <b>bold</b> ![shot](https://evil.test/s.png) end");

        parts.Body.ShouldBe("Intro chart");
        parts.Criteria.ShouldBe(["bold shot end"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Split_NothingToRead_IsEmpty(string? markdown)
    {
        var parts = LinearMarkdown.Split(markdown);

        parts.Body.ShouldBeEmpty();
        parts.Criteria.ShouldBeEmpty();
    }

    [Fact]
    public void Split_SecondCriteriaSection_AddsToTheFirst()
    {
        var parts = LinearMarkdown.Split("## Acceptance criteria\n- a\n## Mid\ntext\n## Acceptance criteria\n- b");

        parts.Criteria.ShouldBe(["a", "b"]);
        parts.Body.ShouldBe("## Mid\ntext");
    }

    [Fact]
    public void Split_HeadingWithLongWhitespace_DoesNotTimeOut()
    {
        var heading = "# a" + new string(' ', 1_000) + "b";

        var parts = LinearMarkdown.Split(heading + "\n## Acceptance criteria\n- retained");

        parts.Body.ShouldBe(heading);
        parts.Criteria.ShouldBe(["retained"]);
    }

    [Fact]
    public void Split_TwoHundredThousandItems_StopsAllocatingCriteriaAtFiftyNonEmptyEntries()
    {
        var markdown = "## Acceptance criteria\n- <b></b>\n" + string.Concat(Enumerable.Repeat("- criterion\n", 200_000));
        LinearMarkdown.Split("## Acceptance criteria\n- warm up");
        var before = GC.GetAllocatedBytesForCurrentThread();

        var parts = LinearMarkdown.Split(markdown);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        parts.Criteria.Count.ShouldBe(50);
        parts.Criteria.ShouldAllBe(text => text == "criterion");
        allocated.ShouldBeLessThan(30_000_000);
    }

    [Theory]
    [InlineData("[open](javascript:alert(1))", "open")]
    [InlineData("[open](JaVaScRiPt:evil)", "open")]
    [InlineData("[open](https://linear.app/team)", "open")]
    public void Plain_LinkTarget_IsDroppedAndOnlyItsLabelRemains(string markdown, string expected)
    {
        LinearMarkdown.Plain(markdown, 1_000).ShouldBe(expected);
    }

    [Fact]
    public void Plain_BracketRunShapedLikeUnclosedLinks_FinishesWithinTheMatchBudget()
    {
        var block = new string('[', 200) + "](" + new string('a', 500);
        var markdown = string.Concat(Enumerable.Repeat(block, 1_000));

        var text = LinearMarkdown.Plain(markdown, 20_000);

        text.Length.ShouldBe(20_000);
    }
}
