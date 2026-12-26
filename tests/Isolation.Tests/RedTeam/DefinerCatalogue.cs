namespace Isolation.Tests.RedTeam;

/// <summary>
/// The closed list of what the application role may run past row-level security. A new function or view fails the
/// inventory test by name until it is listed here with a probe.
/// </summary>
internal static class DefinerCatalogue
{
    /// <summary>Answer only inside the caller's tenant; each has its own test with the other organization's ids.</summary>
    public static readonly IReadOnlyList<string> TenantScoped =
    [
        "evidgate.api_token_creator_disabled(p_token_id uuid)",
        "evidgate.invite_recipient_locale(p_membership_id uuid)",
        "evidgate.list_dead_letter_tasks(p_queue text, p_after_created_at timestamp with time zone, p_after_id uuid, p_limit integer)",
        "evidgate.provision_healing_llm_budget(p_org uuid, p_project uuid)",
        "evidgate.replay_dead_letter_task(p_task_id uuid, p_actor uuid)",
        "evidgate.replay_webhook_delivery(p_event_id uuid, p_actor uuid)",
        "evidgate.sign_up_admit(p_org_id uuid, p_user_id uuid)",
        "evidgate.sweep_expired_exceptions(p_org_id uuid, p_limit integer)",
        "evidgate.tenant_admin_mail_recipients(p_limit integer)",
        "evidgate.usage_plan_assign_sign_up(p_org_id uuid, p_code text, p_assignment_id uuid)",
    ];

    /// <summary>Run without the table-driven probe: a test of their own says why and what they may answer.</summary>
    public static readonly IReadOnlyList<string> OwnTest =
    [
        // Platform key ring: no argument to get wrong and no org column.
        "evidgate_resolve.data_protection_key_list()",
        "evidgate_resolve.data_protection_key_store(p_friendly_name text, p_key_xml text)",
        // Platform price list: the tenant, not an argument, is the guard.
        "evidgate.usage_price_insert_global(p_id uuid, p_metric text, p_unit_price numeric, p_currency text, " +
            "p_effective_from timestamp with time zone, p_effective_to timestamp with time zone, p_included_quota numeric, " +
            "p_rate_card_version text)",
        // Cross-organization by purpose, for a platform worker.
        "evidgate_resolve.next_hosted_jobs(p_worker uuid, p_claim_key text, p_cap integer)",
        // The platform stop switch: no argument and no org column.
        "evidgate_resolve.hosted_execution_open()",
        // The platform sign-up switch: no argument and no org column.
        "evidgate_resolve.sign_up_open()",
    ];

    /// <summary>
    /// Not bounded by the tenant and accepted: each is listed above or probed, and its own test pins what it may answer.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> AcceptedUnbound = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["evidgate.sign_up_admit(p_org_id uuid, p_user_id uuid)"] =
            "the user id is any user's: the answer says whether that account already has a self-made workspace; "
                + "reachable only with SQL as evidgate_app, the sign-up passes the account it has just authenticated",
        ["evidgate_resolve.next_hosted_jobs(p_worker uuid, p_claim_key text, p_cap integer)"] =
            "a live worker id gets job ids of any organization while hosted execution is open; reachable only with SQL "
                + "as evidgate_app, HTTP authenticates the worker first",
        ["evidgate_resolve.session_require_rotation(p_user_id uuid, p_now timestamp with time zone)"] =
            "any user id; reachable only with SQL as evidgate_app, HTTP handlers name a member of their own tenant",
        ["evidgate_resolve.session_revoke_all_for_user(p_user_id uuid, p_now timestamp with time zone)"] =
            "any user id; reachable only with SQL as evidgate_app, HTTP handlers name a member of their own tenant",
    };

    /// <summary>Every view the application role may read; each filters on the tenant itself.</summary>
    public static readonly IReadOnlyList<string> Views =
    [
        "public.outbox_in_scope",
        "public.outbox_task_in_scope",
        "public.task_in_scope",
    ];
}
