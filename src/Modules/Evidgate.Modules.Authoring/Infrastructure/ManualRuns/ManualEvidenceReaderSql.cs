namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The two bounded, set-based reads of the manual-evidence reader: a release's frozen revisions in close order and
/// the live cases of a selector, each with the newest authoring version of the case.
/// </summary>
internal static class ManualEvidenceReaderSql
{
    /// <summary>
    /// The revisions bound to one release, ordered by close time and then id. The caller asks for one more than its
    /// limit, so an over-bound release is reported rather than truncated; an unreadable revision carries no results,
    /// and only the three members the rules use leave the database.
    /// </summary>
    internal const string BoundRevisions = """
        select v.id as revision_id, v.manual_run_id, v.release_components_hash, v.content_hash,
               v.closed_at, coalesce(v.canonical_version in (1, 2), false) as readable,
               case when coalesce(v.canonical_version in (1, 2), false) then (
                 select coalesce(jsonb_agg(jsonb_build_object(
                          'manual_test_case_id', r.value -> 'manual_test_case_id',
                          'authoring_version_id', r.value -> 'authoring_version_id',
                          'status', r.value -> 'status') order by r.ordinality), '[]')::text
                   from jsonb_array_elements(v.results) with ordinality as r(value, ordinality)
               ) else '[]' end as results
          from public.manual_evidence_revision v
         where v.org_id = @org_id and v.project_id = @project_id and v.release_id = @release_id
         order by v.closed_at, v.id
         limit @limit
        """;

    /// <summary>
    /// The required cases of the selector: the union of the requested nodes' subtrees and the requested
    /// requirements' linked cases, or every case of the project when only the priority floor is given, filtered to
    /// live non-retired cases at or above the floor. The gate row reports whether every requested id resolved.
    /// </summary>
    internal const string RequiredCases = $"""
        {ManualRunCreateSql.SubtreeOfNodes},
        {ManualRunCreateSql.RequirementLinks},
        found_nodes as (
          select count(*)::int as n from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.id = any(@node_ids::uuid[])
             and n.deleted_at is null
        ),
        found_requirements as (
          {ManualRunCreateSql.FoundRequirements}
        ),
        gate as (
          select (select n from found_nodes) = @expected_nodes
             and (select n from found_requirements) = @expected_requirements as resolved
        ),
        cand as (
          {ManualRunCreateSql.NodeCandidates}
          union
          {ManualRunCreateSql.RequirementCandidates}
          union
          select t.id, t.state, t.code, t.priority
            from public.manual_test_case t
           where @priority_only
             and t.org_id = @org_id and t.project_id = @project_id and t.deleted_at is null
        ),
        eligible as (
          select c.id
            from cand c
           where c.state <> 'retired'
             and (@min_priority::text is null
                  or (case c.priority when 'critical' then 4 when 'high' then 3 when 'medium' then 2 when 'low' then 1 else 0 end)
                     >= (case @min_priority::text when 'critical' then 4 when 'high' then 3 when 'medium' then 2 when 'low' then 1 else 5 end))
        ),
        picked as (
          select e.id as case_id,
                 (select v.id
                    from public.authoring_version v
                   where v.org_id = @org_id and v.project_id = @project_id
                     and v.entity_kind = 'manual_test_case' and v.entity_id = e.id
                   order by v.version_no desc
                   limit 1) as version_id
            from eligible e
           order by e.id
           limit @limit
        )
        select g.resolved as selector_resolved, p.case_id, p.version_id
          from gate g
          left join picked p on true
         order by p.case_id
        """;
}

/// <summary>One frozen revision read for a release.</summary>
internal sealed class ManualEvidenceRevisionRow
{
    public Guid RevisionId { get; set; }

    public Guid ManualRunId { get; set; }

    public string? ReleaseComponentsHash { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public DateTimeOffset ClosedAt { get; set; }

    public bool Readable { get; set; }

    public string Results { get; set; } = "[]";
}

/// <summary>One required case row, or the gate row with null case columns when the selector found none.</summary>
internal sealed class ManualEvidenceRequiredRow
{
    public bool SelectorResolved { get; set; }

    public Guid? CaseId { get; set; }

    public Guid? VersionId { get; set; }
}
