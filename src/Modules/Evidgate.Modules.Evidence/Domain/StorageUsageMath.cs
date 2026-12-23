using System.Globalization;

namespace Evidgate.Modules.Evidence.Domain;

/// <summary>
/// The arithmetic of the daily storage roll-up: which closed days a run measures, what one day adds to the month's
/// GB-month total, and the billing key of that one day. Pure, so every figure here is checked without a database.
/// </summary>
internal static class StorageUsageMath
{
    /// <summary>Closed days a run looks back over; a day older than this is never measured.</summary>
    public const int CatchUpDays = 7;

    /// <summary>The ledger unit of one day's quantity.</summary>
    public const string Unit = "gb_month";

    /// <summary>The billing price list counts decimal gigabytes: 10^9 bytes.</summary>
    public const decimal BytesPerGb = 1_000_000_000m;

    /// <summary>Decimal places the cumulative GB-month figure is rounded to before a day's share is taken from it.</summary>
    public const int QuantityDecimals = 12;

    private const decimal SecondsPerDay = 86_400m;

    /// <summary>
    /// The closed UTC days to measure, oldest first: the <see cref="CatchUpDays"/> before the day <paramref name="now"/>
    /// falls on. Today and later are never in it, because their artifacts can still change.
    /// </summary>
    /// <param name="now">The clock's instant.</param>
    public static IReadOnlyList<DateOnly> Window(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var days = new List<DateOnly>(CatchUpDays);
        for (var back = CatchUpDays; back >= 1; back--)
        {
            days.Add(today.AddDays(-back));
        }

        return days;
    }

    /// <summary>
    /// What one day adds to its month's GB-month total: the month's cumulative figure through this day, rounded, less
    /// the same figure through the day before. Differences of one rounded cumulative sum telescope, so the days of a
    /// month add up to exactly the month's total (a whole month of 1 GB is exactly 1 for 28, 30 and 31 days).
    /// Days must be taken oldest first within a month so that <paramref name="priorByteSeconds"/> holds every earlier day.
    /// </summary>
    /// <param name="priorByteSeconds">Byte-seconds of the earlier days of the same month and project.</param>
    /// <param name="dayByteSeconds">Byte-seconds of this day.</param>
    /// <param name="daysInMonth">Days in the day's UTC month.</param>
    public static decimal GbMonth(decimal priorByteSeconds, decimal dayByteSeconds, int daysInMonth)
    {
        var byteSecondsPerGbMonth = BytesPerGb * SecondsPerDay * daysInMonth;
        return Cumulative(priorByteSeconds + dayByteSeconds, byteSecondsPerGbMonth)
            - Cumulative(priorByteSeconds, byteSecondsPerGbMonth);
    }

    /// <summary>The billing key of one project's day: the day is part of it, so each day is its own ledger fact.</summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="day">The measured UTC day.</param>
    public static string BillingKey(Guid orgId, Guid projectId, DateOnly day) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"storage:{orgId:D}:{projectId:D}:{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:artifact_gb_month");

    /// <summary>The billing period of a day: its UTC month.</summary>
    /// <param name="day">The measured UTC day.</param>
    public static string Period(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static decimal Cumulative(decimal byteSeconds, decimal byteSecondsPerGbMonth) =>
        Math.Round(byteSeconds / byteSecondsPerGbMonth, QuantityDecimals, MidpointRounding.AwayFromZero);
}
