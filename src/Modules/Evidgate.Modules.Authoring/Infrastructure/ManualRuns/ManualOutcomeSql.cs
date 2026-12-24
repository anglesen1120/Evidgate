namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The one read model of manual outcomes, as CTE fragments the run summary, the requirement coverage and the report
/// source all compose, so the three can never disagree. A case's outcome is its latest result in a run (the highest
/// <c>seq</c>); across runs only CLOSED runs count, and per manual case the newest of them wins by
/// <c>executed_at desc, seq desc, id desc</c>. A case without a result has a null status and is counted as
/// <c>not_executed</c>, never as passed or skipped. Every fragment is set-based, so the statement count of a caller does
/// not grow with the number of cases.
/// </summary>
internal static class ManualOutcomeSql
{
    /// <summary>
    /// The pinned cases of ONE run, each with its latest result in that run, open or closed: one row per run case with
    /// <c>manual_test_case_id</c> and <c>status</c> (null when nothing was recorded), <c>result_id</c> and
    /// <c>executed_at</c>. The caller defines <c>run_scope(manual_run_id)</c> and passes <c>@org_id</c> and
    /// <c>@project_id</c>.
    /// </summary>
    internal const string RunLatest = """
        run_latest as (
          select rc.manual_run_id, rc.manual_test_case_id, res.id as result_id, res.status, res.executed_at
            from public.manual_run_case rc
            left join lateral (
                  select m.id, m.status, m.executed_at
                    from public.manual_result m
                   where m.org_id = rc.org_id and m.manual_run_case_id = rc.id
                   order by m.seq desc
                   limit 1) res on true
           where rc.org_id = @org_id and rc.project_id = @project_id
             and rc.manual_run_id in (select manual_run_id from run_scope)
        )
        """;

    /// <summary>
    /// The newest recorded outcome of each manual case in <c>scope_cases(case_id)</c> across the CLOSED runs of the
    /// project: one row per case that has a result, with <c>manual_test_case_id</c>, <c>manual_run_id</c>,
    /// <c>result_id</c>, <c>status</c>, <c>executed_at</c> and <c>seq</c>. An open run never appears, and a pinned case
    /// that was never executed contributes nothing, so an older closed run's result is not hidden by a newer run that
    /// skipped recording it. The caller defines <c>scope_cases</c> before this fragment and needs <c>@org_id</c> and
    /// <c>@project_id</c>.
    /// </summary>
    internal const string ClosedLatest = """
        closed_latest as (
          select distinct on (rc.manual_test_case_id)
                 rc.manual_test_case_id, rc.manual_run_id, res.id as result_id, res.status, res.executed_at, res.seq
            from public.manual_run run
            join public.manual_run_case rc
              on rc.org_id = run.org_id and rc.project_id = run.project_id and rc.manual_run_id = run.id
             and rc.manual_test_case_id in (select case_id from scope_cases)
            join lateral (
                  select m.id, m.status, m.executed_at, m.seq
                    from public.manual_result m
                   where m.org_id = rc.org_id and m.manual_run_case_id = rc.id
                   order by m.seq desc
                   limit 1) res on true
           where run.org_id = @org_id and run.project_id = @project_id and run.state = 'closed'
           order by rc.manual_test_case_id, res.executed_at desc, res.seq desc, res.id desc
        )
        """;

    /// <summary>
    /// The count columns over rows aliased <c>o</c> that carry a nullable <c>status</c>: each row once, so a case that
    /// several requirements reach still counts once in a total. A null status is <c>not_executed</c>.
    /// </summary>
    internal const string CountColumns = """
        count(*)::int as total,
        count(*) filter (where o.status = 'passed')::int as passed,
        count(*) filter (where o.status = 'failed')::int as failed,
        count(*) filter (where o.status = 'blocked')::int as blocked,
        count(*) filter (where o.status = 'skipped')::int as skipped,
        count(*) filter (where o.status is null)::int as not_executed
        """;

    /// <summary>
    /// Counts per run for a set of runs, open or closed, in one statement: one row per run with its
    /// <c>manual_run_id</c> and the columns of <see cref="CountColumns"/>. The caller passes <c>@run_ids</c> (text[]),
    /// <c>@org_id</c> and <c>@project_id</c>; a run with no pinned case has no row.
    /// </summary>
    internal const string RunCounts = "with run_scope as (select distinct u::uuid as manual_run_id from unnest(@run_ids::text[]) as u), "
        + RunLatest + """
        select o.manual_run_id,
        """ + CountColumns + """

          from run_latest o
         group by o.manual_run_id
        """;

    /// <summary>The counts object for a row aliased <c>x</c> that has the columns of <see cref="CountColumns"/>.</summary>
    internal const string CountsJson = """
        jsonb_build_object('total', x.total, 'passed', x.passed, 'failed', x.failed, 'blocked', x.blocked,
                           'skipped', x.skipped, 'not_executed', x.not_executed)
        """;

    /// <summary>One run's id, project and state by id within the tenant: the summary's scope and existence check.</summary>
    internal const string RunHeader = """
        select r.id, r.project_id, r.state
          from public.manual_run r
         where r.org_id = @org_id and r.id = @id
        """;

    /// <summary>
    /// One row for the run: <c>counts</c> over every pinned case (each once), and <c>features</c> and
    /// <c>requirements</c> as JSON text with the same counts per group. A feature is the node of the case's current
    /// checklist item; a requirement is a live one linked to the case or to its checklist item (a soft-deleted item
    /// reaches nothing), counted once per case however many ways reach it.
    /// </summary>
    internal const string RunSummary = "with run_scope as (select @manual_run_id::uuid as manual_run_id), " + RunLatest + """
        ,
        case_scope as (
          select o.manual_test_case_id, o.status, m.checklist_item_id
            from run_latest o
            join public.manual_test_case m
              on m.org_id = @org_id and m.project_id = @project_id and m.id = o.manual_test_case_id
        ),
        totals as (
          select

        """ + CountColumns + """

            from run_latest o
        ),
        features as (
          select n.id as feature_node_id, n.title,
        """ + CountColumns + """

            from case_scope o
            join public.checklist_item ci
              on ci.org_id = @org_id and ci.project_id = @project_id and ci.id = o.checklist_item_id
            join public.feature_node n
              on n.org_id = @org_id and n.project_id = @project_id and n.id = ci.feature_node_id
           group by n.id, n.title
        ),
        reach as (
          select l.requirement_id, o.manual_test_case_id, o.status
            from case_scope o
            join public.requirement_link l
              on l.org_id = @org_id and l.project_id = @project_id and l.manual_test_case_id = o.manual_test_case_id
          union
          select l.requirement_id, o.manual_test_case_id, o.status
            from case_scope o
            join public.checklist_item ci
              on ci.org_id = @org_id and ci.project_id = @project_id and ci.id = o.checklist_item_id
             and ci.deleted_at is null
            join public.requirement_link l
              on l.org_id = @org_id and l.project_id = @project_id and l.checklist_item_id = ci.id
        ),
        requirements as (
          select r.id as requirement_id, r.title, r.external_ref,
        """ + CountColumns + """

            from reach o
            join public.requirement r
              on r.org_id = @org_id and r.project_id = @project_id and r.id = o.requirement_id and r.deleted_at is null
           group by r.id, r.title, r.external_ref
        )
        select (select

        """ + CountsJson + """

                  from totals x)::text as counts,
               coalesce((select jsonb_agg(jsonb_build_object(
                                  'feature_node_id', x.feature_node_id, 'title', x.title, 'counts',
        """ + CountsJson + """
        ) order by x.title, x.feature_node_id)
                           from features x), '[]'::jsonb)::text as features,
               coalesce((select jsonb_agg(jsonb_build_object(
                                  'requirement_id', x.requirement_id, 'title', x.title,
                                  'external_ref', x.external_ref, 'counts',
        """ + CountsJson + """
        ) order by x.title, x.requirement_id)
                           from requirements x), '[]'::jsonb)::text as requirements
        """;
}

/// <summary>What <see cref="ManualOutcomeSql.RunHeader"/> returns.</summary>
internal sealed class ManualOutcomeRunRow
{
    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public string State { get; set; } = string.Empty;
}

/// <summary>What <see cref="ManualOutcomeSql.RunCounts"/> returns: one run's counted buckets.</summary>
internal sealed class ManualRunCountsRow
{
    public Guid ManualRunId { get; set; }

    public int Total { get; set; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    public int Blocked { get; set; }

    public int Skipped { get; set; }

    public int NotExecuted { get; set; }
}

/// <summary>What <see cref="ManualOutcomeSql.RunSummary"/> returns: three JSON texts.</summary>
internal sealed class ManualOutcomeSummaryRow
{
    public string Counts { get; set; } = "{}";

    public string Features { get; set; } = "[]";

    public string Requirements { get; set; } = "[]";
}
