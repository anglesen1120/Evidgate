namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements of <c>IRunScriptPins</c>. Each runs once for all pins of a run: the pins travel as one JSON parameter,
/// so the statement count does not depend on how many scripts a run names. The pin row and its pending row are born in
/// the same statement; the pending row is what tells the stability check the run still has to be looked at.
/// </summary>
internal static class RunScriptPinsSql
{
    /// <summary>
    /// The first entry (lowest index) that names no approved revision of this project, or one with another hash. The
    /// project is a predicate of the join, so a script of another project or organisation is the same answer as an
    /// unknown id.
    /// </summary>
    internal const string FirstFault = """
        select p.idx as "Index",
               case when r.id is null then 'script_revision_not_approved' else 'script_revision_hash_mismatch' end as "Reason"
          from jsonb_to_recordset(@pins::jsonb) as p(idx int, script_id uuid, content_hash text)
          left join public.script_revision r
            on r.org_id = @org_id and r.project_id = @project_id and r.script_id = p.script_id
         where r.id is null or r.content_hash <> p.content_hash
         order by p.idx
         limit 1
        """;

    /// <summary>One revision of the project by its own id, with its script share-locked against retirement.</summary>
    internal const string LockRevision = """
        select r.script_id, r.content_hash, r.test_case_id, s.state = 'retired' as retired
          from public.script_revision r
          join public.generated_script s
            on s.org_id = r.org_id and s.project_id = r.project_id and s.id = r.script_id
         where r.org_id = @org_id and r.project_id = @project_id and r.id = @revision_id
           for share of s
        """;

    /// <summary>Stores the pins of a new run and a pending row for each.</summary>
    internal const string Pin = """
        with pinned as (
          insert into public.script_run_pin (org_id, project_id, run_id, script_id, content_hash)
          select @org_id, @project_id, @run_id, p.script_id, p.content_hash
            from jsonb_to_recordset(@pins::jsonb) as p(script_id uuid, content_hash text)
           order by p.script_id
          returning org_id, project_id, run_id, script_id
        )
        insert into public.script_run_pending (org_id, project_id, run_id, script_id)
        select org_id, project_id, run_id, script_id from pinned
        """;

    /// <summary>Puts every pin of a run back on the pending list, so a newer evidence revision is looked at again.</summary>
    internal const string Requeue = """
        insert into public.script_run_pending (org_id, project_id, run_id, script_id)
        select p.org_id, p.project_id, p.run_id, p.script_id
          from public.script_run_pin p
         where p.org_id = @org_id and p.project_id = @project_id and p.run_id = @run_id
         order by p.script_id
        on conflict (org_id, run_id, script_id) do update set checked_at = now()
        """;

    /// <summary>The pins of a parent run, copied onto its rerun with a pending row each.</summary>
    internal const string Copy = """
        with copied as (
          insert into public.script_run_pin (org_id, project_id, run_id, script_id, content_hash)
          select p.org_id, p.project_id, @run_id, p.script_id, p.content_hash
            from public.script_run_pin p
           where p.org_id = @org_id and p.project_id = @project_id and p.run_id = @parent_run_id
           order by p.script_id
          returning org_id, project_id, run_id, script_id
        )
        insert into public.script_run_pending (org_id, project_id, run_id, script_id)
        select org_id, project_id, run_id, script_id from copied
        """;
}

/// <summary>One revision as <see cref="RunScriptPinsSql.LockRevision"/> returns it.</summary>
internal sealed class RevisionFactsRow
{
    public Guid ScriptId { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public Guid? TestCaseId { get; set; }

    public bool Retired { get; set; }
}

/// <summary>The first refused pin as <see cref="RunScriptPinsSql.FirstFault"/> returns it.</summary>
internal sealed class PinFaultRow
{
    public int Index { get; set; }

    public string Reason { get; set; } = string.Empty;
}
