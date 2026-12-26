using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>What the claim found: work to call for, nothing to do, or a live lease to wait on.</summary>
internal enum RunClaimKind
{
    /// <summary>The row is missing, terminal or was just settled without a call.</summary>
    Nothing,

    /// <summary>The row is running under a live lease.</summary>
    Deferred,

    /// <summary>The row is running now and its call may be placed.</summary>
    Work,
}

/// <summary>The data one claimed run needs to build its call, all read inside the claim transaction.</summary>
/// <param name="Row">The locked generation row.</param>
/// <param name="Spec">The row's action.</param>
/// <param name="Source">What the run reads from the project.</param>
/// <param name="Envelope">The data inputs of the call, within the gateway's bounds.</param>
/// <param name="CachedContent">The stored answer that serves the run instead of a call, or null.</param>
/// <param name="Criteria">The priority criteria of the pinned settings, which the answer is judged with.</param>
internal sealed record RunWork(
    AuthoringGenerationSql.RunRow Row,
    GenerationActionSpec Spec,
    GenerationSource Source,
    GenerationEnvelope Envelope,
    string? CachedContent,
    AiSettingsPriorityCriteria Criteria);

/// <summary>What a claimed run has to settle: a gateway reply, a failure before one, or a stored answer.</summary>
/// <param name="Reply">The gateway reply, or null when no call returned.</param>
/// <param name="FailureToken">The short failure token when the call threw or the envelope was refused.</param>
/// <param name="CachedContent">The stored answer, when no call is placed.</param>
internal sealed record RunAnswer(AuthoringLlmReply? Reply, string? FailureToken, string? CachedContent)
{
    /// <summary>The signal of a refused answer that claimed a decision, or null.</summary>
    public InjectionSignal? Claim { get; init; }

    /// <summary>What the run read and sent; a result text is judged against its facts and stored with them.</summary>
    public GenerationSource? Sent { get; init; }
}

/// <summary>The claim result.</summary>
/// <param name="Kind">Whether there is work, nothing, or a deferral.</param>
/// <param name="Work">The claimed work when <see cref="Kind"/> is <see cref="RunClaimKind.Work"/>.</param>
internal sealed record RunClaim(RunClaimKind Kind, RunWork? Work);

/// <summary>How one settlement attempt ended: committed, contended for another attempt, or waiting on the ledger.</summary>
internal enum SettleResult
{
    /// <summary>The row is terminal or nothing was left to do.</summary>
    Done,

    /// <summary>A draft write was contended before the last attempt: the caller retries.</summary>
    Retry,

    /// <summary>The call is not settled yet: the caller defers the task and a later claim finishes it.</summary>
    Deferred,
}

/// <summary>
/// The transaction steps of one generation run: the claim that locks the row, moves it to running and checks the
/// in-job kill switch, and the settlement that maps the call's answer into a terminal row with one audit entry.
/// </summary>
internal sealed partial class GenerationRunStore(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    GenerationInputReader inputs,
    GenerationSourceReader sources,
    ResultFactsReader results,
    GenerationCache cache,
    GenerationUseRecorder uses,
    IAuthoringLlmGateway gateway,
    Lazy<ContractSchemaSet> schemas,
    AuthoringCodeAllocator allocator,
    AuthoringVersionWriter writer,
    TimeProvider time)
{
    /// <summary>How long a running row's lease stays live before the run is treated as interrupted.</summary>
    internal static readonly TimeSpan LeaseWindow = TimeSpan.FromMinutes(10);

    private const string GenerationAuditObject = "authoring_generation";

    private static readonly string[] TerminalStates = ["succeeded", "failed", "blocked", "canceled"];

    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <summary>True for the four terminal states, which never change again.</summary>
    /// <param name="state">A row state.</param>
    internal static bool IsTerminal(string state) => Array.IndexOf(TerminalStates, state) >= 0;

    private async Task<AuthoringGenerationSql.RunRow?> LockRowAsync(Guid orgId, Guid generationId, CancellationToken cancellationToken)
    {
        await AuthoringLockGuard.SetLockTimeoutAsync(db, cancellationToken).ConfigureAwait(false);
        return await db.QuerySingleOrDefaultAsync<AuthoringGenerationSql.RunRow>(
            AuthoringGenerationSql.LockRun,
            new { org_id = orgId, id = generationId },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> FinishAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        GenerationTerminal terminal,
        string outputRefsJson,
        CancellationToken cancellationToken)
    {
        var affected = await db.ExecuteAsync(
            AuthoringGenerationSql.Finish,
            new
            {
                org_id = orgId,
                id = row.Id,
                state = terminal.State,
                outcome_code = terminal.OutcomeCode,
                error = GenerationRunMapping.ErrorJson(terminal),
                output_refs = outputRefsJson,
                ai_run_id = terminal.AiRunId,
                cost_micro = terminal.CostMicro,
                progress = GenerationRunMapping.ProgressJson(terminal.Stage),
                now = time.GetUtcNow(),
            },
            cancellationToken).ConfigureAwait(false);
        return affected == 1;
    }

    private void RecordAudit(
        AuthoringGenerationSql.RunRow row,
        GenerationTerminal terminal,
        int draftCount,
        JsonDocument? settingsRef,
        JsonDocument? profileRef)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = row.Action,
            ["model_tier"] = row.ModelTier,
            ["state"] = terminal.State,
            ["outcome"] = terminal.OutcomeCode,
            ["count"] = draftCount.ToString(CultureInfo.InvariantCulture),
            ["input_hash"] = row.InputHash,
        };

        // A run whose call is not settled yet has no cost to report.
        if (terminal.CostMicro is { } costMicro)
        {
            metadata["cost_micro"] = costMicro.ToString(CultureInfo.InvariantCulture);
        }

        if (ReadDigest(settingsRef) is { } settingsHash)
        {
            metadata["ai_settings_hash"] = settingsHash;
        }

        if (ReadDigest(profileRef) is { } profileHash)
        {
            metadata["role_profile_hash"] = profileHash;
        }

        if (terminal.AiRunId is { } callId)
        {
            metadata["run_id"] = callId.ToString("D", CultureInfo.InvariantCulture);
        }

        // The job writes the entry, so the member who asked is named here.
        if (row.RequestedBy is { } requestedBy)
        {
            metadata["membership_id"] = requestedBy.ToString("D", CultureInfo.InvariantCulture);
        }

        audit.Describe(new AuditObject(
            GenerationAuditObject,
            row.Id.ToString("D", CultureInfo.InvariantCulture),
            Metadata: metadata,
            ProjectId: row.ProjectId));
        audit.Record("authoring.generation.create", SystemActor);
    }

    private static string? ReadDigest(JsonDocument? document)
    {
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return document.RootElement.TryGetProperty("content_hash", out var element)
            && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;
    }

    private async Task<bool> FinishWithAuditAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        GenerationTerminal terminal,
        string outputRefsJson,
        int draftCount,
        CancellationToken cancellationToken)
    {
        using var settingsRef = ParseOrNull(row.AiSettingsRef);
        using var profileRef = ParseOrNull(row.RoleProfileRef);
        if (!await FinishAsync(orgId, row, terminal, outputRefsJson, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        RecordAudit(row, terminal, draftCount, settingsRef, profileRef);
        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static JsonDocument? ParseOrNull(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
