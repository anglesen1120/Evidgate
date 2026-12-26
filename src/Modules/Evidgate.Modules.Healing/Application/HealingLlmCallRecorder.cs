using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// What proves one sent attempt met the tenant's consent: the consent row that was live before the send and the digest
/// of the masked payload actually handed to the adapter. Only an attempt whose request may have left carries one.
/// </summary>
/// <param name="OptinId">The active <c>healing_optin</c> row the gateway read immediately before the send.</param>
/// <param name="RequestHash"><c>sha256:</c> and the lowercase hex SHA-256 of the UTF-8 masked payload sent.</param>
/// <param name="Provider">The destination the consent was read for.</param>
internal sealed record HealingLlmSendProof(Guid OptinId, string RequestHash, string Provider)
{
    /// <summary>Digests the masked payload passed to the adapter, with the algorithm prefix every recorded digest uses.</summary>
    /// <param name="maskedPayload">The payload text handed to the adapter.</param>
    internal static string HashOf(string maskedPayload) =>
        CanonicalHash.Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(maskedPayload)));
}

/// <summary>
/// The one statement that attributes an attempt (AC4, AC7). One row per attempt — a schema violation that is
/// retried leaves two rows, so the spend of the refused answer is not lost — written inside the caller's tenant
/// transaction through the module's Dapper path (<see cref="ITenantDb"/> over the ambient scope, the
/// <see cref="HealingSwitchStore"/> shape), so RLS scopes it to the caller's org and a rollback takes the rows with it.
/// </summary>
/// <remarks>
/// The statement names its columns explicitly and never a wildcard: the table has no prompt, response, secret or key
/// column (AC6), and this is the only writer, so there is no path by which a payload body could reach a row. The first
/// attempt of a call also writes the call's redaction report, in the same statement, so a call row never names a report
/// hash that has no report behind it; later attempts of the same call carry the same hash. A sent attempt also proves
/// its consent in the same transaction: the row carries the opt-in and the payload digest, and one
/// <c>cross_border_transfer_evidence</c> row records that the payload left under it.
/// </remarks>
internal sealed class HealingLlmCallRecorder(ITenantDb db, ITenantScopeAccessor scopes, IAuditTrail audit)
{
    /// <summary>Whether the organization already has a call row under <paramref name="id"/>.</summary>
    /// <param name="id">The call row id to look for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        return db.ScalarAsync<bool>(
            "select exists(select 1 from public.healing_llm_call where org_id = @org_id and id = @id)",
            new { org_id = orgId, id },
            cancellationToken);
    }

    /// <summary>Records one attempt and returns the row id (the value a generation stores as its <c>ai_run_id</c>).</summary>
    /// <param name="request">The call the attempt belongs to; its attribution columns are copied verbatim.</param>
    /// <param name="id">The row id, or null to mint a fresh one.</param>
    /// <param name="attempt">The 1-based attempt number of this row.</param>
    /// <param name="status">One of <see cref="HealingLlmStatuses"/>.</param>
    /// <param name="tokens">Tokens this attempt spent.</param>
    /// <param name="cost">Cost this attempt incurred.</param>
    /// <param name="redaction">What the redaction pipeline did, or null when the call was refused before any mask.</param>
    /// <param name="provider">The destination the consent was read for; named by a refusal's audit entry.</param>
    /// <param name="proof">The consent and payload digest of a sent attempt, or null when nothing left the process.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="settleRow">
    /// Runs once the row exists and before any audit entry, so a credit account is locked ahead of the audit chain.
    /// </param>
    /// <param name="meteredMicro">
    /// What the provider reported the sent attempt cost, or null when it reported nothing; ignored when nothing was sent.
    /// </param>
    internal async Task<Guid> RecordAsync(
        HealingLlmRequest request,
        Guid? id,
        int attempt,
        string status,
        int tokens,
        decimal cost,
        RedactionReport? redaction,
        string provider,
        HealingLlmSendProof? proof,
        CancellationToken cancellationToken,
        Func<Guid, Task>? settleRow = null,
        long? meteredMicro = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var rowId = id ?? Guid.CreateVersion7();
        var orgId = scopes.Require().OrgId;
        var reportJson = redaction?.ToJson();
        var reportHash = reportJson is null ? null : RedactionReport.HashOf(reportJson);

        // Nothing sent costs a true zero; a sent attempt without a metered cost stores no number, only why.
        var costMicro = proof is null ? 0 : meteredMicro;
        var unavailable = costMicro is not null
            ? null
            : status is HealingLlmStatuses.Ok or HealingLlmStatuses.SchemaViolation
                ? "provider_reported_no_cost"
                : "outcome_unknown";

        await db.ExecuteAsync(
                attempt == 1 && redaction is not null ? HealingLlmCallSql.InsertWithReport : HealingLlmCallSql.Insert,
                new
                {
                    id = rowId,
                    org_id = orgId,
                    project_id = request.ProjectId,
                    incident_id = request.IncidentId,
                    candidate_id = request.CandidateId,
                    purpose = request.Purpose,
                    model = request.Model,
                    prompt_version = request.PromptVersion,
                    tokens,
                    cost,
                    status,
                    attempt,
                    report_id = Guid.CreateVersion7(),
                    rule_version = redaction?.RuleVersion,
                    report = reportJson,
                    report_hash = reportHash,
                    optin_id = proof?.OptinId,
                    request_hash = proof?.RequestHash,
                    cost_micro = costMicro,
                    unavailable_reason = unavailable,
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (settleRow is not null)
        {
            await settleRow(rowId).ConfigureAwait(false);
        }

        await WriteBesideRowAsync(orgId, rowId, request, status, redaction, reportHash, provider, proof, cancellationToken)
            .ConfigureAwait(false);

        return rowId;
    }

    /// <summary>Audits that a project's first budget row was opened with the platform's caps.</summary>
    /// <param name="projectId">The project whose row was opened.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task AuditBudgetOpenedAsync(Guid projectId, CancellationToken cancellationToken)
    {
        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject("healing_llm_budget", projectId.ToString("D"), ProjectId: projectId));
        audit.Record("healing_llm.budget_opened", new AuditActor(AuditActorTypes.System, "system"));
        await audit.FlushAsync(scopes.Require().OrgId, db, cancellationToken).ConfigureAwait(false);
    }

    // What commits with a call row: a refusal's audit entry, or the evidence that a payload left the process.
    private async Task WriteBesideRowAsync(
        Guid orgId,
        Guid rowId,
        HealingLlmRequest request,
        string status,
        RedactionReport? redaction,
        string? reportHash,
        string provider,
        HealingLlmSendProof? proof,
        CancellationToken cancellationToken)
    {
        // A refusal is the one outcome that is also an audit event; it commits with the row and its report, so a
        // call that was refused always has its entry and a rolled-back one has neither.
        if (status == HealingLlmStatuses.BlockedLeak)
        {
            await HealingLeakAudit
                .WriteAsync(audit, db, orgId, request.ProjectId, rowId, redaction!, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (status == HealingLlmStatuses.BlockedNoOptin)
        {
            await HealingOptInAudit
                .WriteAsync(audit, db, orgId, request.ProjectId, rowId, provider, cancellationToken)
                .ConfigureAwait(false);
        }

        if (proof is not null)
        {
            await db.ExecuteAsync(
                    HealingLlmCallSql.InsertEvidence,
                    new
                    {
                        id = Guid.CreateVersion7(),
                        org_id = orgId,
                        project_id = request.ProjectId,
                        provider = proof.Provider,
                        optin_id = proof.OptinId,
                        call_id = rowId,
                        report_hash = reportHash,
                        data_category = request.Purpose,
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }
}

/// <summary>The statements of <see cref="HealingLlmCallRecorder"/> (migrations 0054, 0136 and 0142).</summary>
internal static class HealingLlmCallSql
{
    /// <summary>
    /// The append-only attempt insert for an attempt that has no report of its own: a retry of its call, or a first
    /// attempt refused before any payload was masked.
    /// </summary>
    internal const string Insert = """
        insert into public.healing_llm_call
          (id, org_id, project_id, incident_id, candidate_id, purpose, model, prompt_version, tokens, cost, status, attempt,
           redaction_report_hash, optin_id, request_hash, cost_micro, unavailable_reason)
        values
          (@id, @org_id, @project_id, @incident_id, @candidate_id, @purpose, @model, @prompt_version, @tokens, @cost, @status,
           @attempt, @report_hash, @optin_id, @request_hash, @cost_micro, @unavailable_reason)
        """;

    /// <summary>
    /// The first attempt: the call's redaction report and the attempt row in one statement, so both commit or neither does.
    /// </summary>
    internal const string InsertWithReport = """
        with report as (
          insert into public.healing_redaction_report
            (id, org_id, project_id, incident_id, candidate_id, purpose, rule_version, report, report_hash)
          values
            (@report_id, @org_id, @project_id, @incident_id, @candidate_id, @purpose, @rule_version, @report::jsonb, @report_hash)
        )
        insert into public.healing_llm_call
          (id, org_id, project_id, incident_id, candidate_id, purpose, model, prompt_version, tokens, cost, status, attempt,
           redaction_report_hash, optin_id, request_hash, cost_micro, unavailable_reason)
        values
          (@id, @org_id, @project_id, @incident_id, @candidate_id, @purpose, @model, @prompt_version, @tokens, @cost, @status,
           @attempt, @report_hash, @optin_id, @request_hash, @cost_micro, @unavailable_reason)
        """;

    /// <summary>One evidence row per sent attempt, written with its call row in the same tenant transaction.</summary>
    internal const string InsertEvidence = """
        insert into public.cross_border_transfer_evidence
          (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
        values
          (@id, @org_id, @project_id, @provider, @optin_id, @call_id, @report_hash, array[@data_category::text])
        """;
}
