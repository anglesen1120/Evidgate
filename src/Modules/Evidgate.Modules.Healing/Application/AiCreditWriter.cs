using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Evidgate.Modules.Usage.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One credit entry a caller asks to append.</summary>
/// <param name="Kind">The entry kind.</param>
/// <param name="AmountMicro">The amount in micro-units: positive, except an adjustment, which is non-zero.</param>
/// <param name="CallId">The healing call a reserve, consume or refund belongs to; null for every other kind.</param>
/// <param name="IdempotencyKey">
/// The caller's replay key of a call-less entry (1..<see cref="CreditMath.MaxIdempotencyKeyLength"/> characters); null for
/// a call-bound entry, whose key is the call and the kind.
/// </param>
/// <param name="Reason">Optional reason, 1..500 characters.</param>
/// <param name="ProjectId">
/// The project a reserve is held for (required), the project a call-less entry is metered for, or null for the organization.
/// A consume or refund takes its project from the call's reserve.
/// </param>
/// <param name="PlatformMicro">
/// What the provider may have charged for a consume or refund; null means the consumed amount. It is not part of the
/// replay payload: it moves only the platform's counter.
/// </param>
internal sealed record CreditEntryRequest(
    CreditEntryKind Kind,
    long AmountMicro,
    Guid? CallId,
    string? IdempotencyKey,
    string? Reason,
    Guid? ProjectId = null,
    long? PlatformMicro = null);

/// <summary>What an append came to.</summary>
/// <param name="EntryId">The entry that holds the write: the new one, or the earlier one a replay matched.</param>
/// <param name="Replayed">True when the key was already on file with the same payload and nothing was written.</param>
/// <param name="AvailableMicro">The account's available part after the call.</param>
/// <param name="ReservedMicro">The account's reserved part after the call.</param>
internal sealed record CreditAppendOutcome(Guid EntryId, bool Replayed, long AvailableMicro, long ReservedMicro);

/// <summary>
/// The one code path that changes an AI credit balance (migration 0135). It never opens, commits or rolls back a
/// transaction: the account lock, the usage ledger row, the entry and the audit row all run on the caller's tenant
/// transaction, so a failure anywhere leaves none of them. Writers of one account serialize on its row lock, so the
/// balance the math reads is the balance the entry trigger changes and two calls cannot both spend the same credit.
/// The balance itself is never written here: the database folds every appended entry into the account row.
/// </summary>
internal sealed class AiCreditWriter(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IUsageLedger ledger,
    IAuditTrail audit,
    IRequestPrincipalAccessor principals,
    TimeProvider time)
{
    /// <summary>The audited action of one appended entry.</summary>
    internal const string Action = "ai_credit.entry_appended";

    /// <summary>The object type the audit row names.</summary>
    internal const string ObjectType = "ai_credit_entry";

    /// <summary>The refusal code of a reserve the available balance cannot cover.</summary>
    internal const string ExhaustedCode = "ai_credit_exhausted";

    /// <summary>The refusal code of a billing key that already holds a different payload.</summary>
    internal const string KeyConflictCode = "ai_credit_key_conflict";

    /// <summary>The refusal code of a settlement for a call whose reserve another settlement already released.</summary>
    internal const string AlreadySettledCode = "ai_credit_already_settled";

    /// <summary>The ledger unit of an entry; the kind suffix keeps the seven kinds apart in one metric.</summary>
    internal static string LedgerUnit(CreditEntryKind kind) => "micro_credit_" + CreditMath.Wire(kind);

    /// <summary>The replay key an entry is stored under, which is also its usage ledger billing key.</summary>
    /// <param name="request">The request.</param>
    internal static string BillingKey(CreditEntryRequest request) => request.CallId is { } call
        ? $"ai:{call:D}:{CreditMath.Wire(request.Kind)}"
        : $"ai:{CreditMath.Wire(request.Kind)}:{request.IdempotencyKey}";

    /// <summary>Appends <paramref name="request"/> to the organization's account.</summary>
    /// <param name="orgId">The tenant; must equal the open scope's organization.</param>
    /// <param name="request">The entry.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The outcome, or a refusal that wrote nothing.</returns>
    internal async ValueTask<Result<CreditAppendOutcome>> AppendAsync(
        Guid orgId,
        CreditEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureScope(orgId);

        if (Validate(request) is { } invalid)
        {
            return invalid;
        }

        var settlement = await ResolveSettlementAsync(orgId, request, cancellationToken).ConfigureAwait(false);
        if (settlement.Failure is { } failed)
        {
            return failed;
        }

        var account = await LockAccountAsync(orgId, cancellationToken).ConfigureAwait(false);
        if (account is null && request.Kind != CreditEntryKind.Grant)
        {
            return Refuse(request.Kind);
        }

        var billingKey = BillingKey(request);
        var hash = PayloadHash(request);
        var existing = await FindEntryAsync(orgId, billingKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return ReplayOrConflict(existing, hash, account);
        }

        if (request.Kind is CreditEntryKind.Consume or CreditEntryKind.Refund
            && await db.ScalarAsync<string>(
                AiCreditSql.SettlementOfCall,
                new { org_id = orgId, call_id = request.CallId },
                cancellationToken).ConfigureAwait(false) is not null)
        {
            return Result.Failure<CreditAppendOutcome>(Error.Conflict(AlreadySettledCode, "that call's reserve is already settled"));
        }

        var balance = account is null
            ? new CreditBalance(0, 0)
            : new CreditBalance(account.BalanceMicro, account.ReservedMicro);
        if (!CreditMath.TryApply(balance, request.Kind, request.AmountMicro, out _, settlement.ReleasedMicro))
        {
            return Refuse(request.Kind);
        }

        return await RecordAsync(orgId, request, settlement, account, billingKey, hash, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves the reserve a consume/refund settles, or refuses a call this tenant cannot see.</summary>
    private async Task<Settlement> ResolveSettlementAsync(Guid orgId, CreditEntryRequest request, CancellationToken ct)
    {
        var projectId = request.ProjectId;
        long? releasedMicro = null;
        if (request.Kind is CreditEntryKind.Consume or CreditEntryKind.Refund)
        {
            var reserve = await db.QuerySingleOrDefaultAsync<ReserveRow>(
                AiCreditSql.ReserveEntry,
                new { org_id = orgId, call_id = request.CallId },
                ct).ConfigureAwait(false);
            if (reserve is null)
            {
                return Settlement.Fail(Result.Failure<CreditAppendOutcome>(Error.NotFound(
                    "no reserve with that call is visible to this organization")));
            }

            // A settlement releases the whole hold: a refund returns all of it, a consume spends at most all of it.
            releasedMicro = reserve.AmountMicro;
            projectId = reserve.ProjectId;
            if (request.AmountMicro > releasedMicro
                || (request.Kind == CreditEntryKind.Refund && request.AmountMicro != releasedMicro))
            {
                return Settlement.Fail(Refuse(request.Kind));
            }
        }

        if (request.Kind == CreditEntryKind.Consume
            && await db.ScalarAsync<Guid?>(AiCreditSql.CallExists, new { org_id = orgId, id = request.CallId }, ct).ConfigureAwait(false) is null)
        {
            return Settlement.Fail(Result.Failure<CreditAppendOutcome>(Error.NotFound(
                "no healing call with that id is visible to this organization")));
        }

        return new Settlement(null, projectId, releasedMicro);
    }

    private async ValueTask<Result<CreditAppendOutcome>> RecordAsync(
        Guid orgId,
        CreditEntryRequest request,
        Settlement settlement,
        AccountRow? account,
        string billingKey,
        string hash,
        CancellationToken cancellationToken)
    {
        // The ledger row goes first: it throws when no period is open, refuses a project outside the tenant, and answers
        // a conflict for a key that holds other work; either way nothing of the entry has been written yet.
        UsageBatchResult recorded;
        try
        {
            recorded = await ledger.RecordAsync(LedgerRequest(request, billingKey, settlement.ProjectId), cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException error) when ((request.CallId is null || request.Kind == CreditEntryKind.Reserve)
            && error.Message.Contains("project_id", StringComparison.Ordinal))
        {
            // A project outside the tenant is the caller's bad request, not a failed unit of work.
            return Invalid("/project_id", "the project is not one visible to this organization");
        }

        if (recorded.Conflicts.Count > 0)
        {
            return await ReplayRacedAsync(orgId, billingKey, hash, account, cancellationToken).ConfigureAwait(false);
        }

        if (recorded.Inserted.Count != 1)
        {
            throw new InvalidOperationException("the usage ledger already holds this credit entry's billing key without a credit entry");
        }

        account ??= await CreateAccountAsync(orgId, cancellationToken).ConfigureAwait(false);
        var actor = AuditActorResolver.From(principals.Current);
        var entryId = Guid.CreateVersion7();

        // Audit first: the insert locks the platform's daily row, which every organization shares, so no wait for this
        // organization's audit lock may follow it.
        await AuditAsync(orgId, entryId, request.Kind, actor, cancellationToken).ConfigureAwait(false);
        await db.ExecuteAsync(
            AiCreditSql.InsertEntry,
            new
            {
                id = entryId,
                org_id = orgId,
                account_id = account.Id,
                project_id = settlement.ProjectId,
                kind = CreditMath.Wire(request.Kind),
                amount_micro = request.AmountMicro,
                released_micro = settlement.ReleasedMicro,
                call_id = request.CallId,
                billing_key = billingKey,
                payload_hash = hash,
                reason = request.Reason,
                actor = $"{actor.Type}:{actor.Id}",
                platform_micro = request.PlatformMicro,
            },
            cancellationToken).ConfigureAwait(false);

        // The entry trigger folded the entry into the account; read the row this transaction already holds locked.
        var after = await LockAccountAsync(orgId, cancellationToken).ConfigureAwait(false) ?? account;
        return Result.Success(new CreditAppendOutcome(entryId, false, after.BalanceMicro, after.ReservedMicro));
    }

    private async ValueTask<Result<CreditAppendOutcome>> ReplayRacedAsync(
        Guid orgId,
        string billingKey,
        string hash,
        AccountRow? account,
        CancellationToken cancellationToken)
    {
        // Another writer of the same key may have committed since the replay read above.
        var raced = await FindEntryAsync(orgId, billingKey, cancellationToken).ConfigureAwait(false);
        if (raced is null)
        {
            return KeyConflict();
        }

        var racedAccount = account ?? await LockAccountAsync(orgId, cancellationToken).ConfigureAwait(false);
        return ReplayOrConflict(raced, hash, racedAccount);
    }

    private async ValueTask<AccountRow> CreateAccountAsync(Guid orgId, CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(AiCreditSql.EnsureAccount, new { id = Guid.CreateVersion7(), org_id = orgId }, cancellationToken)
            .ConfigureAwait(false);
        return await LockAccountAsync(orgId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the credit account is missing after its creation");
    }

    private Task<AccountRow?> LockAccountAsync(Guid orgId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<AccountRow>(AiCreditSql.LockAccount, new { org_id = orgId }, cancellationToken);

    private Task<EntryRow?> FindEntryAsync(Guid orgId, string billingKey, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<EntryRow>(
            AiCreditSql.FindEntry,
            new { org_id = orgId, billing_key = billingKey },
            cancellationToken);

    private static Result<CreditAppendOutcome> ReplayOrConflict(EntryRow existing, string hash, AccountRow? account)
    {
        if (!string.Equals(existing.PayloadHash, hash, StringComparison.Ordinal))
        {
            return KeyConflict();
        }

        if (account is null)
        {
            throw new InvalidOperationException("a stored credit entry exists without its account");
        }

        return Result.Success(new CreditAppendOutcome(existing.Id, true, account.BalanceMicro, account.ReservedMicro));
    }

    private sealed record Settlement(
        Result<CreditAppendOutcome>? Failure,
        Guid? ProjectId,
        long? ReleasedMicro)
    {
        internal static Settlement Fail(Result<CreditAppendOutcome> failure) => new(failure, null, null);
    }

    /// <summary>
    /// What an entry means, as the digest a replay must reproduce; the actor and the time are not part of it. The amount
    /// is hashed as text because the canonical form of a JSON number is a binary64, which cannot tell two large amounts apart.
    /// </summary>
    internal static string PayloadHash(CreditEntryRequest request) => CanonicalHash.Compute(JsonSerializer.Serialize(new
    {
        kind = CreditMath.Wire(request.Kind),
        amount_micro = request.AmountMicro.ToString(CultureInfo.InvariantCulture),
        call_id = request.CallId,
        project_id = request.CallId is null || request.Kind == CreditEntryKind.Reserve ? request.ProjectId : null,
        reason = request.Reason,
    }));

    private static Result<CreditAppendOutcome>? Validate(CreditEntryRequest request)
    {
        if (!Enum.IsDefined(request.Kind) || !CreditMath.IsValidAmount(request.Kind, request.AmountMicro))
        {
            return Invalid("/amount_micro", "the amount must be positive (non-zero for an adjustment) and fit a 64-bit integer");
        }

        if (CreditMath.IsCallBound(request.Kind) != request.CallId.HasValue)
        {
            return Invalid("/call_id", "a reserve, consume or refund names its call; no other kind may");
        }

        if (request.CallId.HasValue == (request.IdempotencyKey is not null))
        {
            return Invalid("/idempotency_key", "a call-less entry carries a replay key; a call-bound entry is keyed by its call");
        }

        if (request.IdempotencyKey is { } key
            && (!CreditMath.IsStorable(key) || CreditMath.CodePointLength(key) is 0 or > CreditMath.MaxIdempotencyKeyLength))
        {
            return Invalid("/idempotency_key", "the replay key must be 1 to 150 storable characters");
        }

        if (request.Reason is { } reason
            && (!CreditMath.IsStorable(reason) || CreditMath.CodePointLength(reason) is 0 or > CreditMath.MaxReasonLength))
        {
            return Invalid("/reason", "the reason must be 1 to 500 storable characters");
        }

        if (request.Kind == CreditEntryKind.Reserve && (request.ProjectId is null || request.ProjectId == Guid.Empty))
        {
            return Invalid("/project_id", "a reserve names the project of its call");
        }

        return null;
    }

    private static Result<CreditAppendOutcome> Invalid(string path, string message) =>
        Result.Failure<CreditAppendOutcome>(Error.Invalid(message, [new ErrorDetail(path, "invalid")]));

    private static Result<CreditAppendOutcome> KeyConflict() =>
        Result.Failure<CreditAppendOutcome>(Error.Conflict(KeyConflictCode, "that replay key already holds a different credit entry"));

    /// <summary>A reserve the balance cannot cover is the tenant-visible refusal; any other kind that cannot apply is a bad request.</summary>
    private static Result<CreditAppendOutcome> Refuse(CreditEntryKind kind) => kind == CreditEntryKind.Reserve
        ? Result.Failure<CreditAppendOutcome>(Error.Unprocessable(ExhaustedCode, "the available AI credit does not cover this reserve"))
        : Result.Failure<CreditAppendOutcome>(Error.Unprocessable(
            "ai_credit_refused",
            "the entry would leave the account below zero or overflow it",
            [new ErrorDetail("/kind", CreditMath.Wire(kind))]));

    private RecordUsageBatchRequest LedgerRequest(CreditEntryRequest request, string billingKey, Guid? projectId)
    {
        var now = time.GetUtcNow();

        return new RecordUsageBatchRequest(
        [
            new UsageEntryInput(
                billingKey,
                UsageMetric.AiCredit,
                projectId,
                Math.Abs((decimal)request.AmountMicro),
                LedgerUnit(request.Kind),
                now.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                now),
        ]);
    }

    private async Task AuditAsync(Guid orgId, Guid entryId, CreditEntryKind kind, AuditActor actor, CancellationToken cancellationToken)
    {
        var ownsUnit = !audit.HasUnit;
        using var unit = ownsUnit ? audit.BeginUnit() : null;

        audit.Describe(new AuditObject(
            ObjectType,
            entryId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = CreditMath.Wire(kind) }));
        audit.Record(Action, actor);

        if (ownsUnit)
        {
            await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        }
    }

    private void EnsureScope(Guid orgId)
    {
        if (scopes.Require().OrgId != orgId)
        {
            throw new ArgumentException("the open tenant scope belongs to another organization", nameof(orgId));
        }
    }

    private sealed class AccountRow
    {
        public Guid Id { get; set; }

        public long BalanceMicro { get; set; }

        public long ReservedMicro { get; set; }
    }

    private sealed class ReserveRow
    {
        public Guid ProjectId { get; set; }

        public long AmountMicro { get; set; }
    }

    private sealed class EntryRow
    {
        public Guid Id { get; set; }

        public string PayloadHash { get; set; } = string.Empty;
    }
}
