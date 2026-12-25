using Evidgate.Modules.Evidence.Application.Reports;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Which reports of a run count as unread, and which later upload may stand in for one.</summary>
public sealed class UnreadReportsTests
{
    private static readonly string Key = new('a', 64);
    private static readonly string OtherKey = new('b', 64);

    [Theory]
    [InlineData(true, false, false, false, false, "pending")]
    [InlineData(false, true, true, false, false, "rejected")]
    [InlineData(false, false, false, false, true, "malformed")]
    [InlineData(false, false, false, true, false, "gave_up")]
    [InlineData(false, false, false, false, false, "skipped")]
    public void UnreadReport_IsNamedByWhyItsResultsAreMissing(
        bool pending, bool rejected, bool read, bool gaveUp, bool malformed, string reason)
    {
        var row = Row(Key);
        row.Pending = pending;
        row.Rejected = rejected;
        row.Read = read;
        row.GaveUp = gaveUp;
        row.Malformed = malformed;

        UnreadReports.Of([row]).ShouldHaveSingleItem().Reason.ShouldBe(reason);
    }

    [Fact]
    public void ReadOrUnsupportedReport_IsNotUnread()
    {
        var unsupported = Row(Key);
        unsupported.Unsupported = true;

        UnreadReports.Of([Good(Key), unsupported]).ShouldBeEmpty();
    }

    [Fact]
    public void OneLaterReadReport_ReplacesExactlyOneUnreadReport()
    {
        var first = Broken(Key);
        var second = Broken(Key);
        var good = Good(Key);

        var unread = UnreadReports.Of([first, second, good]);

        unread.Single(report => report.ArtifactId == second.ArtifactId).ReplacedBy.ShouldBe(good.ArtifactId);
        unread.Single(report => report.ArtifactId == first.ArtifactId).ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public void ReportReadBeforeTheBrokenUpload_ReplacesNothing()
    {
        var unread = UnreadReports.Of([Good(Key), Broken(Key)]);

        unread.ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public void ReportOfAnotherExecutionOrAttempt_ReplacesNothing()
    {
        var retried = Good(Key);
        retried.AttemptNo = 2;

        UnreadReports.Of([Broken(Key), Good(OtherKey), retried]).ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public void ReportWithoutAMappedCase_ReplacesNothing()
    {
        var empty = Good(Key);
        empty.MappedCases = false;

        UnreadReports.Of([Broken(Key), empty]).ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public void ReportStillBeingParsed_IsNeverReplaced()
    {
        var open = Row(Key);
        open.Pending = true;

        UnreadReports.Of([open, Good(Key)]).ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    private static ScheduledReportRow Row(string executionKey) =>
        new() { ArtifactId = Guid.CreateVersion7(), ExecutionKey = executionKey, AttemptNo = 1 };

    private static ScheduledReportRow Broken(string executionKey)
    {
        var row = Row(executionKey);
        row.Malformed = true;

        return row;
    }

    private static ScheduledReportRow Good(string executionKey)
    {
        var row = Row(executionKey);
        row.Read = true;
        row.MappedCases = true;

        return row;
    }
}
