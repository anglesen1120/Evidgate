namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The create of a run as one statement per selection mode: the candidate cases, the count of what the selection held,
/// the run row and every pinned case are one snapshot, so a case that changes state while the request runs is either
/// in or out as a whole, and the cap is judged on the rows that are written.
/// </summary>
/// <remarks>
/// <para>
/// Each mode supplies <c>cand</c> (live cases of the project: id, state, code, priority) and <c>found</c> (how many of
/// the ids the caller named are live in the project; a node, a requirement or a case outside it is a miss). The shared
/// tail counts per state, inserts the run only when every named id was found and between one and <c>@max_cases</c>
/// approved cases remain, and inserts the pinned cases. The pin is the highest <c>version_no</c> of the case, read here.
/// </para>
/// <para>
/// Order of positions, for every mode: case code by prefix, then by the number in it, then id. Three selections that
/// name the same cases therefore pin them at the same positions.
/// </para>
/// </remarks>
internal static class ManualRunCreateSql
{
    /// <summary>The most approved cases one run pins.</summary>
    internal const int MaxCases = 500;

    private const string Tail = """
        , tally as (
          select count(*) filter (where state = 'approved')::int as executable,
                 count(*) filter (where state = 'retired')::int as retired,
                 count(*) filter (where state = 'draft')::int as not_approved
            from cand
        ),
        gate as (
          select ((select n from found) = @expected) as visible, t.executable, t.retired, t.not_approved
            from tally t
        ),
        run as (
          insert into public.manual_run
            (id, org_id, project_id, name, build_label, environment_revision_id, release_id, created_by)
          select @run_id, @org_id, @project_id, @name, @build_label, @environment_revision_id::uuid,
                 @release_id::uuid, @created_by::uuid
            from gate g
           where g.visible and g.executable between 1 and @max_cases
          returning id
        ),
        versions as (
          select c.id as case_id, c.code, v.id as version_id
            from cand c
            left join lateral (
              select av.id
                from public.authoring_version av
               where av.org_id = @org_id and av.project_id = @project_id
                 and av.entity_kind = 'manual_test_case' and av.entity_id = c.id
               order by av.version_no desc
               limit 1
            ) v on true
           where c.state = 'approved' and exists (select 1 from run)
        ),
        pinned as (
          select p.case_id, p.version_id,
                 (row_number() over (
                    order by split_part(p.code, '-', 1) collate "C", split_part(p.code, '-', 2)::bigint, p.case_id))::int
                   as position
            from versions p
           where p.version_id is not null
        ),
        inserted as (
          insert into public.manual_run_case
            (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
          select uuidv7(), @org_id, @project_id, @run_id, p.case_id, p.version_id, p.position
            from pinned p
          returning id, manual_test_case_id, authoring_version_id, position
        )
        select g.visible, g.executable, g.retired, g.not_approved,
               (select count(*)::int from versions v where v.version_id is null) as unversioned,
               i.id as run_case_id, i.manual_test_case_id, i.authoring_version_id, i.position
          from gate g
          left join inserted i on true
         order by i.position
        """;

    // The candidate selection below is shared with the release decision's manual-evidence reader, which names several
    // nodes and requirements at once; only the way the subtree starts differs.
    private const string SubtreeStart = """
        with recursive subtree as (
          select n.id
            from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.deleted_at is null and
        """;

    private const string SubtreeDescent = """
          union all
          select c.id
            from public.feature_node c
            join subtree s on c.parent_id = s.id
           where c.org_id = @org_id and c.project_id = @project_id and c.deleted_at is null
        )
        """;

    /// <summary>The subtree of the one node a run is created from.</summary>
    private const string SubtreeOfNode = $"""
        {SubtreeStart} n.id = @node_id::uuid
        {SubtreeDescent}
        """;

    /// <summary>The subtrees of every node in <c>@node_ids</c>.</summary>
    internal const string SubtreeOfNodes = $"""
        {SubtreeStart} n.id = any(@node_ids::uuid[])
        {SubtreeDescent}
        """;

    /// <summary>The cases of the checklist items in <c>subtree</c>: id, state, code and priority.</summary>
    internal const string NodeCandidates = """
        select t.id, t.state, t.code, t.priority
          from public.manual_test_case t
          join public.checklist_item i
            on i.org_id = t.org_id and i.project_id = t.project_id and i.id = t.checklist_item_id
         where t.org_id = @org_id and t.project_id = @project_id and t.deleted_at is null
           and i.deleted_at is null
           and i.feature_node_id in (select id from subtree)
        """;

    /// <summary>The links of the live requirements in <c>@ids</c>.</summary>
    internal const string RequirementLinks = """
        links as (
          select l.checklist_item_id, l.manual_test_case_id
            from public.requirement_link l
            join public.requirement r
              on r.org_id = l.org_id and r.project_id = l.project_id and r.id = l.requirement_id
           where l.org_id = @org_id and l.project_id = @project_id and l.requirement_id = any(@ids::uuid[])
             and r.deleted_at is null
        )
        """;

    /// <summary>How many of <c>@ids</c> are live requirements of the project.</summary>
    internal const string FoundRequirements = """
        select count(*)::int as n from public.requirement r
         where r.org_id = @org_id and r.project_id = @project_id and r.id = any(@ids::uuid[])
           and r.deleted_at is null
        """;

    /// <summary>The cases of <c>links</c>, direct or through a linked checklist item: id, state, code and priority.</summary>
    internal const string RequirementCandidates = """
        select t.id, t.state, t.code, t.priority
          from public.manual_test_case t
          join links l on l.manual_test_case_id = t.id
         where t.org_id = @org_id and t.project_id = @project_id and t.deleted_at is null
        union
        select t.id, t.state, t.code, t.priority
          from public.manual_test_case t
          join links l on l.checklist_item_id = t.checklist_item_id
          join public.checklist_item i
            on i.org_id = t.org_id and i.project_id = t.project_id and i.id = t.checklist_item_id
         where t.org_id = @org_id and t.project_id = @project_id and t.deleted_at is null
           and i.deleted_at is null
        """;

    /// <summary>Every live case under a node and its subtree.</summary>
    internal const string ByNode = $"""
        {SubtreeOfNode},
        found as (
          select count(*)::int as n from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.id = @node_id::uuid and n.deleted_at is null
        ),
        cand as (
          {NodeCandidates}
        )
        {Tail}
        """;

    /// <summary>The cases linked to the requirements, directly or through a linked checklist item.</summary>
    internal const string ByRequirements = $"""
        with {RequirementLinks},
        found as (
          {FoundRequirements}
        ),
        cand as (
          {RequirementCandidates}
        )
        {Tail}
        """;

    /// <summary>The cases the caller named; a missing or deleted one is a miss.</summary>
    internal const string ByCases = """
        with cand as (
          select t.id, t.state, t.code
            from public.manual_test_case t
           where t.org_id = @org_id and t.project_id = @project_id and t.id = any(@ids::uuid[])
             and t.deleted_at is null
        ),
        found as (select count(*)::int as n from cand)
        """ + Tail;
}

/// <summary>One row of the create statement: the gate counts, repeated, and one pinned case when there is one.</summary>
internal sealed class ManualRunCreateRow
{
    public bool Visible { get; set; }

    public int Executable { get; set; }

    public int Retired { get; set; }

    public int NotApproved { get; set; }

    public int Unversioned { get; set; }

    public Guid? RunCaseId { get; set; }

    public Guid? ManualTestCaseId { get; set; }

    public Guid? AuthoringVersionId { get; set; }

    public int? Position { get; set; }
}
