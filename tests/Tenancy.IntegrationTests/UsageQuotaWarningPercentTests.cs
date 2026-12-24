using Evidgate.Modules.Usage.Application.Quota;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The whole percent of the limit a quota warning prints: rounded down so a mail never says 100 before the
/// limit is reached, and 100 for a limit that is not positive.
/// </summary>
public sealed class UsageQuotaWarningPercentTests
{
    [Fact]
    public void UsedPercent_FloorsTheRatio()
    {
        QuotaWarningNotifyHandler.UsedPercent(8m, 10m).ShouldBe("80");
        QuotaWarningNotifyHandler.UsedPercent(1m, 3m).ShouldBe("33");
        QuotaWarningNotifyHandler.UsedPercent(99.99m, 100m).ShouldBe("99");
        QuotaWarningNotifyHandler.UsedPercent(1m, 1000m).ShouldBe("0");
        QuotaWarningNotifyHandler.UsedPercent(10m, 10m).ShouldBe("100");
    }

    [Fact]
    public void UsedPercent_NonPositiveLimit_IsFull()
    {
        QuotaWarningNotifyHandler.UsedPercent(0m, 0m).ShouldBe("100");
        QuotaWarningNotifyHandler.UsedPercent(5m, 0m).ShouldBe("100");
        QuotaWarningNotifyHandler.UsedPercent(5m, -1m).ShouldBe("100");
    }
}
