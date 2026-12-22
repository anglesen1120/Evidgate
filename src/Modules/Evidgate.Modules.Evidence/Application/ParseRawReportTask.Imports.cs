using System.Text.Json;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Junit;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The imported identities of one report: what it named that the plan did not, recorded in the transaction that stores
/// the parse result. A replay meets the same keys and adds nothing; what the run says is unchanged.
/// </summary>
internal sealed partial class ParseRawReportHandler
{
    /// <summary>
    /// Records the unmapped identities and returns the report's row, which says how many were not recorded. Runs before
    /// that row is inserted, so a rolled-back attempt records nothing either.
    /// </summary>
    private async Task<RawReportDraft> RecordUnmappedAsync(
        Guid projectId,
        ParseRawReportPayload payload,
        UnmappedIdentities unmapped,
        RawReportDraft report,
        CancellationToken cancellationToken)
    {
        if (unmapped.IsEmpty)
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

        var codes = JsonSerializer.Deserialize<List<ReportedDiscrepancy>>(report.Discrepancies) ?? [];
        codes.Add(new ReportedDiscrepancy(JUnitDiscrepancies.IdentityDropped, dropped));
        return report with { Discrepancies = JsonSerializer.Serialize(codes) };
    }
}
