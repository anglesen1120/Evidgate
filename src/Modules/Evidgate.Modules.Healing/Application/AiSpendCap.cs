using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The platform's daily ceiling as one reserving transaction sees it. The database holds the counter and does the
/// check-and-add; this only states the ceiling before the reserve and reads whether the reserve claimed the day's alert.
/// </summary>
internal sealed class AiSpendCap(ITenantDb db, IOptions<HealingProviderOptions> options)
{
    /// <summary>The share of the ceiling that alerts, as the reserve trigger applies it.</summary>
    internal const int AlertPercent = 80;

    private const string Arm = "select set_config('evidgate.ai_spend_cap_micro', @cap, true)";

    private const string Claimed = "select current_setting('evidgate.ai_spend_alert', true)";

    /// <summary>
    /// The ceiling in force: the configured one, none for an adapter that spends nothing, and zero (refuse every
    /// reserve) for a real provider that has none, so a composition that skipped the boot validator spends nothing.
    /// </summary>
    private long? Cap => options.Value.GlobalDailyCap
        ?? (options.Value.Kind == HealingProviderKind.Http ? 0 : null);

    /// <summary>States the ceiling to the open transaction; a reserve made after it is checked against it.</summary>
    internal Task ArmAsync(CancellationToken cancellationToken) =>
        db.ScalarAsync<string>(
            Arm,
            new { cap = Cap?.ToString(CultureInfo.InvariantCulture) ?? string.Empty },
            cancellationToken);

    /// <summary>
    /// The alert this transaction claimed, or null. At most one reserve per UTC day claims it; deliver it only after the
    /// transaction committed.
    /// </summary>
    internal async Task<SpendThresholdAlert?> ClaimedAlertAsync(CancellationToken cancellationToken)
    {
        var claimed = await db.ScalarAsync<string>(Claimed, null, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(claimed) || Cap is not { } cap)
        {
            return null;
        }

        var parts = claimed.Split(' ');
        return new SpendThresholdAlert(
            DateOnly.ParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture),
            long.Parse(parts[1], CultureInfo.InvariantCulture),
            cap,
            AlertPercent);
    }
}
