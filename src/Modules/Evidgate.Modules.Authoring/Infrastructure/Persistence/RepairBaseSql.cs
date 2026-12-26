namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements of <c>IAuthoringRepairBaseReader</c>; every one is bounded by project and organisation.</summary>
internal static class RepairBaseSql
{
    /// <summary>
    /// The approved revisions the run pins for one catalogue case. Two rows are enough to know the base is ambiguous.
    /// </summary>
    internal const string PinnedRevisions = """
        select r.id as revision_id, r.script_id, r.content_hash
          from public.script_run_pin p
          join public.script_revision r
            on r.org_id = p.org_id
           and r.project_id = p.project_id
           and r.script_id = p.script_id
           and r.content_hash = p.content_hash
         where p.org_id = @org_id
           and p.project_id = @project_id
           and p.run_id = @run_id
           and r.test_case_id = @case_id
         limit 2
        """;

    /// <summary>The bound locators of one script; a script has at most 200 steps.</summary>
    internal const string Locators = """
        select s.step_no, s.locator_strategy as strategy, s.locator_value as value, s.locator_name as name
          from public.generated_script_step s
         where s.org_id = @org_id
           and s.project_id = @project_id
           and s.script_id = @script_id
           and s.locator_strategy is not null
         order by s.step_no
        """;

    /// <summary>
    /// The test ids of the revisions of the same manual case and case version approved before the base. Only the 50
    /// newest of them are read, so a case that was regenerated many times stays one bounded read.
    /// </summary>
    internal const string EarlierTestIds = """
        with earlier as (
          select r.org_id, r.project_id, r.script_id
            from public.script_revision b
            join public.script_revision r
              on r.org_id = b.org_id
             and r.project_id = b.project_id
             and r.manual_test_case_id = b.manual_test_case_id
             and r.manual_case_version_no = b.manual_case_version_no
             and r.approved_at < b.approved_at
           where b.org_id = @org_id
             and b.project_id = @project_id
             and b.id = @revision_id
           order by r.approved_at desc
           limit 50
        )
        select distinct s.step_no, s.locator_value as value
          from earlier e
          join public.generated_script_step s
            on s.org_id = e.org_id
           and s.project_id = e.project_id
           and s.script_id = e.script_id
         where s.locator_strategy = 'testid'
         order by s.step_no, value
        """;
}

/// <summary>One revision as <see cref="RepairBaseSql.PinnedRevisions"/> returns it.</summary>
internal sealed class PinnedRevisionRow
{
    public Guid RevisionId { get; set; }

    public Guid ScriptId { get; set; }

    public string ContentHash { get; set; } = string.Empty;
}

/// <summary>One bound step as <see cref="RepairBaseSql.Locators"/> returns it.</summary>
internal sealed class StepLocatorRow
{
    public int StepNo { get; set; }

    public string Strategy { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public string? Name { get; set; }
}

/// <summary>One earlier test id as <see cref="RepairBaseSql.EarlierTestIds"/> returns it.</summary>
internal sealed class EarlierTestIdRow
{
    public int StepNo { get; set; }

    public string Value { get; set; } = string.Empty;
}
