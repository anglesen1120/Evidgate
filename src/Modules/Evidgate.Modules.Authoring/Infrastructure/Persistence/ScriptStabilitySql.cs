namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements of script stability: the script lock, its pending pins, the evidence write, the history and the
/// state move. Every statement runs inside the caller's tenant transaction and sees only its org.
/// </summary>
internal static class ScriptStabilitySql
{
    /// <summary>
    /// Locks the script row <c>FOR NO KEY UPDATE</c> before anything else is read, so two refreshes of one script
    /// serialize and a concurrent approval's <c>FOR SHARE</c> waits here; the left join keeps a script without an
    /// approved revision visible.
    /// </summary>
    internal const string ScriptForNoKeyUpdate = """
        select g.id as script_id, g.state, g.version, g.unbound_count, g.activated_at,
               r.content_hash as revision_hash, r.test_case_id, r.approved_at
          from public.generated_script g
          left join public.script_revision r
            on r.org_id = g.org_id and r.project_id = g.project_id and r.script_id = g.id
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @script_id
           for no key update of g
        """;

    /// <summary>
    /// Up to 200 pending pins of the script, oldest check first, row-locked <c>FOR UPDATE</c> before the facts are
    /// read so a reconciler that requeues one cannot lose the delete to a concurrent commit.
    /// </summary>
    internal const string PendingPins = """
        select p.run_id, pn.content_hash
          from public.script_run_pending p
          join public.script_run_pin pn
            on pn.org_id = p.org_id
           and pn.project_id = p.project_id
           and pn.run_id = p.run_id
           and pn.script_id = p.script_id
         where p.org_id = @org_id
           and p.project_id = @project_id
           and p.script_id = @script_id
         order by p.checked_at, p.run_id
         limit 200
           for update of p
        """;

    /// <summary>
    /// Inserts one evidence row per finished pin; a row already projected for the same evidence revision is skipped
    /// by the unique key on run and evidence revision, so a replay or a lost race adds nothing.
    /// </summary>
    internal const string InsertEvidence = """
        insert into public.generated_script_run
          (org_id, project_id, script_id, run_id, evidence_revision_id, revision_no, outcome, reason,
           run_origin, test_commit, environment_revision_id, components_hash, case_revision_id, attempt_no,
           finished_at)
        select @org_id, @project_id, @script_id, r.run_id, r.evidence_revision_id, r.revision_no, r.outcome,
               r.reason, r.run_origin, r.test_commit, r.environment_revision_id, r.components_hash,
               r.case_revision_id, r.attempt_no, r.finished_at
          from jsonb_to_recordset(@rows::jsonb) as r(
            run_id uuid, evidence_revision_id uuid, revision_no integer, outcome text, reason text,
            run_origin text, test_commit text, environment_revision_id uuid, components_hash text,
            case_revision_id uuid, attempt_no integer, finished_at timestamptz)
        on conflict (org_id, script_id, run_id, evidence_revision_id) do nothing
        """;

    /// <summary>Removes the pending rows of the runs that are final now (written or canceled).</summary>
    internal const string DeletePending = """
        delete from public.script_run_pending
         where org_id = @org_id
           and project_id = @project_id
           and script_id = @script_id
           and run_id = any(@run_ids::uuid[])
        """;

    /// <summary>Marks the pending rows of runs that are still not final, so the sweep looks at them again later.</summary>
    internal const string TouchPending = """
        update public.script_run_pending
           set checked_at = clock_timestamp()
         where org_id = @org_id
           and project_id = @project_id
           and script_id = @script_id
           and run_id = any(@run_ids::uuid[])
        """;

    /// <summary>
    /// The counted history: the newest evidence revision of each run, excluded runs hidden, newest 100 by finish
    /// time (revision 1's instant) then run id. The index on the finish time ends the walk at the limit. Each run
    /// carries when its first non-green result since its last green one was recorded, which tells a result the
    /// activation knew from one that arrived after it.
    /// </summary>
    internal const string History = """
        select e.run_id, e.outcome, e.test_commit, e.environment_revision_id, e.components_hash,
               e.case_revision_id,
               coalesce((select min(f.created_at)
                           from public.generated_script_run f
                          where f.org_id = e.org_id and f.script_id = e.script_id and f.run_id = e.run_id
                            and f.outcome in ('retry_green', 'red')
                            and f.revision_no > coalesce((select max(g.revision_no)
                                                            from public.generated_script_run g
                                                           where g.org_id = e.org_id and g.script_id = e.script_id
                                                             and g.run_id = e.run_id and g.outcome = 'green'), 0)),
                        e.created_at) as known_at
          from public.generated_script_run e
         where e.org_id = @org_id
           and (@project_id::uuid is null or e.project_id = @project_id::uuid)
           and e.script_id = @script_id
           and e.outcome <> 'excluded'
           and not exists (select 1
                             from public.generated_script_run n
                            where n.org_id = e.org_id and n.script_id = e.script_id
                              and n.run_id = e.run_id and n.revision_no > e.revision_no)
         order by e.finished_at desc, e.run_id desc
         limit 100
        """;

    /// <summary>
    /// Per script of a list page: the newest counted run's build and the outcomes of the last three runs of that
    /// build among the newest 100 counted runs, newest first, all in one statement.
    /// </summary>
    internal const string Summaries = """
        select s.script_id, n.test_commit, n.environment_revision_id, n.components_hash, n.case_revision_id,
               array(
                 select c.outcome
                   from (select e.run_id, e.outcome, e.test_commit, e.environment_revision_id,
                                e.components_hash, e.case_revision_id, e.finished_at
                           from public.generated_script_run e
                          where e.org_id = @org_id
                            and (@project_id::uuid is null or e.project_id = @project_id::uuid)
                            and e.script_id = s.script_id
                            and e.outcome <> 'excluded'
                            and not exists (select 1
                                              from public.generated_script_run n
                                             where n.org_id = e.org_id and n.script_id = e.script_id
                                               and n.run_id = e.run_id and n.revision_no > e.revision_no)
                          order by e.finished_at desc, e.run_id desc
                          limit 100) c
                  where c.test_commit = n.test_commit
                    and c.environment_revision_id = n.environment_revision_id
                    and c.components_hash = n.components_hash
                    and c.case_revision_id = n.case_revision_id
                  order by c.finished_at desc, c.run_id desc
                  limit 3) as outcomes
          from unnest(@script_ids::uuid[]) as s(script_id)
          left join lateral (
            select e.test_commit, e.environment_revision_id, e.components_hash, e.case_revision_id
              from public.generated_script_run e
             where e.org_id = @org_id
               and (@project_id::uuid is null or e.project_id = @project_id::uuid)
               and e.script_id = s.script_id
               and e.outcome <> 'excluded'
               and not exists (select 1
                                 from public.generated_script_run n
                                where n.org_id = e.org_id and n.script_id = e.script_id
                                  and n.run_id = e.run_id and n.revision_no > e.revision_no)
             order by e.finished_at desc, e.run_id desc
             limit 1) n on true
        """;

    /// <summary>
    /// The detail runs: the newest evidence revision of each run of the script, excluded ones included, newest 20
    /// by finish time, each with the revision hash its run pinned.
    /// </summary>
    internal const string DetailRuns = """
        select e.run_id, e.outcome, e.reason, e.run_origin, p.content_hash as script_revision_hash,
               e.test_commit, e.environment_revision_id, e.attempt_no, e.finished_at
          from public.generated_script_run e
          join public.script_run_pin p
            on p.org_id = e.org_id
           and p.run_id = e.run_id
           and p.script_id = e.script_id
         where e.org_id = @org_id
           and (@project_id::uuid is null or e.project_id = @project_id::uuid)
           and e.script_id = @script_id
           and not exists (select 1
                             from public.generated_script_run n
                            where n.org_id = e.org_id and n.script_id = e.script_id
                              and n.run_id = e.run_id and n.revision_no > e.revision_no)
         order by e.finished_at desc, e.run_id desc
         limit 20
        """;

    /// <summary>
    /// The first-approved script of every lineage whose first approval falls in the half-open window. A lineage is
    /// project, manual case, case version and environment name, so every approval before the window's end is read:
    /// one approved before the window keeps its lineage out however often it is rewritten inside it.
    /// </summary>
    internal const string FirstApprovedScripts = """
        select f.script_id
          from (select distinct on (r.project_id, r.manual_test_case_id, r.manual_case_version_no, g.environment_name)
                       r.script_id, r.approved_at
                  from public.script_revision r
                  join public.generated_script g
                    on g.org_id = r.org_id and g.project_id = r.project_id and g.id = r.script_id
                 where r.org_id = @org_id
                   and r.approved_at < @to
                 order by r.project_id, r.manual_test_case_id, r.manual_case_version_no, g.environment_name,
                          r.approved_at, r.id) f
         where f.approved_at >= @from
        """;

    /// <summary>
    /// The counted rows that can activate one of the given scripts, in the order of <see cref="History"/> but without
    /// its 100-run window: before activation a streak belongs to one build, so a build with fewer green rows than the
    /// policy requires cannot activate and does not touch another build's streak.
    /// </summary>
    internal const string ActivatingRuns = """
        select c.script_id, c.run_id, c.outcome, c.test_commit, c.environment_revision_id, c.components_hash,
               c.case_revision_id
          from (select l.*,
                       count(*) filter (where l.outcome = 'green') over (
                         partition by l.script_id, l.test_commit, l.environment_revision_id, l.components_hash,
                                      l.case_revision_id) as greens
                  from (select e.script_id, e.run_id, e.outcome, e.test_commit, e.environment_revision_id,
                               e.components_hash, e.case_revision_id, e.finished_at, e.revision_no,
                               max(e.revision_no) over (partition by e.script_id, e.run_id) as newest_revision_no
                          from public.generated_script_run e
                         where e.org_id = @org_id
                           and e.script_id = any(@script_ids::uuid[])) l
                 where l.revision_no = l.newest_revision_no
                   and l.outcome <> 'excluded') c
         where c.greens >= @greens
         order by c.script_id, c.finished_at desc, c.run_id desc
        """;

    /// <summary>Moves the script state and returns the version after the move; the guard stamps the transition.</summary>
    internal const string UpdateState = """
        update public.generated_script
           set state = @state
         where org_id = @org_id
           and project_id = @project_id
           and id = @script_id
        returning version
        """;

    /// <summary>Retires a flaky script with its closed reason and returns the new version; the guard stamps retired_at.</summary>
    internal const string Retire = """
        update public.generated_script
           set state = 'retired', retire_reason = @reason
         where org_id = @org_id
           and project_id = @project_id
           and id = @script_id
           and state = 'flaky'
        returning version
        """;

    /// <summary>
    /// Moves every pending pin of one script past the sweep's fire start, so a script that keeps failing cannot hold
    /// the due set and starve the others.
    /// </summary>
    internal const string TouchAllPending = """
        update public.script_run_pending
           set checked_at = clock_timestamp()
         where org_id = @org_id
           and project_id = @project_id
           and script_id = @script_id
        """;
}

/// <summary>One script as the stability evaluation locks it, with its revision when one was approved.</summary>
internal sealed class ScriptStabilityScriptRow
{
    public Guid ScriptId { get; set; }

    public string State { get; set; } = string.Empty;

    public int Version { get; set; }

    public int UnboundCount { get; set; }

    public DateTimeOffset? ActivatedAt { get; set; }

    public string? RevisionHash { get; set; }

    public Guid? TestCaseId { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }
}

/// <summary>One pending pin of the script with the hash it pinned.</summary>
internal sealed class ScriptStabilityPendingRow
{
    public Guid RunId { get; set; }

    public string ContentHash { get; set; } = string.Empty;
}

/// <summary>One counted run of the history read.</summary>
internal sealed class ScriptStabilityHistoryRow
{
    /// <summary>Set only by a read over several scripts.</summary>
    public Guid ScriptId { get; set; }

    public Guid RunId { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public string? TestCommit { get; set; }

    public Guid? EnvironmentRevisionId { get; set; }

    public string? ComponentsHash { get; set; }

    public Guid? CaseRevisionId { get; set; }

    public DateTimeOffset KnownAt { get; set; }
}

/// <summary>One script of the summaries read: its newest build and the outcomes of that build's last runs.</summary>
internal sealed class ScriptStabilitySummaryRow
{
    public Guid ScriptId { get; set; }

    public string? TestCommit { get; set; }

    public Guid? EnvironmentRevisionId { get; set; }

    public string? ComponentsHash { get; set; }

    public Guid? CaseRevisionId { get; set; }

    public string[]? Outcomes { get; set; }
}

/// <summary>One run of the detail read with the revision hash its run pinned.</summary>
internal sealed class ScriptStabilityRunRow
{
    public Guid RunId { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public string? Reason { get; set; }

    public string RunOrigin { get; set; } = string.Empty;

    public string ScriptRevisionHash { get; set; } = string.Empty;

    public string? TestCommit { get; set; }

    public Guid? EnvironmentRevisionId { get; set; }

    public int? AttemptNo { get; set; }

    public DateTimeOffset FinishedAt { get; set; }
}
