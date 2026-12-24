namespace Evidgate.Modules.Catalog.Infrastructure.Persistence;

/// <summary>
/// The two statements an evaluation reads from the catalogue, kept here because SQL text belongs to Infrastructure.
/// Both pass the caller's trusted <c>org_id</c> explicitly as well as relying on row level security, so a caller that
/// asks for another tenant's rows gets none even where the policy is wider than the app role.
/// </summary>
internal static class EvaluationReadSql
{
    /// <summary>
    /// One suite revision's evaluation facts: the slug of its suite, whether the revision declares no member and its
    /// retry allowance. The <c>not exists</c> probe answers the second fact without a second statement or a count over
    /// up to ten thousand members, and both tables are joined on their composite tenant key as well as the id. A
    /// revision whose policy names no <c>max_retries</c> (the default policy is <c>{}</c>) allows none; the value is
    /// clamped to a non-negative number far above the schema's cap so the evaluator's <c>+ 1</c> cannot overflow.
    /// </summary>
    internal const string LoadSuite = """
        select s.slug as "SuiteKey",
               not exists (
                 select 1
                   from public.suite_member sm
                  where sm.org_id = @org_id
                    and sm.suite_revision_id = sr.id) as "DeclaredEmpty",
               coalesce(
                 case when jsonb_typeof(sr.retry_policy -> 'max_retries') = 'number'
                      then least(greatest(floor((sr.retry_policy ->> 'max_retries')::numeric), 0), 1000)::int
                 end,
                 0) as "MaxRetries"
          from public.suite_revision sr
          join public.suite s on s.org_id = sr.org_id and s.id = sr.suite_id
         where sr.org_id = @org_id
           and sr.id = @suite_revision_id
        """;

    /// <summary>
    /// The two coverage counts of one suite revision in one statement. The required members' (case revision, variant
    /// hash) pairs are intersected with the planned pairs, which travel as one JSON text because the tenant Dapper path
    /// refuses a client-side array parameter. An <c>intersect</c> is a set operation consumed once per side, so 1 or
    /// 10,000 members cost no probe per pair, and it collapses a pair planned for several target environments into one.
    /// Both sides are keyed by the trusted <c>org_id</c>, and the variant join uses its
    /// composite tenant key, so another tenant's revision or ids named by the caller cover nothing.
    /// </summary>
    internal const string LoadSuiteCoverage = """
        with required_members as (
          select sm.case_revision_id, v.variant_hash
            from public.suite_member sm
            join public.variant v on v.org_id = sm.org_id and v.id = sm.variant_id
           where sm.org_id = @org_id
             and sm.suite_revision_id = @suite_revision_id
             and sm.required
        ),
        planned as (
          select p.case_revision_id, p.variant_hash
            from jsonb_to_recordset(@planned::jsonb) as p(case_revision_id uuid, variant_hash text)
        )
        select (select count(*) from required_members)::int as "RequiredMembers",
               (select count(*) from (select * from required_members intersect select * from planned) c)::int
                 as "CoveredMembers"
        """;

    /// <summary>The case behind each asked revision, only for cases of the project.</summary>
    internal const string CaseNames = """
        select r.id as "CaseRevisionId",
               c.id as "CaseId",
               c.name as "Name"
          from public.test_revision r
          join public.test_case c on c.org_id = r.org_id and c.id = r.case_id
         where r.org_id = @org_id
           and c.project_id = @project_id
           and r.id in (select value::uuid from jsonb_array_elements_text(@ids::jsonb))
        """;

    /// <summary>
    /// The case and its display name behind each named test revision. The id batch travels as one JSON text because the
    /// tenant Dapper path refuses a client-side array parameter; the manifest caps a plan at ten thousand executions, so
    /// the batch stays bounded.
    /// </summary>
    internal const string LoadCases = """
        select r.id as "CaseRevisionId",
               c.id as "CaseId",
               c.name as "CaseKey"
          from public.test_revision r
          join public.test_case c on c.org_id = r.org_id and c.id = r.case_id
         where r.org_id = @org_id
           and r.id in (select value::uuid from jsonb_array_elements_text(@ids::jsonb))
        """;
}
