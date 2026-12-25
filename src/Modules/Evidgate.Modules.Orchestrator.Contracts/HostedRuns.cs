namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>The answer of <c>POST /v1/projects/{p}/hosted-runs</c>.</summary>
/// <param name="RequestId">The stored request.</param>
/// <param name="RunId">The run it created; read it with <c>GET /v1/runs/{r}</c>.</param>
/// <param name="State">The request's state when it was accepted: <c>queued</c>.</param>
public sealed record HostedRunCreated(Guid RequestId, Guid RunId, string State);

/// <summary>What a run started by a hosted request says about that request; absent on every other run.</summary>
/// <param name="RequestId">The stored request.</param>
/// <param name="ScriptRevisionId">The approved revision the run executes.</param>
/// <param name="Origin">The declared origin the script starts at.</param>
/// <param name="State"><c>queued</c>, <c>running</c>, <c>done</c> or <c>refused</c>, derived from the run and its job.</param>
/// <param name="Reason">Why the request was refused after it was accepted, or null.</param>
public sealed record HostedRunView(
    Guid RequestId,
    Guid ScriptRevisionId,
    string Origin,
    string State,
    string? Reason);
