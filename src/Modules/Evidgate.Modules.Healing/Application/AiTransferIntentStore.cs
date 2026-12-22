using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The record that precedes a send (<c>ai_transfer_intent</c>): committed before the provider gets one byte, and
/// resolved by the call row that records the attempt. Every statement runs on the caller's tenant transaction.
/// </summary>
internal sealed class AiTransferIntentStore(ITenantDb db, ITenantScopeAccessor scopes)
{
    /// <summary>Writes the intent of one attempt and returns its id.</summary>
    /// <param name="request">The call about to be sent.</param>
    /// <param name="attempt">The 1-based attempt number.</param>
    /// <param name="proof">The consent, destination and digest of what is about to leave.</param>
    /// <param name="report">What masking did to the payload.</param>
    /// <param name="tokens">The tokens held for the attempt.</param>
    /// <param name="cost">The cost held for the attempt.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="creditCallId">The call id the credit is held under, recorded so an unrecorded send keeps it.</param>
    internal async Task<Guid> InsertAsync(
        HealingLlmRequest request,
        int attempt,
        HealingLlmSendProof proof,
        RedactionReport report,
        int tokens,
        decimal cost,
        Guid creditCallId,
        CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        await db.ExecuteAsync(
                AiTransferIntentSql.Insert,
                new
                {
                    id,
                    org_id = scopes.Require().OrgId,
                    project_id = request.ProjectId,
                    incident_id = request.IncidentId,
                    candidate_id = request.CandidateId,
                    purpose = request.Purpose,
                    model = request.Model,
                    prompt_version = request.PromptVersion,
                    attempt,
                    provider = proof.Provider,
                    optin_id = proof.OptinId,
                    request_hash = proof.RequestHash,
                    report = report.ToJson(),
                    tokens,
                    cost,
                    credit_call_id = creditCallId,
                },
                cancellationToken)
            .ConfigureAwait(false);
        return id;
    }

    /// <summary>Marks the intent recorded by <paramref name="callId"/>; an intent already resolved is left as it is.</summary>
    internal Task ResolveAsync(Guid id, Guid callId, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            AiTransferIntentSql.Resolve,
            new { id, org_id = scopes.Require().OrgId, call_id = callId },
            cancellationToken);

    /// <summary>
    /// Locks an unresolved intent for this transaction, or null when it is resolved or another worker holds it.
    /// </summary>
    internal Task<PendingTransfer?> LockOpenAsync(Guid id, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<PendingTransfer>(
            AiTransferIntentSql.LockOpen,
            new { id, org_id = scopes.Require().OrgId },
            cancellationToken);

    /// <summary>An unresolved intent as the resolving pass reads it.</summary>
    internal sealed class PendingTransfer
    {
        public Guid ProjectId { get; set; }

        public Guid? IncidentId { get; set; }

        public Guid? CandidateId { get; set; }

        public string Purpose { get; set; } = string.Empty;

        public string Model { get; set; } = string.Empty;

        public string PromptVersion { get; set; } = string.Empty;

        public int Attempt { get; set; }

        public Guid? CreditCallId { get; set; }

        public string Provider { get; set; } = string.Empty;

        public Guid OptinId { get; set; }

        public string RequestHash { get; set; } = string.Empty;

        public string RedactionReport { get; set; } = string.Empty;

        public int Tokens { get; set; }

        public decimal Cost { get; set; }
    }
}

/// <summary>The statements of <see cref="AiTransferIntentStore"/> (migrations 0147 and 0152).</summary>
internal static class AiTransferIntentSql
{
    internal const string Insert = """
        insert into public.ai_transfer_intent
          (id, org_id, project_id, incident_id, candidate_id, purpose, model, prompt_version, attempt, provider, optin_id,
           request_hash, redaction_report, tokens, cost, credit_call_id)
        values
          (@id, @org_id, @project_id, @incident_id, @candidate_id, @purpose, @model, @prompt_version, @attempt, @provider,
           @optin_id, @request_hash, @report::jsonb, @tokens, @cost, @credit_call_id)
        """;

    internal const string Resolve = """
        update public.ai_transfer_intent
           set call_id = @call_id, resolved_at = now()
         where org_id = @org_id and id = @id and resolved_at is null
        """;

    internal const string LockOpen = """
        select project_id, incident_id, candidate_id, purpose, model, prompt_version, attempt, provider, optin_id,
               request_hash, redaction_report::text as redaction_report, tokens, cost, credit_call_id
          from public.ai_transfer_intent
         where org_id = @org_id and id = @id and resolved_at is null
           for update skip locked
        """;
}
