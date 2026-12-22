using System.Globalization;

namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>
/// The half-open G1 measurement window <c>[Start, End)</c> in UTC dates: <see cref="End"/> is the Monday
/// 00:00 UTC of the current ISO week and <see cref="Start"/> is 52 weeks before it.
/// </summary>
/// <param name="Start">First UTC day included in the window (a Monday).</param>
/// <param name="End">First UTC day excluded from the window (the current ISO week's Monday).</param>
internal sealed record GateMetricWindow(DateOnly Start, DateOnly End)
{
    /// <summary>The window's start instant at 00:00 UTC.</summary>
    public DateTimeOffset StartUtc => new(Start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    /// <summary>The window's exclusive end instant at 00:00 UTC.</summary>
    public DateTimeOffset EndUtc => new(End.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    /// <summary>Full calendar weeks in the window.</summary>
    public int Weeks => (End.DayNumber - Start.DayNumber) / 7;

    /// <summary>True when <paramref name="day"/> falls inside the half-open window.</summary>
    public bool Contains(DateOnly day) => day >= Start && day < End;

    /// <summary>
    /// The window ending at the Monday 00:00 UTC of the ISO week containing <paramref name="nowUtc"/>.
    /// A Monday at exactly 00:00 UTC is the start of a new week, so the previous week is already closed.
    /// </summary>
    public static GateMetricWindow For(DateTimeOffset nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var weeksSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var end = today.AddDays(-weeksSinceMonday);
        var start = end.AddDays(-7 * GateMetricSweeps.LookbackWeeks);
        return new GateMetricWindow(start, end);
    }

    /// <summary>The Monday (week start) of the ISO week containing <paramref name="day"/>.</summary>
    public static DateOnly WeekStart(DateOnly day) =>
        day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>A stable ISO-week key: <c>yyyymmdd</c> of that week's Monday.</summary>
    public static int IsoWeekKey(DateOnly day) =>
        int.Parse(WeekStart(day).ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
