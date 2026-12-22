namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary>
/// The statements of the AI credit writer. Each names the organization, so a foreign id matches no row on top of the
/// row level security policy.
/// </summary>
internal static class AiCreditSql
{
    /// <summary>The account of a first grant; a second grant finds it and inserts nothing.</summary>
    internal const string EnsureAccount = """
        insert into public.ai_credit_account (id, org_id, balance_micro, reserved_micro)
        values (@id, @org_id, 0, 0)
        on conflict (org_id) do nothing
        """;

    /// <summary>
    /// The account row under its row lock. Every writer of one account serializes here, so the balance the math reads
    /// is the balance the entry trigger changes and a replay check after this statement sees any committed first write.
    /// </summary>
    internal const string LockAccount = """
        select id, balance_micro as BalanceMicro, reserved_micro as ReservedMicro
          from public.ai_credit_account
         where org_id = @org_id
           for update
        """;

    /// <summary>The stored write of a billing key, for the replay check.</summary>
    internal const string FindEntry = """
        select id, payload_hash as PayloadHash
          from public.ai_credit_entry
         where org_id = @org_id and billing_key = @billing_key
        """;

    /// <summary>The reserve of a call: the identity, project and hold size every settlement draws on.</summary>
    internal const string ReserveEntry = """
        select project_id as ProjectId, amount_micro as AmountMicro
          from public.ai_credit_entry
         where org_id = @org_id and call_id = @call_id and kind = 'reserve'
        """;

    /// <summary>The settlement already on file for a call, of either kind.</summary>
    internal const string SettlementOfCall = """
        select kind
          from public.ai_credit_entry
         where org_id = @org_id and call_id = @call_id and kind in ('consume', 'refund')
         limit 1
        """;

    /// <summary>The call row of a consume; no row means the call is not this tenant's (or was never written).</summary>
    internal const string CallExists = """
        select id
          from public.healing_llm_call
         where org_id = @org_id and id = @id
        """;

    /// <summary>The append-only entry; the account trigger folds it into the balance.</summary>
    /// <remarks>
    /// The audit flush before it leaves a short <c>lock_timeout</c> on the transaction; the insert's trigger waits for
    /// the platform's shared daily row, which must not fail a call whose answer is already paid for.
    /// </remarks>
    internal const string InsertEntry = """
        set local lock_timeout to default;
        insert into public.ai_credit_entry
          (id, org_id, account_id, project_id, kind, amount_micro, released_micro, call_id, billing_key, payload_hash, reason, actor,
           platform_micro)
        values
          (@id, @org_id, @account_id, @project_id, @kind, @amount_micro, @released_micro, @call_id, @billing_key, @payload_hash, @reason, @actor,
           @platform_micro)
        """;
}
