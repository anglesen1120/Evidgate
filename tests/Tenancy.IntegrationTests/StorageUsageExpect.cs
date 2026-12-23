namespace Tenancy.IntegrationTests;

/// <summary>Hand-computed row shapes the storage usage tests share, so the literals exist once.</summary>
internal static class StorageUsageExpect
{
    internal static DateTimeOffset Utc(int month, int day, int hour = 0, int minute = 0) =>
        new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    internal static DailyRow Day(
        int month,
        int day,
        long bytes,
        int objects,
        decimal byteSeconds,
        decimal gbMonth,
        int failures = 0) =>
        new(
            new DateOnly(2026, month, day),
            bytes,
            objects,
            byteSeconds,
            gbMonth,
            EgressBytes: null,
            EgressReason: "unavailable",
            Failures: failures);

    internal static DailyRow ZeroDay(int month, int day) => Day(month, day, 0, 0, 0m, 0m);

    internal static LedgerRow Ledger(Guid org, Guid project, int month, int day, decimal quantity, string period) =>
        new(
            $"storage:{org:D}:{project:D}:2026-{month:00}-{day:00}:artifact_gb_month",
            project,
            "artifact_gb_month",
            quantity,
            "gb_month",
            period,
            OriginalPeriod: string.Empty,
            OccurredAt: Utc(month, day));

    /// <summary>One ready 1 GB artifact created at 2026-02-27T00:00Z, held through the whole window.</summary>
    internal static DailyRow[] OneGigabyteDailyWindow() =>
    [
        ZeroDay(2, 24),
        ZeroDay(2, 25),
        ZeroDay(2, 26),
        Day(2, 27, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
        Day(2, 28, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285715m),
        Day(3, 1, 1_000_000_000, 1, 86_400_000_000_000m, 0.032258064516m),
        Day(3, 2, 1_000_000_000, 1, 86_400_000_000_000m, 0.032258064516m),
    ];

    /// <summary>The ledger rows of <see cref="OneGigabyteDailyWindow"/>: the positive days only.</summary>
    internal static LedgerRow[] OneGigabyteLedger(Guid org, Guid project) =>
    [
        Ledger(org, project, 2, 27, 0.035714285714m, "2026-02"),
        Ledger(org, project, 2, 28, 0.035714285715m, "2026-02"),
        Ledger(org, project, 3, 1, 0.032258064516m, "2026-03"),
        Ledger(org, project, 3, 2, 0.032258064516m, "2026-03"),
    ];
}
