using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>The one derivation of an imported identity's stored key, used by report ingest and by manual registration.</summary>
internal static class CaseImportKey
{
    /// <summary>
    /// The stored suite and the hash of (producer, suite, name). The three stay separate array members, so no
    /// concatenation of one pair can equal another's.
    /// </summary>
    internal static (string SuiteKey, string NameHash) Of(string producerId, string suiteKey, string name)
    {
        var suite = suiteKey.Trim();
        return (suite, CanonicalHash.Compute(JsonSerializer.Serialize(new[] { producerId, suite, name.Trim() })));
    }
}

/// <summary>Records the identities a report could not attribute, in one statement inside the caller's transaction.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
internal sealed class CaseImportRegistry(ITenantDb db) : ICaseImportRegistry
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public async ValueTask<int> RecordObservedAsync(
        Guid projectId,
        Guid runId,
        string producerId,
        IReadOnlyCollection<ObservedCaseIdentity> identities,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(producerId);
        ArgumentNullException.ThrowIfNull(identities);

        var rows = new Dictionary<(string SuiteKey, string NameHash), NewIdentity>();
        var unstorable = 0;
        foreach (var identity in identities)
        {
            if (!CaseImportLimits.IsStorable(identity.SuiteKey, identity.Name))
            {
                unstorable++;
                continue;
            }

            var (suite, hash) = CaseImportKey.Of(producerId, identity.SuiteKey, identity.Name);
            rows.TryAdd((suite, hash), new NewIdentity(Guid.CreateVersion7(), suite, hash, identity.Name));
        }

        if (rows.Count == 0)
        {
            return unstorable;
        }

        var dropped = await db.ScalarAsync<int>(
            CaseImportSql.RecordObserved,
            new
            {
                project_id = projectId,
                producer_id = producerId,
                run_id = runId,
                per_report = CaseImportLimits.MaxNewPerReport,
                pending_bound = CaseImportLimits.MaxPendingPerProject,
                rows = JsonSerializer.Serialize(rows.Values, Snake),
            },
            cancellationToken).ConfigureAwait(false);

        return unstorable + dropped;
    }

    private sealed record NewIdentity(Guid Id, string SuiteKey, string NameHash, string DisplayName);
}
