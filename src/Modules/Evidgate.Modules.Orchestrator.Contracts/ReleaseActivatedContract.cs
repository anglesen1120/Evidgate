namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// The stable name of the outbox event written in the transaction that makes a release active, shared with its
/// consumers. The payload is <c>{"release_id": "..."}</c>.
/// </summary>
public static class ReleaseActivatedContract
{
    /// <summary>The outbox task type of an activation: <c>orchestrator.release.activated</c>.</summary>
    public const string OutboxTaskType = "orchestrator.release.activated";
}
