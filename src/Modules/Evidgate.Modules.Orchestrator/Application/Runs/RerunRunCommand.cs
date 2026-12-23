using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// <c>POST /v1/runs/{r}/rerun</c> (05.5.1): one raw-body request to create a rerun of a visible parent run.
/// </summary>
/// <param name="ParentRunId">The run in the path; the rerun is linked to it and its key is scoped by this id.</param>
/// <param name="Body">The raw capped body carrying only <c>rerun_scope</c>.</param>
/// <param name="IdempotencyKey">The caller's <c>Idempotency-Key</c>; the pipeline claims it for <c>run:rerun</c>.</param>
internal sealed record RerunRunCommand(
    Guid ParentRunId,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey) : ICommand<Result<RunRerunOutcome>>, IIdempotentCommand
{
    /// <summary>The stable operation the key is claimed for.</summary>
    string IIdempotentCommand.Operation => "run:rerun";

    /// <summary>
    /// The request identity: the canonical body digest combined with the parent run id, so the same key and body
    /// against another parent is <c>409 idempotency_conflict</c> rather than a replay of this parent's run.
    /// </summary>
    public string BodyHash { get; } = ComputeBodyHash(ParentRunId, Body);

    private static string ComputeBodyHash(Guid parentRunId, ReadOnlyMemory<byte> body)
    {
        string bodyHash;
        try
        {
            bodyHash = CanonicalHash.Compute(body.Span);
        }
        catch (JsonCanonicalizationException)
        {
            bodyHash = RawSha256(body);
        }
        catch (JsonException)
        {
            bodyHash = RawSha256(body);
        }

        return CanonicalHash.Compute(
            $$"""{"body_hash":{{JsonSerializer.Serialize(bodyHash)}},"parent_run_id":"{{parentRunId:D}}"}""");
    }

    private static string RawSha256(ReadOnlyMemory<byte> body) =>
        "raw-sha256:" + Convert.ToHexStringLower(SHA256.HashData(body.Span));
}

/// <summary>
/// What a rerun stores for replay. As on create, the document stays a JSON string here: the idempotency record is
/// <c>jsonb</c>, which would reorder an embedded object and break byte identity.
/// </summary>
internal sealed record RunRerunOutcome(
    Guid RunId,
    Guid ParentRunId,
    string RerunScope,
    string State,
    bool UnverifiedRef,
    string CaptureConfig)
{
    public RunRerunCreated ToBody() => new(RunId, ParentRunId, RerunScope, State, UnverifiedRef, CaptureConfig);
}
