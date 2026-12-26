namespace Evidgate.Modules.Policy.Infrastructure.Persistence;

/// <summary>
/// The release aggregation statements over this module's own tables. The release and run facts come through the
/// Orchestrator contract, so nothing here joins another module's table.
/// </summary>
internal static class ReleaseDecisionSql
{
    /// <summary>The live evaluations of the given run revisions, in one statement whatever their number.</summary>
    internal const string EvaluationsOfRevisions = """
        select e.run_id as "RunId",
               e.evidence_revision as "EvidenceRevision",
               e.completeness as "Completeness",
               e.outcome as "Outcome",
               e.policy_hash as "PolicyHash"
          from jsonb_to_recordset(@keys::jsonb) as k(run_id uuid, evidence_revision integer)
          join public.evaluation e
            on e.org_id = @org_id
           and e.run_id = k.run_id
           and e.evidence_revision = k.evidence_revision
           and e.mode = 'live'
        """;

    /// <summary>
    /// The newest live verdict of each named run, with the policy revision it was reached under: driven from the id
    /// array and probing the partial <c>evaluation_live_key</c> once per run, so the read costs one statement however
    /// many runs a release binds. A run with no live row yields no row.
    /// </summary>
    internal const string LiveVerdicts = """
        select v.run_id as "RunId",
               v.id as "EvaluationId",
               v.evidence_revision as "EvidenceRevision",
               v.policy_revision_id as "PolicyRevisionId",
               v.decision as "Decision"
          from unnest(@ids::uuid[]) as u(run_id)
         cross join lateral (
              select e.id, e.run_id, e.evidence_revision, e.policy_revision_id, e.decision
                from public.evaluation e
               where e.org_id = @org_id
                 and e.run_id = u.run_id
                 and e.mode = 'live'
               order by e.evidence_revision desc
               limit 1
          ) v
        """;

    /// <summary>
    /// The one write: lands only when the same inputs under the same policy revision are not stored yet. No target
    /// names a column list other than the dedupe key, and no update exists on the table.
    /// </summary>
    internal const string Insert = """
        insert into public.release_decision
          (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons, inputs_hash,
           manual_inputs, manual_inputs_hash, created_at)
        values
          (@id, @org_id, @release_id, @policy_revision_id, @component_evaluations::jsonb, @completeness, @decision,
           string_to_array(@reasons, @array_separator), @inputs_hash,
           nullif(@manual_inputs, '')::jsonb, nullif(@manual_inputs_hash, ''), clock_timestamp())
        on conflict (org_id, release_id, policy_revision_id, inputs_hash) do nothing
        returning id as "Id"
        """;

    /// <summary>
    /// Serialises the aggregations of one release until commit, so a later holder reads every verdict an earlier one saw
    /// and its row sorts after it; <c>created_at</c> is taken from the clock after the lock, not from the task's start.
    /// </summary>
    internal const string LockRelease = "select pg_advisory_xact_lock(hashtextextended(@lock_key, 0))";

    /// <summary>
    /// The release's newest aggregate, compared with the one about to be stored: the same policy revision, manual inputs
    /// and component facts.
    /// </summary>
    internal const string Newest = """
        select d.id as "Id",
               d.manual_inputs_hash is not null as "Manual",
               d.policy_revision_id = @policy_revision_id
                 and d.manual_inputs_hash is not distinct from nullif(@manual_inputs_hash, '')
                 and d.component_evaluations = @component_evaluations::jsonb as "Same"
          from public.release_decision d
         where d.org_id = @org_id and d.release_id = @release_id
         order by d.created_at desc, d.id desc
         limit 1
        """;

    /// <summary>The policy revision of the release's newest aggregate, used when no component has a verdict any more.</summary>
    internal const string LastPolicyRevision = """
        select d.policy_revision_id
          from public.release_decision d
         where d.org_id = @org_id and d.release_id = @release_id
         order by d.created_at desc, d.id desc
         limit 1
        """;

    /// <summary>The row that already holds this key, read when the insert lost the race.</summary>
    internal const string Winner = """
        select d.id
          from public.release_decision d
         where d.org_id = @org_id
           and d.release_id = @release_id
           and d.policy_revision_id = @policy_revision_id
           and d.inputs_hash = @inputs_hash
        """;

    /// <summary>The project's active policy revision with its release-evidence mode and selector, or no row.</summary>
    internal const string ActivePolicy = """
        select p.id as "Id",
               p.body ->> 'release_evidence' as "Mode",
               p.body -> 'manual_required' as "ManualRequired"
          from public.policy_revision p
         where p.org_id = @org_id and p.project_id = @project_id and p.state = 'active'
        """;

    /// <summary>One policy revision of the project, read to check the candidate revision's release-evidence mode.</summary>
    internal const string PolicyById = """
        select p.id as "Id",
               p.body ->> 'release_evidence' as "Mode",
               p.body -> 'manual_required' as "ManualRequired"
          from public.policy_revision p
         where p.org_id = @org_id and p.project_id = @project_id and p.id = @revision_id
        """;

    /// <summary>One when the sweep's revision is still the project's active revision, so its sweep may continue.</summary>
    internal const string ActiveRevisionExists = """
        select 1
          from public.policy_revision p
         where p.org_id = @org_id and p.project_id = @project_id and p.id = @revision_id and p.state = 'active'
        """;

    /// <summary>
    /// The releases of one keyset page with no decision or whose newest decision was stored under another policy
    /// revision: one lateral probe per release, set-based over the page.
    /// </summary>
    internal const string ReleasesNeedingAggregation = """
        select u.id
          from unnest(@ids::uuid[]) as u(id)
          left join lateral (
              select d.policy_revision_id
                from public.release_decision d
               where d.org_id = @org_id and d.release_id = u.id
               order by d.created_at desc, d.id desc
               limit 1
          ) latest on true
         where latest.policy_revision_id is distinct from @revision_id
         order by u.id
        """;

    /// <summary>
    /// The newest aggregate's verdict and completeness of each named release, driven from the id array and probing
    /// <c>release_decision_release_created_idx</c> once per release, so one page of releases costs one statement.
    /// A release with no aggregate yields no row.
    /// </summary>
    internal const string LatestOfReleases = """
        select u.release_id as "ReleaseId",
               d.decision as "DecisionValue",
               d.completeness as "Completeness"
          from unnest(@ids::uuid[]) as u(release_id)
         cross join lateral (
              select x.decision, x.completeness
                from public.release_decision x
               where x.org_id = @org_id
                 and x.release_id = u.release_id
               order by x.created_at desc, x.id desc
               limit 1
          ) d
        """;

    /// <summary>
    /// The release's newest aggregate: one row from <c>release_decision_release_created_idx</c>, no sort. The read
    /// takes no lock and writes nothing.
    /// </summary>
    internal const string Latest = LatestColumns + LatestWhere + LatestOrder;

    /// <summary>
    /// The same row for a caller that names a project: a decision taken under another project's policy matches nothing.
    /// </summary>
    internal const string LatestOfProject = LatestColumns + LatestWhere + OfProject + LatestOrder;

    /// <summary>One stored aggregate of the release by id, under the same project rule.</summary>
    internal const string ByIdOfProject = LatestColumns + LatestWhere + OfProject + """

           and d.id = @decision_id
        """;

    private const string OfProject = """

           and exists (
                 select 1 from public.policy_revision p
                  where p.org_id = d.org_id and p.id = d.policy_revision_id and p.project_id = @project_id)
        """;

    private const string LatestColumns = """
        select d.id as "Id",
               d.policy_revision_id as "PolicyRevisionId",
               d.component_evaluations::text as "ComponentEvaluations",
               d.completeness as "Completeness",
               d.decision as "DecisionValue",
               d.reasons as "Reasons",
               d.inputs_hash as "InputsHash",
               (d.manual_inputs -> 'revisions')::text as "ManualInputs",
               d.created_at as "CreatedAt"
          from public.release_decision d

        """;

    private const string LatestWhere = """
         where d.org_id = @org_id
           and d.release_id = @release_id
        """;

    private const string LatestOrder = """

         order by d.created_at desc, d.id desc
         limit 1
        """;
}
