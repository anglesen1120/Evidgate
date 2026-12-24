using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements that read what a report is built from. Each source read is ONE statement: the tenant scope runs at
/// READ COMMITTED and cannot take a snapshot level after its first statement, so a single statement is the one
/// consistent point every source kind is read at. Every statement names the organization and the project, so a foreign
/// id matches no row on top of the row level security policy, and every kind is cut at one row over its cap so the job
/// can refuse a too large source instead of truncating it.
/// </summary>
internal static class TestReportSourceSql
{
    /// <summary>How many of the ids are live feature nodes of the project.</summary>
    internal const string CountFeatureNodes = """
        select count(*)::int
          from public.feature_node
         where org_id = @org_id and project_id = @project_id and deleted_at is null and id = any(@ids)
        """;

    /// <summary>How many of the ids are live requirements of the project.</summary>
    internal const string CountRequirements = """
        select count(*)::int
          from public.requirement
         where org_id = @org_id and project_id = @project_id and deleted_at is null and id = any(@ids)
        """;

    /// <summary>The state of one manual run of the project, or null when the id is unknown or foreign.</summary>
    internal const string RunState = """
        select state
          from public.manual_run
         where org_id = @org_id and project_id = @project_id and id = @id
        """;

    /// <summary>
    /// The selected feature nodes, everything below them and the path above them, with the live items, cases,
    /// requirements and links of that tree.
    /// </summary>
    internal const string ReadFeatureNodes = """
        with recursive down as (
          select n.id from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.deleted_at is null and n.id = any(@ids)
          union
          select c.id from public.feature_node c
            join down d on c.parent_id = d.id
           where c.org_id = @org_id and c.project_id = @project_id and c.deleted_at is null
        ),
        tree as (select id from down limit @max_rows + 1),
        items as (
          select i.id, i.feature_node_id, i.title, i.description, i.priority, i.state
            from public.checklist_item i
           where i.org_id = @org_id and i.project_id = @project_id and i.deleted_at is null
             and i.feature_node_id in (select id from tree)
           order by i.id limit @max_rows + 1
        ),
        cases as (
          select c.id, c.checklist_item_id, c.code, c.title, c.description, c.precondition, c.steps, c.priority, c.state
            from public.manual_test_case c
           where c.org_id = @org_id and c.project_id = @project_id and c.deleted_at is null
             and c.checklist_item_id in (select id from items)
           order by c.id limit @max_rows + 1
        ),
        links as (
          select l.id, l.requirement_id, l.requirement_version_id, v.version_no, l.checklist_item_id, l.manual_test_case_id
            from public.requirement_link l
            join public.requirement_version v
              on v.org_id = l.org_id and v.requirement_id = l.requirement_id and v.id = l.requirement_version_id
            join public.requirement r
              on r.org_id = l.org_id and r.project_id = l.project_id and r.id = l.requirement_id and r.deleted_at is null
           where l.org_id = @org_id and l.project_id = @project_id
             and (l.checklist_item_id in (select id from items) or l.manual_test_case_id in (select id from cases))
           order by l.id limit @max_links + 1
        ),
        reqs as (
          select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
                 h.id as version_id, h.version_no, h.body, h.content_hash
            from public.requirement r
            join public.requirement_version h
              on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
           where r.org_id = @org_id and r.project_id = @project_id and r.deleted_at is null
             and (r.id in (select requirement_id from links) or r.feature_node_id in (select id from tree))
           order by r.id limit @max_rows + 1
        ),
        node_seed as (
          select id from tree
          union
          select feature_node_id from reqs where feature_node_id is not null
        ),
        scope_title as (select null::text as title)
        """ + Tree + ClosedPinned + ClosedOutcomes + Rest;

    /// <summary>
    /// The selected requirements at their head, the links that name them, the items and cases those links reach and the
    /// path above every feature node involved.
    /// </summary>
    internal const string ReadRequirements = """
        with recursive reqs as (
          select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
                 h.id as version_id, h.version_no, h.body, h.content_hash
            from public.requirement r
            join public.requirement_version h
              on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
           where r.org_id = @org_id and r.project_id = @project_id and r.deleted_at is null and r.id = any(@ids)
           order by r.id limit @max_rows + 1
        ),
        links as (
          select l.id, l.requirement_id, l.requirement_version_id, v.version_no, l.checklist_item_id, l.manual_test_case_id
            from public.requirement_link l
            join public.requirement_version v
              on v.org_id = l.org_id and v.requirement_id = l.requirement_id and v.id = l.requirement_version_id
           where l.org_id = @org_id and l.project_id = @project_id
             and l.requirement_id in (select id from reqs)
           order by l.id limit @max_links + 1
        ),
        cases as (
          select c.id, c.checklist_item_id, c.code, c.title, c.description, c.precondition, c.steps, c.priority, c.state
            from public.manual_test_case c
           where c.org_id = @org_id and c.project_id = @project_id and c.deleted_at is null
             and (c.id in (select manual_test_case_id from links)
                  or c.checklist_item_id in (select checklist_item_id from links))
           order by c.id limit @max_rows + 1
        ),
        items as (
          select i.id, i.feature_node_id, i.title, i.description, i.priority, i.state
            from public.checklist_item i
           where i.org_id = @org_id and i.project_id = @project_id and i.deleted_at is null
             and (i.id in (select checklist_item_id from links)
                  or i.id in (select checklist_item_id from cases))
           order by i.id limit @max_rows + 1
        ),
        node_seed as (
          select feature_node_id as id from items
          union
          select feature_node_id from reqs where feature_node_id is not null
        ),
        scope_title as (select null::text as title)
        """ + Tree + ClosedPinned + ClosedOutcomes + Rest;

    /// <summary>
    /// A manual_run scope: the closed run's pinned cases with their PINNED version content (so a later edit cannot
    /// change the report), the live items they point at, the live requirements that reach them, and that run's own
    /// results. A case is keyed by its manual case id, unique within the one run, so results, links and bugs join it.
    /// </summary>
    internal const string ReadManualRun = """
        with recursive run as (
          select r.id, r.name from public.manual_run r
           where r.org_id = @org_id and r.project_id = @project_id and r.state = 'closed' and r.id = any(@ids)
        ),
        run_scope as (select id as manual_run_id from run),
        cases as (
          select c.manual_test_case_id as id, (v.content ->> 'checklist_item_id')::uuid as checklist_item_id,
                 v.content ->> 'code' as code, v.content ->> 'title' as title,
                 v.content ->> 'description' as description, v.content ->> 'precondition' as precondition,
                 v.content -> 'steps' as steps, v.content ->> 'priority' as priority, v.content ->> 'state' as state,
                 v.version_no as pinned_version_no, v.content_hash as pinned_hash
            from public.manual_run_case c
            join public.authoring_version v
              on v.org_id = c.org_id and v.project_id = c.project_id and v.id = c.authoring_version_id
           where c.org_id = @org_id and c.project_id = @project_id and c.manual_run_id in (select id from run)
           order by c.manual_test_case_id limit @max_rows + 1
        ),
        items as (
          select i.id, i.feature_node_id, i.title, i.description, i.priority, i.state
            from public.checklist_item i
           where i.org_id = @org_id and i.project_id = @project_id and i.deleted_at is null
             and i.id in (select checklist_item_id from cases)
           order by i.id limit @max_rows + 1
        ),
        links as (
          select l.id, l.requirement_id, l.requirement_version_id, v.version_no, l.checklist_item_id, l.manual_test_case_id
            from public.requirement_link l
            join public.requirement_version v
              on v.org_id = l.org_id and v.requirement_id = l.requirement_id and v.id = l.requirement_version_id
            join public.requirement r
              on r.org_id = l.org_id and r.project_id = l.project_id and r.id = l.requirement_id and r.deleted_at is null
           where l.org_id = @org_id and l.project_id = @project_id
             and (l.manual_test_case_id in (select id from cases) or l.checklist_item_id in (select id from items))
           order by l.id limit @max_links + 1
        ),
        reqs as (
          select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
                 h.id as version_id, h.version_no, h.body, h.content_hash
            from public.requirement r
            join public.requirement_version h
              on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
           where r.org_id = @org_id and r.project_id = @project_id and r.deleted_at is null
             and r.id in (select requirement_id from links)
           order by r.id limit @max_rows + 1
        ),
        node_seed as (
          select feature_node_id as id from items
          union
          select feature_node_id from reqs where feature_node_id is not null
        ),
        scope_title as (select name as title from run)
        """ + Tree + RunPinned + RunOutcomes + Rest;

    /// <summary>
    /// A release scope: the cases of the release's closed manual runs, pinned as the run that gave the latest result
    /// read them, plus the live manual cases linked to an automated case that ran for one of its components; the live
    /// requirements that reach any of them; and the results of those closed runs only.
    /// </summary>
    internal const string ReadRelease = """
        with recursive release_latest as (
          select distinct on (rc.manual_test_case_id)
                 rc.manual_test_case_id as case_id, rc.authoring_version_id, res.status
            from public.manual_run run
            join public.manual_run_case rc
              on rc.org_id = run.org_id and rc.project_id = run.project_id and rc.manual_run_id = run.id
            left join lateral (
                  select m.id, m.status, m.executed_at, m.seq
                    from public.manual_result m
                   where m.org_id = rc.org_id and m.manual_run_case_id = rc.id
                   order by m.seq desc
                   limit 1) res on true
           where run.org_id = @org_id and run.project_id = @project_id and run.state = 'closed'
             and run.release_id = any(@ids)
           order by rc.manual_test_case_id, res.executed_at desc nulls last, res.seq desc nulls last,
                    res.id desc nulls last, run.id desc
        ),
        case_links as (
          select m.test_case_id, m.manual_test_case_id
            from public.manual_case_link m
           where m.org_id = @org_id and m.project_id = @project_id and m.test_case_id = any(@test_case_ids)
           order by m.test_case_id, m.manual_test_case_id limit @max_links + 1
        ),
        pinned_cases as (
          select l.case_id as id, (v.content ->> 'checklist_item_id')::uuid as checklist_item_id,
                 v.content ->> 'code' as code, v.content ->> 'title' as title,
                 v.content ->> 'description' as description, v.content ->> 'precondition' as precondition,
                 v.content -> 'steps' as steps, v.content ->> 'priority' as priority, v.content ->> 'state' as state,
                 v.version_no as pinned_version_no, v.content_hash as pinned_hash
            from release_latest l
            join public.authoring_version v
              on v.org_id = @org_id and v.project_id = @project_id and v.id = l.authoring_version_id
        ),
        linked_cases as (
          select c.id, c.checklist_item_id, c.code, c.title, c.description, c.precondition, c.steps, c.priority, c.state,
                 av.version_no as pinned_version_no, av.content_hash as pinned_hash
            from public.manual_test_case c
            left join lateral (
              select v.version_no, v.content_hash
                from public.authoring_version v
               where v.org_id = @org_id and v.project_id = @project_id
                 and v.entity_kind = 'manual_test_case' and v.entity_id = c.id
               order by v.version_no desc limit 1
            ) av on true
           where c.org_id = @org_id and c.project_id = @project_id and c.deleted_at is null
             and c.id in (select manual_test_case_id from case_links)
             and c.id not in (select case_id from release_latest)
        ),
        cases as (
          select u.* from (select * from pinned_cases union all select * from linked_cases) u
           order by u.id limit @max_rows + 1
        ),
        items as (
          select i.id, i.feature_node_id, i.title, i.description, i.priority, i.state
            from public.checklist_item i
           where i.org_id = @org_id and i.project_id = @project_id and i.deleted_at is null
             and i.id in (select checklist_item_id from cases)
           order by i.id limit @max_rows + 1
        ),
        links as (
          select l.id, l.requirement_id, l.requirement_version_id, v.version_no, l.checklist_item_id, l.manual_test_case_id
            from public.requirement_link l
            join public.requirement_version v
              on v.org_id = l.org_id and v.requirement_id = l.requirement_id and v.id = l.requirement_version_id
            join public.requirement r
              on r.org_id = l.org_id and r.project_id = l.project_id and r.id = l.requirement_id and r.deleted_at is null
           where l.org_id = @org_id and l.project_id = @project_id
             and (l.manual_test_case_id in (select id from cases) or l.checklist_item_id in (select id from items))
           order by l.id limit @max_links + 1
        ),
        reqs as (
          select r.id, r.kind, r.title, r.external_ref, r.feature_node_id, r.parent_requirement_id,
                 h.id as version_id, h.version_no, h.body, h.content_hash
            from public.requirement r
            join public.requirement_version h
              on h.org_id = r.org_id and h.requirement_id = r.id and h.version_no = r.head_version_no
           where r.org_id = @org_id and r.project_id = @project_id and r.deleted_at is null
             and r.id in (select requirement_id from links)
           order by r.id limit @max_rows + 1
        ),
        node_seed as (
          select feature_node_id as id from items
          union
          select feature_node_id from reqs where feature_node_id is not null
        ),
        scope_title as (select null::text as title)
        """ + Tree + RunPinned + ReleaseOutcomes + Rest + """
        ,
          (select coalesce(jsonb_agg(jsonb_build_object(
              'test_case_id', k.test_case_id, 'manual_test_case_id', k.manual_test_case_id)
              order by k.test_case_id, k.manual_test_case_id), '[]'::jsonb)::text from case_links k) as case_links
        """;

    /// <summary>The path above the seed nodes and the live nodes on it.</summary>
    private const string Tree = """
        ,
        up as (
          select n.id, n.parent_id from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.id in (select id from node_seed)
          union
          select p.id, p.parent_id from public.feature_node p
            join up u on p.id = u.parent_id
           where p.org_id = @org_id and p.project_id = @project_id
        ),
        nodes as (
          select n.id, n.parent_id, n.kind, n.title, n.position
            from public.feature_node n
           where n.org_id = @org_id and n.project_id = @project_id and n.deleted_at is null
             and n.id in (select id from up)
           order by n.id limit @max_rows + 1
        )
        """;

    /// <summary>The latest authoring version of every case, for the scopes that read live cases.</summary>
    private const string ClosedPinned = """
        ,
        pinned as (
          select c.*, av.version_no as pinned_version_no, av.content_hash as pinned_hash
            from cases c
            left join lateral (
              select v.version_no, v.content_hash
                from public.authoring_version v
               where v.org_id = @org_id and v.project_id = @project_id
                 and v.entity_kind = 'manual_test_case' and v.entity_id = c.id
               order by v.version_no desc limit 1
            ) av on true
        )
        """;

    /// <summary>
    /// The latest result of each case across the project's CLOSED runs, for the scopes that read live cases: an open
    /// run never appears and a case with no result in a closed run has no row here (the builders count it not executed).
    /// </summary>
    private const string ClosedOutcomes = """
        ,
        scope_cases as (select id as case_id from cases),
        """ + ManualOutcomeSql.ClosedLatest + """
        ,
        manual_results as (select c.manual_test_case_id as case_id, c.status from closed_latest c)
        """;

    /// <summary>The pinned cases already carry their version, so nothing is looked up again.</summary>
    private const string RunPinned = """
        ,
        pinned as (select c.* from cases c)
        """;

    /// <summary>The run's own latest results: an open run's results never enter a report.</summary>
    private const string RunOutcomes = """
        ,
        """ + ManualOutcomeSql.RunLatest + """
        ,
        manual_results as (
          select l.manual_test_case_id as case_id, l.status from run_latest l where l.status is not null
        )
        """;

    /// <summary>The latest results of the release's own closed runs.</summary>
    private const string ReleaseOutcomes = """
        ,
        manual_results as (
          select l.case_id, l.status from release_latest l where l.status is not null
        )
        """;

    /// <summary>
    /// The shared end of every read: open bugs, the size of what the arrays will carry, and the one row of JSON
    /// arrays. Arrays are ordered by id, so the same data always reads the same.
    /// </summary>
    private const string Rest = """
        ,
        -- Open bugs of a case: linked to it directly or to an automated test the case is linked to. The union keeps one
        -- row per (case, item); a closed, removed or non-bug item is not shown. Cut per case, then once over the row cap.
        bug_pairs as (
          select c.id as case_id, k.tracker_item_id
            from pinned c
            join public.tracker_item_link k
              on k.org_id = @org_id and k.project_id = @project_id and k.manual_test_case_id = c.id
          union
          select c.id, k.tracker_item_id
            from pinned c
            join public.manual_case_link m
              on m.org_id = @org_id and m.project_id = @project_id and m.manual_test_case_id = c.id
            join public.tracker_item_link k
              on k.org_id = @org_id and k.project_id = @project_id and k.test_case_id = m.test_case_id
        ),
        bug_ranked as (
          select p.case_id, i.id as item_id, cn.provider, i.provider_key, i.title, i.url, i.is_open,
                 row_number() over (partition by p.case_id order by i.provider_key, i.id) as rank_in_case
            from bug_pairs p
            join public.tracker_item i
              on i.org_id = @org_id and i.project_id = @project_id and i.id = p.tracker_item_id
            join public.tracker_connection cn
              on cn.org_id = i.org_id and cn.project_id = i.project_id and cn.id = i.connection_id
           where i.kind = 'bug' and i.removed_at is null and i.is_open is distinct from false
        ),
        bugs as (
          select r.case_id, r.item_id, r.provider, r.provider_key, r.title, r.url, r.is_open
            from bug_ranked r
           where r.rank_in_case <= @max_case_bugs
           order by r.case_id, r.provider_key, r.item_id limit @max_rows + 1
        ),
        -- Uncompressed size of what the arrays below will carry, summed before any JSON is built (pg_column_size would
        -- count a compressed value at its stored size). Each row adds 160 bytes for its ids and keys.
        sizes as (
          select (select coalesce(sum(160 + octet_length(x.title)), 0) from nodes x)
               + (select coalesce(sum(160 + octet_length(x.title) + coalesce(octet_length(x.description), 0)), 0) from items x)
               + (select coalesce(sum(160 + octet_length(x.title) + coalesce(octet_length(x.description), 0)
                                      + coalesce(octet_length(x.precondition), 0) + octet_length(x.steps::text)), 0) from pinned x)
               + (select coalesce(sum(160 + octet_length(x.title) + octet_length(x.body)
                                      + coalesce(octet_length(x.external_ref), 0)), 0) from reqs x)
               + (select count(*) * 160 from links x)
              + (select coalesce(sum(160 + octet_length(x.provider) + octet_length(x.provider_key)
                                     + coalesce(octet_length(x.title), 0) + coalesce(octet_length(x.url), 0)), 0) from bugs x)
              + (select count(*) * 160 from manual_results x) as bytes
        )
        select
          (select bytes from sizes)::bigint as bytes,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'id', n.id, 'parent_id', n.parent_id, 'kind', n.kind, 'title', n.title, 'position', n.position)
              order by n.id), '[]'::jsonb)::text from nodes n) end as nodes,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'id', i.id, 'feature_node_id', i.feature_node_id, 'title', i.title, 'description', i.description,
              'priority', i.priority, 'state', i.state) order by i.id), '[]'::jsonb)::text from items i) end as items,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'id', c.id, 'checklist_item_id', c.checklist_item_id, 'code', c.code, 'title', c.title,
              'description', c.description, 'precondition', c.precondition, 'steps', c.steps,
              'priority', c.priority, 'state', c.state, 'version_no', c.pinned_version_no,
              'content_hash', c.pinned_hash) order by c.id), '[]'::jsonb)::text from pinned c) end as cases,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'id', r.id, 'kind', r.kind, 'title', r.title, 'external_ref', r.external_ref,
              'feature_node_id', r.feature_node_id, 'parent_requirement_id', r.parent_requirement_id,
              'version_id', r.version_id, 'version_no', r.version_no, 'body', r.body,
              'content_hash', r.content_hash) order by r.id), '[]'::jsonb)::text from reqs r) end as requirements,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'id', l.id, 'requirement_id', l.requirement_id, 'requirement_version_id', l.requirement_version_id,
              'requirement_version_no', l.version_no, 'checklist_item_id', l.checklist_item_id,
              'manual_test_case_id', l.manual_test_case_id) order by l.id), '[]'::jsonb)::text from links l) end as links,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'case_id', b.case_id, 'item_id', b.item_id, 'provider', b.provider, 'key', b.provider_key,
              'title', b.title, 'url', b.url, 'is_open', b.is_open) order by b.case_id, b.provider_key, b.item_id), '[]'::jsonb)::text from bugs b) end as bugs,
          case when (select bytes from sizes) > @max_bytes then '[]' else (select coalesce(jsonb_agg(jsonb_build_object(
              'case_id', m.case_id, 'status', m.status) order by m.case_id), '[]'::jsonb)::text from manual_results m) end as manual_results,
          (select title from scope_title) as scope_title
        """;
}
