using System.Globalization;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The G1 window's Monday 00:00 UTC closure boundary and its 52-week span: the job resolves
/// <see cref="GateMetricWindow.For"/> from the clock, and no other test exercises that edge.
/// </summary>
public sealed class GateMetricWindowBoundaryTests
{
    [Theory]
    // Sunday 23:59:59.9999999 UTC: the 2025-12-22 week is still open, so the window ends one Monday earlier.
    [InlineData("2025-12-28T23:59:59.9999999Z", "2024-12-23", "2025-12-22")]
    // Monday 00:00 UTC: the week containing this instant has just closed, so it ends here.
    [InlineData("2025-12-29T00:00:00Z", "2024-12-30", "2025-12-29")]
    // Mid-week (the New Year holiday): the open week never enters the window.
    [InlineData("2026-01-01T12:00:00Z", "2024-12-30", "2025-12-29")]
    public void ForEndsAtTheMondayOfTheCurrentIsoWeek(string nowUtc, string start, string end)
    {
        var window = GateMetricWindow.For(DateTimeOffset.Parse(nowUtc, CultureInfo.InvariantCulture));

        window.Start.ShouldBe(DateOnly.Parse(start, CultureInfo.InvariantCulture));
        window.End.ShouldBe(DateOnly.Parse(end, CultureInfo.InvariantCulture));
        window.Weeks.ShouldBe(52);
    }

    [Fact]
    public void TheWeekEndingSundayJoinsTheWindowOnlyAtMondayMidnight()
    {
        var sunday = GateMetricWindow.For(new DateTimeOffset(2025, 12, 28, 23, 59, 59, TimeSpan.Zero));
        var monday = GateMetricWindow.For(new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero));

        sunday.Contains(new DateOnly(2025, 12, 21)).ShouldBeTrue();
        sunday.Contains(new DateOnly(2025, 12, 22)).ShouldBeFalse();
        sunday.Contains(new DateOnly(2025, 12, 28)).ShouldBeFalse();

        monday.Contains(new DateOnly(2024, 12, 29)).ShouldBeFalse();
        monday.Contains(new DateOnly(2024, 12, 30)).ShouldBeTrue();
        monday.Contains(new DateOnly(2025, 12, 28)).ShouldBeTrue();
        monday.Contains(new DateOnly(2025, 12, 29)).ShouldBeFalse();
        monday.StartUtc.ShouldBe(new DateTimeOffset(2024, 12, 30, 0, 0, 0, TimeSpan.Zero));
        monday.EndUtc.ShouldBe(new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero));
    }
}
