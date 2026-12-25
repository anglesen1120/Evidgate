using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// The one derivation of a run's planned executions from a manifest document: case ids through Catalog, variant
/// hashes through Catalog's normaliser (computed once per distinct params object), the server-side
/// <c>execution_key</c> over the case's <c>annotation_id</c> (the id the reporter reads from the test file), and the
/// shard id from the shard plan's 1-based ordinal. Any
/// unresolved case revision or variant, or a duplicate execution key, is a refusal before any write.
/// </summary>
internal static class RunPlanDeriver
{
    internal static async ValueTask<(PlannedSet? Planned, Error? Refusal)> DeriveAsync(
        ICatalogContracts catalog,
        Guid projectId,
        string manifestDocument,
        IngestionLimits limits,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(manifestDocument);
        var root = document.RootElement;
        var planned = root.GetProperty("planned_executions");
        var shards = root.GetProperty("shard_plan").GetProperty("shards");

        // The counts are read from the stored document before any list is allocated for them: an over-cap
        // manifest costs one property read and creates nothing, however large the document is.
        var count = planned.GetArrayLength();
        if (count > limits.MaxManifestExecutions)
        {
            return (null, CapExceeded("manifest_executions", limits.MaxManifestExecutions, count));
        }

        var variants = root.GetProperty("matrix").GetProperty("variants").GetArrayLength();
        if (variants > limits.MaxManifestVariants)
        {
            return (null, CapExceeded("manifest_variants", limits.MaxManifestVariants, variants));
        }
        var caseRevisionIds = new List<Guid>(count);
        var variantParams = new List<JsonElement>(count);
        var targetEnvs = new List<string>(count);
        var shardIds = new List<string>(count);

        var ranges = new List<(int From, int To, int Ordinal)>(shards.GetArrayLength());
        var ordinal = 0;
        foreach (var shard in shards.EnumerateArray())
        {
            ordinal++;
            ranges.Add((shard.GetProperty("from_index").GetInt32(), shard.GetProperty("to_index").GetInt32(), ordinal));
        }

        var index = 0;
        foreach (var execution in planned.EnumerateArray())
        {
            caseRevisionIds.Add(execution.GetProperty("case_revision_id").GetGuid());
            variantParams.Add(execution.GetProperty("variant").GetProperty("params"));
            targetEnvs.Add(execution.GetProperty("target_env").GetString()!);
            shardIds.Add(ShardFor(ranges, index));
            index++;
        }

        var caseIds = await catalog.GetCaseIdsAsync(projectId, caseRevisionIds, cancellationToken).ConfigureAwait(false);
        var hashes = catalog.NormalizeVariantHashes(variantParams);

        var rows = new List<PlannedRow>(count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var plannedCases = new HashSet<Guid>();

        for (var i = 0; i < count; i++)
        {
            if (!caseIds.TryGetValue(caseRevisionIds[i], out var testCase))
            {
                return (null, ManifestInvalidError(
                    [new ErrorDetail($"/planned_executions/{i}/case_revision_id", CreateRunCommandHandler.UnknownCaseRevision, i)]));
            }

            if (hashes[i] is not { } variantHash)
            {
                return (null, ManifestInvalidError(
                    [new ErrorDetail($"/planned_executions/{i}/variant/params", CreateRunCommandHandler.InvalidVariant, i)]));
            }

            var key = ExecutionKey.Compute(testCase.AnnotationId, variantHash, targetEnvs[i]);
            if (!seen.Add(key))
            {
                return (null, OrchestratorErrors.ExecutionKeyConflict(
                    [new ErrorDetail($"/planned_executions/{i}", ApiErrorCode.ExecutionKeyConflict, i)]));
            }

            plannedCases.Add(testCase.CaseId);
            rows.Add(new PlannedRow(Guid.CreateVersion7(), key, caseRevisionIds[i], variantHash, targetEnvs[i], shardIds[i]));
        }

        return (new PlannedSet(JsonSerializer.Serialize(rows), rows.Count, ranges.Count, plannedCases), null);
    }

    /// <summary>The shard id of the planned execution at <paramref name="index"/>: <c>shard-&lt;1-based ordinal&gt;</c> (T54).</summary>
    private static string ShardFor(List<(int From, int To, int Ordinal)> ranges, int index)
    {
        foreach (var range in ranges)
        {
            if (index >= range.From && index < range.To)
            {
                return $"shard-{range.Ordinal}";
            }
        }

        // The manifest verifier guarantees the shards partition [0, count), so this is unreachable for a verified manifest.
        throw new InvalidOperationException($"planned execution {index} is not inside any shard of the manifest");
    }

    /// <summary>The 422 a manifest over one published cap earns: the cap name, its limit and the declared count.</summary>
    private static Error CapExceeded(string cap, long limit, long actual)
    {
        EvidgateTelemetry.RecordIngestCapExceeded(cap);

        return Error.Unprocessable(
            ApiErrorCode.CapExceeded,
            string.Create(CultureInfo.InvariantCulture, $"the manifest exceeds the {cap} limit"),
            [new ErrorDetail(cap, ApiErrorCode.CapExceeded, Limit: limit, Actual: actual)]);
    }

    private static Error ManifestInvalidError(IReadOnlyList<ErrorDetail> details) =>
        OrchestratorErrors.ManifestInvalid("the manifest cannot be used to create a run", details);

    /// <summary>One planned execution as the <c>jsonb_to_recordset</c> batch reads it (the wire names are the column names).</summary>
    private sealed record PlannedRow(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("execution_key")] string ExecutionKey,
        [property: JsonPropertyName("case_revision_id")] Guid CaseRevisionId,
        [property: JsonPropertyName("variant_hash")] string VariantHash,
        [property: JsonPropertyName("target_env")] string TargetEnv,
        [property: JsonPropertyName("shard_id")] string ShardId);
}

/// <summary>
/// The one <c>jsonb</c> batch parameter of the planned-execution insert with its row count, the shard count for the slot
/// registration and the distinct catalogue cases planned.
/// </summary>
internal sealed record PlannedSet(string RowsJson, int ExecutionCount, int ShardCount, IReadOnlyCollection<Guid> CaseIds);
