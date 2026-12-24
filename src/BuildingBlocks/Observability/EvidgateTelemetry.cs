using System.Diagnostics;
using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability.Correlation;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// Hosts subscribe to this <see cref="ActivitySource"/> and <see cref="Meter"/> so both entry points
/// use one telemetry vocabulary. The <c>evidgate.module</c> tag identifies the modules a trace crosses.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Name of the single application activity source (00 §5.7, plan 10).</summary>
    public const string ActivitySourceName = "Evidgate";

    /// <summary>Name of the single application meter.</summary>
    public const string MeterName = "Evidgate";

    /// <summary>Span/metric tag naming the module a unit of work belongs to (00 §5.1 names).</summary>
    public const string ModuleTag = "evidgate.module";

    /// <summary>Span tag naming the module operation, e.g. <c>FinalizeShard</c>.</summary>
    public const string OperationTag = "evidgate.operation";

    /// <summary>Span tag carrying the 00 §9.1 request id.</summary>
    public const string RequestIdTag = "evidgate.request_id";

    /// <summary>Span tag carrying the producer id a batch's events declare.</summary>
    public const string ProducerIdTag = "evidgate.producer_id";

    /// <summary>Span tag carrying how many events the parsed batch holds.</summary>
    public const string EventCountTag = "evidgate.event_count";

    /// <summary>Counter of module operations, tagged by <see cref="ModuleTag"/>.</summary>
    public const string ModuleOperationCounterName = "evidgate.module.operations";

    /// <summary>Counter of manifests refused at upload, tagged by reason (05.1.1 §11).</summary>
    public const string ManifestRejectedMetricName = "evidgate_manifest_rejected_total";

    /// <summary>Counter of adapter capabilities refused at first send, tagged by code and protocol-major bucket (04.7.1-T2).</summary>
    public const string AdapterCapabilityRejectedMetricName = "evidgate_adapter_capability_rejected_total";

    /// <summary>Counter of event batches refused by a transport or decode cap, tagged by reason.</summary>
    public const string IngestBatchRejectedMetricName = "evidgate_ingest_batch_rejected_total";

    /// <summary>
    /// Counter of ingestion requests refused by one published cap, tagged by the cap name only
    /// (<c>manifest_bytes</c>, <c>manifest_executions</c>, <c>manifest_variants</c>, <c>report_cases</c>,
    /// <c>report_bytes</c>, <c>run_body_bytes</c>). Never labelled with a value, an id or a body.
    /// </summary>
    public const string IngestCapExceededMetricName = "evidgate_ingest_cap_exceeded_total";

    /// <summary>Counter of case attempts written inside a caller's tenant transaction, tagged by normalised status (05.3.3-T2.1).</summary>
    public const string CaseAttemptWrittenMetricName = "evidgate_case_attempt_written_total";

    /// <summary>Counter of dependant case attempts marked <c>blocked</c> because their setup failed (05.3.3-T2.2).</summary>
    public const string CaseAttemptBlockedBySetupMetricName = "evidgate_case_attempt_blocked_by_setup_total";

    /// <summary>Counter of finalize requests refused because the producer slot is bound to another identity (05.3.2-T1, the T9 abuse signal).</summary>
    public const string FinalizeProducerSlotTakenMetricName = "evidgate_finalize_producer_slot_taken_total";

    /// <summary>Counter of repeat finalizes whose declared values disagree with the stored declaration (05.3.2-T1, the T68/D3 signal).</summary>
    public const string FinalizeDeclarationMismatchMetricName = "evidgate_finalize_declaration_mismatch_total";

    /// <summary>Counter of shards whose first close stored <c>stopped_by = shard_timeout</c> (migration 0195).</summary>
    public const string ShardTimeoutMetricName = "shard_timeout_total";


    /// <summary>Histogram of pipeline-handler durations in milliseconds (01.4.2-T4.1, the C2 telemetry stage).</summary>
    public const string PipelineDurationMetricName = "evidgate.pipeline.duration";

    /// <summary>Span tag naming the message type a pipeline span ran (e.g. <c>FinalizeShard</c>).</summary>
    public const string PipelineMessageTag = "evidgate.message";

    /// <summary>Span tag carrying the thrown exception's type on a failed pipeline run (OTel <c>error.type</c>).</summary>
    public const string PipelineErrorTag = "error.type";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    private static readonly Counter<long> ModuleOperations = EvidgateMeter.Instance.CreateCounter<long>(
        ModuleOperationCounterName,
        unit: "{operation}",
        description: "Module operations started, tagged by evidgate.module.");

    private static readonly Counter<long> ManifestRejections = EvidgateMeter.Instance.CreateCounter<long>(
        ManifestRejectedMetricName,
        unit: "{manifest}",
        description: "Manifests refused at upload, by reason (05.1.1). Never labelled with a manifest value, case name or hash.");

    private static readonly Counter<long> AdapterCapabilityRejections = EvidgateMeter.Instance.CreateCounter<long>(
        AdapterCapabilityRejectedMetricName,
        unit: "{capability}",
        description: "Adapter capabilities refused at first send, by code and protocol-major bucket (04.7.1). Never labelled with a document value, adapter name or hash.");

    private static readonly Counter<long> IngestBatchRejections = EvidgateMeter.Instance.CreateCounter<long>(
        IngestBatchRejectedMetricName,
        unit: "{batch}",
        description: "Event batches refused by a transport or decode cap, by reason (04.1.1). Never labelled with a body, an event id or any request value.");

    private static readonly Counter<long> IngestCapExceeded = EvidgateMeter.Instance.CreateCounter<long>(
        IngestCapExceededMetricName,
        unit: "{request}",
        description: "Ingestion requests refused by one published cap, by cap name. Never labelled with a value, an id or a body.");

    private static readonly Counter<long> CaseAttemptsWritten = EvidgateMeter.Instance.CreateCounter<long>(
        CaseAttemptWrittenMetricName,
        unit: "{attempt}",
        description: "Case attempts written inside a caller's tenant transaction, by normalised status (05.3.3). Never labelled with a raw status, case name or execution key.");

    private static readonly Counter<long> CaseAttemptsBlockedBySetup = EvidgateMeter.Instance.CreateCounter<long>(
        CaseAttemptBlockedBySetupMetricName,
        unit: "{attempt}",
        description: "Dependant case attempts marked blocked because their setup failed (05.3.3-T2.2). No labels.");

    private static readonly Counter<long> FinalizeProducerSlotTaken = EvidgateMeter.Instance.CreateCounter<long>(
        FinalizeProducerSlotTakenMetricName,
        unit: "{request}",
        description: "Finalize requests refused with producer_slot_taken (05.3.2-T1, T9). No labels: never a token, a producer id or a run id.");

    private static readonly Counter<long> FinalizeDeclarationMismatch = EvidgateMeter.Instance.CreateCounter<long>(
        FinalizeDeclarationMismatchMetricName,
        unit: "{request}",
        description: "Repeat finalizes whose declared values disagree with the stored declaration (05.3.2-T1, T68/D3). No labels.");

    private static readonly Counter<long> ShardTimeouts = EvidgateMeter.Instance.CreateCounter<long>(
        ShardTimeoutMetricName,
        unit: "{shard}",
        description: "Shards whose first close stored stopped_by = shard_timeout. No labels: never an org, run or shard id.");


    private static readonly Histogram<double> PipelineDurations = EvidgateMeter.Instance.CreateHistogram<double>(
        PipelineDurationMetricName,
        unit: "ms",
        description: "C2 pipeline handler duration by message type.");

    /// <summary>
    /// Starts the span for one module operation, tagged with the module name
    /// (AC6). Returns null when nothing listens, so callers use
    /// <c>using var activity = …</c> unconditionally.
    /// </summary>
    public static Activity? StartModuleActivity(string module, string operation)
    {
        // The ambient activity is read before the new span starts: a child inherits the
        // parent's baggage but none of its tags (10.3.1-T1.2, AC1).
        var parent = Activity.Current;
        var activity = Source.StartActivity(operation, ActivityKind.Internal);
        activity?.SetTag(ModuleTag, module);
        activity?.SetTag(OperationTag, operation);
        EvidgateCorrelationExtensions.ApplyAmbient(activity, parent);

        ModuleOperations.Add(1, new KeyValuePair<string, object?>(ModuleTag, module));

        return activity;
    }

    /// <summary>
    /// Starts the span for one pipeline message (01.4.2-T4.1): tagged with the
    /// message type but NOT with <see cref="ModuleTag"/> — the pipeline is not a
    /// module, so the per-module tag vocabulary stays accurate. Returns null when
    /// nothing listens.
    /// </summary>
    public static Activity? StartPipelineActivity(string message)
    {
        var parent = Activity.Current;
        var activity = Source.StartActivity(message, ActivityKind.Internal);
        activity?.SetTag(PipelineMessageTag, message);
        EvidgateCorrelationExtensions.ApplyAmbient(activity, parent);

        return activity;
    }

    /// <summary>Counts one manifest refused for <paramref name="reason"/> (a closed vocabulary: <c>schema</c>, <c>unknown_case_revision</c>, …).</summary>
    /// <param name="reason">The reason token; never a value from the manifest.</param>
    public static void RecordManifestRejected(string reason) =>
        ManifestRejections.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <summary>Span tag carrying the cap that refused an ingestion request, e.g. <c>manifest_bytes</c>.</summary>
    public const string IngestCapTag = "ingest.cap";

    /// <summary>Counts one ingestion request refused by <paramref name="cap"/> and tags its trace, so a refusal shows in both.</summary>
    /// <param name="cap">One of the closed cap names; never a value from the request.</param>
    public static void RecordIngestCapExceeded(string cap)
    {
        // A name outside the closed set collapses to "other" so a refusal path never throws and the label stays bounded.
        cap = IsCapName(cap) ? cap : "other";

        IngestCapExceeded.Add(1, new KeyValuePair<string, object?>("cap", cap));
        Activity.Current?.SetTag(IngestCapTag, cap);
    }

    private static bool IsCapName(string cap) =>
        cap is "manifest_bytes" or "manifest_executions" or "manifest_variants" or "report_cases" or "report_bytes" or "run_body_bytes";

    /// <summary>
    /// Counts one adapter capability refused at first send (04.7.1-T2), tagged by the
    /// rejection <paramref name="code"/> and a bounded protocol-major bucket.
    /// </summary>
    /// <param name="code">The <c>ApiErrorCode</c> token: <c>capability_invalid</c>, <c>unsupported_protocol_major</c> or <c>capability_conflict</c>; never a document value.</param>
    /// <param name="protocolMajor">The adapter's declared major, bucketed to <c>1</c>–<c>8</c> or <c>other</c>; <c>null</c> when the document carried none.</param>
    public static void RecordAdapterCapabilityRejected(string code, int? protocolMajor) =>
        AdapterCapabilityRejections.Add(
            1,
            new KeyValuePair<string, object?>("code", code),
            new KeyValuePair<string, object?>("protocol_major", ProtocolMajorBucket(protocolMajor)));

    /// <summary>
    /// Counts one event batch refused before it was written, tagged by <paramref name="reason"/> from
    /// the closed vocabulary only — never a body, an event id or any request value.
    /// </summary>
    /// <remarks>
    /// The anonymous and the tenant-less refusal of the events route share the <c>unauthenticated</c> reason, so the
    /// counter cannot tell them apart.
    /// </remarks>
    /// <param name="reason">One of <c>body_too_large</c>, <c>event_count</c>, <c>expanded_too_large</c>, <c>ratio_exceeded</c>, <c>encoding_unsupported</c>, <c>gzip_invalid</c>, <c>rate_limited</c>, <c>quota_exceeded</c>, <c>event_invalid</c>, <c>forbidden</c>, <c>run_closed</c>, <c>not_found</c>, <c>unauthenticated</c> or <c>other</c>.</param>
    public static void RecordIngestBatchRejected(string reason) =>
        IngestBatchRejections.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <summary>
    /// Counts <paramref name="count"/> case attempts written inside the caller's tenant transaction, by
    /// <paramref name="normalizedStatus"/> (05.3.3-T2.1 step 6). The label is the closed normalised vocabulary only —
    /// never a raw status, case name or execution key — and the count is a write count: a later rollback of the
    /// caller's transaction is not subtracted.
    /// </summary>
    /// <param name="normalizedStatus">One of the six normalised statuses; never a raw producer value.</param>
    /// <param name="count">The rows written; zero or less is a no-op.</param>
    public static void RecordCaseAttemptWritten(string normalizedStatus, long count)
    {
        if (count <= 0)
        {
            return;
        }

        CaseAttemptsWritten.Add(count, new KeyValuePair<string, object?>("normalized_status", normalizedStatus));
    }

    /// <summary>
    /// Counts <paramref name="count"/> dependant attempts marked <c>blocked</c> because their setup failed
    /// (05.3.3-T2.2 step d). No labels.
    /// </summary>
    /// <param name="count">The rows written; zero or less is a no-op.</param>
    public static void RecordCaseAttemptBlockedBySetup(long count)
    {
        if (count <= 0)
        {
            return;
        }

        CaseAttemptsBlockedBySetup.Add(count);
    }

    /// <summary>
    /// Counts one finalize request refused because the producer slot is bound to another identity (05.3.2-T1, the T9
    /// abuse signal the plan §11 names). No labels: the request's token, run id and producer id are never recorded.
    /// </summary>
    public static void RecordFinalizeProducerSlotTaken() => FinalizeProducerSlotTaken.Add(1);

    /// <summary>
    /// Counts one repeat finalize whose declared values disagree with the values the first close stored (05.3.2-T1;
    /// the stored declaration stays authoritative — D3/Q1). No labels; the values themselves are never recorded.
    /// </summary>
    public static void RecordFinalizeDeclarationMismatch() => FinalizeDeclarationMismatch.Add(1);

    /// <summary>
    /// Counts one shard whose first close stored <c>stopped_by = shard_timeout</c>. No labels: the org, the run and the
    /// shard are never recorded; the count is per deployment.
    /// </summary>
    public static void RecordShardTimeout() => ShardTimeouts.Add(1);

    /// <summary>Bounds the protocol-major label to <c>1</c>–<c>8</c> (the majors a v1 server can see) or <c>other</c>, so the tag stays low-cardinality.</summary>
    private static string ProtocolMajorBucket(int? protocolMajor) => protocolMajor switch
    {
        1 => "1",
        2 => "2",
        3 => "3",
        4 => "4",
        5 => "5",
        6 => "6",
        7 => "7",
        8 => "8",
        _ => "other",
    };

    /// <summary>
    /// Records the handler duration of one pipeline message, tagged with the
    /// message type and whether it failed, so 10's dashboards split the two.
    /// </summary>
    public static void RecordPipelineDuration(string message, TimeSpan duration, bool error)
    {
        PipelineDurations.Record(
            duration.TotalMilliseconds,
            new KeyValuePair<string, object?>(PipelineMessageTag, message),
            new KeyValuePair<string, object?>("error", error));
    }
}
