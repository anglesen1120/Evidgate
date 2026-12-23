namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// The body of <c>POST /v1/runs/{r}/rerun</c> (05.5.1 §5): one member, <c>rerun_scope</c> (the host's
/// <c>SnakeCaseLower</c> policy). <c>full</c> reruns the parent's whole manifest and <c>failed_subset</c> selects
/// the parent's failed planned executions on the server; no client key list is accepted. The type documents the
/// wire shape for the served OpenAPI document and is declared on the route with <c>Accepts</c>; the rerun handler
/// parses the raw body itself, so this record is never deserialized.
/// </summary>
/// <param name="RerunScope"><c>full</c> or <c>failed_subset</c>; another value, a missing member or an unknown member is 422 <c>invalid_scope</c>.</param>
public sealed record RerunRunRequest(string RerunScope);

/// <summary>The 201 body of <c>POST /v1/runs/{r}/rerun</c> (05.5.1 §5): the new queued run and the link to its parent.</summary>
/// <param name="RunId">The created rerun.</param>
/// <param name="ParentRunId">The run it was created from.</param>
/// <param name="RerunScope"><c>full</c> or <c>failed_subset</c>, as stored.</param>
/// <param name="State">Its state; <c>queued</c> because the producer slots commit in the same transaction.</param>
/// <param name="UnverifiedRef">The parent's <c>unverified_ref</c>, copied with its identity.</param>
/// <param name="Config">
/// This run's <c>config.v1</c> document, built from the project's current capture options when the rerun was created,
/// written into the body byte for byte; a replayed Idempotency-Key answers the first document.
/// </param>
public sealed record RunRerunCreated(
    Guid RunId,
    Guid ParentRunId,
    string RerunScope,
    string State,
    bool UnverifiedRef,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [property: System.Text.Json.Serialization.JsonConverter(typeof(RawJsonTextConverter))]
    string? Config = null);
