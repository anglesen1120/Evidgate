using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The platform's daily ceiling as one transaction sees it. The database holds the counter and does the check-and-add;
/// this only states the ceiling before a reserve or settlement and reads whether that entry claimed the day's alert.
/// </summary>
internal sealed class AiSpendCap(ITenantDb db)
{
    /// <summary>The share of the ceiling that alerts, as the entry trigger applies it.</summary>
    internal const int AlertPercent = 80;

    private const string Arm = "select set_config('evidgate.ai_spend_cap_micro', @cap, true)";

    private const string Claimed = "select current_setting('evidgate.ai_spend_alert', true)";

    /// <summary>States the ceiling to the open transaction, for the entries appended after it.</summary>
    /// <param name="capMicro">The ceiling the call was admitted with.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task ArmAsync(long capMicro, CancellationToken cancellationToken) =>
        db.ScalarAsync<string>(Arm, new { cap = capMicro.ToString(CultureInfo.InvariantCulture) }, cancellationToken);

    /// <summary>
    /// The alert this transaction claimed, or null. At most one entry per UTC day claims it; deliver it only after the
    /// transaction committed.
    /// </summary>
    internal async Task<SpendThresholdAlert?> ClaimedAlertAsync(long capMicro, CancellationToken cancellationToken)
    {
        var claimed = await db.ScalarAsync<string>(Claimed, null, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(claimed))
        {
            return null;
        }

        var parts = claimed.Split(' ');
        return new SpendThresholdAlert(
            DateOnly.ParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture),
            long.Parse(parts[1], CultureInfo.InvariantCulture),
            capMicro,
            AlertPercent);
    }
}
