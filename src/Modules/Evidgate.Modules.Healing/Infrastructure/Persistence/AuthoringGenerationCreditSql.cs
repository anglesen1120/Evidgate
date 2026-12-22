namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary>
/// The credit reads the authoring seam makes inside a tenant scope: the organization's available balance and what one
/// call has already consumed. Both are scoped by <c>@org_id</c> on top of the account and entry row level security.
/// </summary>
internal static class AuthoringGenerationCreditSql
{
    /// <summary>The available part of the organization's account, or null when no account exists yet.</summary>
    internal const string AvailableBalance = """
        select balance_micro
          from public.ai_credit_account
         where org_id = @org_id
        """;

    /// <summary>The credit consumed by the call's settlement (one consume entry at most); no row when the call was refunded.</summary>
    internal const string ConsumedByCall = """
        select amount_micro
          from public.ai_credit_entry
         where org_id = @org_id and call_id = @call_id and kind = 'consume'
         limit 1
        """;
}
