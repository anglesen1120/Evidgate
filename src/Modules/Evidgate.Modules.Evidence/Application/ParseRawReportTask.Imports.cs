using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Junit;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The imported identities of one report: what it named that the plan did not, recorded in the transaction that stores
/// the parse result; what the run says is unchanged. Their keys are hashed inside that transaction, bounded by
/// <see cref="CaseImportLimits.MaxObservedPerReport"/>.
/// </summary>
internal sealed partial class ParseRawReportHandler
{
    /// <summary>
    /// Records the unmapped identities and returns the report's row, which says how many were not recorded. Runs before
    /// that row is inserted, so a rolled-back attempt records nothing either. A report whose row is already stored
    /// records nothing: a replay would otherwise add the identities the first attempt's cap left out.
    /// </summary>
    private async Task<RawReportDraft> RecordUnmappedAsync(
        Guid orgId,
        Guid projectId,
        ParseRawReportPayload payload,
        UnmappedIdentities unmapped,
        RawReportDraft report,
        CancellationToken cancellationToken)
    {
        if (unmapped.IsEmpty
            || await StoredOutcomeAsync(orgId, payload.ArtifactId, report, cancellationToken).ConfigureAwait(false) is not null)
        {
            return report;
        }

        var dropped = unmapped.Dropped;
        if (unmapped.Identities.Count > 0)
        {
            await using var services = scopeFactory.CreateAsyncScope();
            var registry = services.ServiceProvider.GetRequiredService<ICaseImportRegistry>();
            dropped += await registry
                .RecordObservedAsync(projectId, payload.RunId, payload.StoredProducerKind, unmapped.Identities, cancellationToken)
                .ConfigureAwait(false);
        }

        if (dropped == 0)
        {
            return report;
        }

        return report with
        {
            Discrepancies = [.. report.Discrepancies, new ReportedDiscrepancy(JUnitDiscrepancies.IdentityDropped, dropped)],
        };
    }
}
