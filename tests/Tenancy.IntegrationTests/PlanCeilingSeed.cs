namespace Tenancy.IntegrationTests;

/// <summary>
/// Puts an organization on a plan directly, as the superuser with triggers and references off: the assignment command
/// has its own tests, and these ones start from an organization that already has a ceiling.
/// </summary>
internal static class PlanCeilingSeed
{
    internal static Task AssignAsync(PostgresTenancyFixture fixture, string database, Guid org, long aiCreditMicro)
    {
        var revision = Guid.CreateVersion7();
        return fixture.ExecuteAsync(
            database,
            $"""
            set session_replication_role = replica;
            insert into public.usage_plan_revision
              (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values ('{revision:D}', 'seed-{revision:N}', 1, 'seeded', 1000, {aiCreditMicro}, uuidv7());
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            select uuidv7(), '{org:D}',
                   coalesce(max(a.seq), 0) + 1, '{revision:D}', 1000, {aiCreditMicro}, uuidv7(), uuidv7(),
                   'seed-{revision:N}', decode(repeat('00', 32), 'hex')
              from public.usage_plan_assignment a where a.org_id = '{org:D}';
            set session_replication_role = origin;
            """);
    }
}
