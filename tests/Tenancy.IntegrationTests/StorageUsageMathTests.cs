using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The pure arithmetic of the roll-up: the closed-day window, the telescoping GB-month share and the key.</summary>
public sealed class StorageUsageMathTests
{
    [Fact]
    public void Window_IsSevenClosedDaysOldestFirst_NeverTodayOrLater()
    {
        var now = new DateTimeOffset(2026, 3, 3, 2, 0, 0, TimeSpan.Zero);
        var window = StorageUsageMath.Window(now);

        window.ShouldBe(new[]
        {
            new DateOnly(2026, 2, 24),
            new DateOnly(2026, 2, 25),
            new DateOnly(2026, 2, 26),
            new DateOnly(2026, 2, 27),
            new DateOnly(2026, 2, 28),
            new DateOnly(2026, 3, 1),
            new DateOnly(2026, 3, 2),
        });
        window.Count.ShouldBe(7);
    }

    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void GbMonth_FullMonthOfOneGigabyte_SumsToExactlyOne(int daysInMonth)
    {
        var prior = 0m;
        var total = 0m;
        for (var day = 0; day < daysInMonth; day++)
        {
            var today = StorageUsageMath.BytesPerGb * 86_400m;
            total += StorageUsageMath.GbMonth(prior, today, daysInMonth);
            prior += today;
        }

        total.ShouldBe(1m);
        prior.ShouldBe(StorageUsageMath.BytesPerGb * 86_400m * daysInMonth);
    }

    [Fact]
    public void GbMonth_HandLiteral_MatchesTheDailyShareOfTheRoundedCumulative()
    {
        StorageUsageMath.GbMonth(0m, 43_200_000_000_000m, 28).ShouldBe(0.017857142857m);
        StorageUsageMath.GbMonth(43_200_000_000_000m, 86_400_000_000_000m, 28).ShouldBe(0.035714285714m);
        StorageUsageMath.GbMonth(0m, 86_400_000_000_000m, 31).ShouldBe(0.032258064516m);
    }

    [Fact]
    public void BillingKey_CarriesTheDayAndPeriod()
    {
        var org = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var project = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var day = new DateOnly(2026, 2, 27);

        StorageUsageMath.BillingKey(org, project, day)
            .ShouldBe($"storage:{org:D}:{project:D}:2026-02-27:artifact_gb_month");
        StorageUsageMath.Period(day).ShouldBe("2026-02");
    }
}
