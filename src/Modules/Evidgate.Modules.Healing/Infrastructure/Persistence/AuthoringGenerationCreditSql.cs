namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary>
/// The credit reads the authoring seam makes inside a tenant scope: the organization's available balance and the state
/// of one call id (pending, recorded, consumed). Every read is scoped by <c>@org_id</c> on top of row level security.
/// </summary>
internal static class AuthoringGenerationCreditSql
{
    /// <summary>The available part of the organization's account, or null when no account exists yet.</summary>
    internal const string AvailableBalance = """
        select balance_micro
          from public.ai_credit_account
         where org_id = @org_id
        """;

    /// <summary>
    /// Everything on file for one call id: the credit hold is still open or a send under it is unrecorded, the call
    /// row exists, and the credit the organization has paid.
    /// </summary>
    internal const string CallState = """
        select (
                 exists (select 1 from public.ai_credit_open_reserve r
                          where r.org_id = @org_id and r.call_id = @call_id)
                 or exists (select 1 from public.ai_transfer_intent i
                             where i.org_id = @org_id and i.credit_call_id = @call_id and i.resolved_at is null)
               ) as "Pending",
               exists (select 1 from public.healing_llm_call c
                        where c.org_id = @org_id and c.id = @call_id) as "Exists",
               coalesce((select e.amount_micro from public.ai_credit_entry e
                          where e.org_id = @org_id and e.call_id = @call_id and e.kind = 'consume'
                          limit 1), 0) as "ConsumedMicro"
        """;
}
