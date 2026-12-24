namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements of an approved script revision: the script content, the case lock, the insert and re-reads.</summary>
internal static class ScriptRevisionSql
{
    /// <summary>The stored text and content address of one script, with the version the content route sends as ETag.</summary>
    internal const string ScriptContent = """
        select g.id as script_id, g.content_hash, g.content, g.version
          from public.generated_script g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @script_id
        """;

    /// <summary>
    /// One script as the approval judges it: the stored text, its identity, its counts and its version, share-locked
    /// so a concurrent retire (which locks the row <c>FOR NO KEY UPDATE</c>) cannot slip between the decision and
    /// the stored revision.
    /// </summary>
    internal const string ScriptForApproval = """
        select g.id as script_id, g.manual_test_case_id, g.manual_case_version_no, g.test_case_id, g.state,
               g.content, g.content_hash, g.lint_state, g.bound_count, g.unbound_count, g.not_applicable_count,
               g.version
          from public.generated_script g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @script_id
           for share
        """;

    /// <summary>
    /// The manual case a script pins, share-locked so a concurrent edit or retire cannot slip between the approval
    /// decision and the stored revision.
    /// </summary>
    internal const string CaseForShare = """
        select m.id as case_id, m.state, m.version, (m.deleted_at is not null) as deleted
          from public.manual_test_case m
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = @case_id
           for share
        """;

    /// <summary>
    /// Inserts the revision unless the script already has one, so two concurrent approvals collapse to one row and the
    /// loser gets no id back. No conflict target: the script's key and the pin's <c>(script, hash)</c> key both refuse a
    /// second row, and a named target would let the loser raise a unique violation on the other one.
    /// </summary>
    internal const string InsertRevision = """
        insert into public.script_revision
          (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id,
           content, content_hash, lint_state, approved_by)
        values
          (@id, @org_id, @project_id, @script_id, @manual_test_case_id, @manual_case_version_no, @test_case_id,
           @content, @content_hash, @lint_state, @approved_by)
        on conflict do nothing
        returning id, approved_at
        """;

    /// <summary>
    /// The approved text of one script in one statement, so an absent id, another project's or organization's id, a
    /// retired script and a draft without a revision all return no row and cannot be told apart.
    /// </summary>
    internal const string ApprovedRevisionContent = """
        select r.content_hash, r.approved_at, r.content
          from public.generated_script g
          join public.script_revision r
            on r.org_id = g.org_id
           and r.project_id = g.project_id
           and r.script_id = g.id
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @script_id
           and g.state <> 'retired'
        """;

    /// <summary>The revision of a script, if one was approved.</summary>
    internal const string RevisionByScript = """
        select r.id as revision_id, r.script_id, r.content_hash, r.lint_state, r.approved_by, r.approved_at,
               r.manual_test_case_id, r.manual_case_version_no
          from public.script_revision r
         where r.org_id = @org_id
           and r.script_id = @script_id
        """;
}

/// <summary>One <c>generated_script</c> row as the content and approval routes read it.</summary>
internal sealed class ScriptApprovalRow
{
    public Guid ScriptId { get; set; }

    public Guid ManualTestCaseId { get; set; }

    public int ManualCaseVersionNo { get; set; }

    public Guid? TestCaseId { get; set; }

    public string State { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public string LintState { get; set; } = string.Empty;

    public int BoundCount { get; set; }

    public int UnboundCount { get; set; }

    public int NotApplicableCount { get; set; }

    public int Version { get; set; }
}

/// <summary>The approved revision text of one script.</summary>
internal sealed class ApprovedRevisionContentRow
{
    public string ContentHash { get; set; } = string.Empty;

    public DateTimeOffset ApprovedAt { get; set; }

    public string Content { get; set; } = string.Empty;
}

/// <summary>The id and approval time of the revision row an insert stored.</summary>
internal sealed class InsertedRevisionRow
{
    public Guid Id { get; set; }

    public DateTimeOffset ApprovedAt { get; set; }
}

/// <summary>One <c>manual_test_case</c> row as the approval share-locks it.</summary>
internal sealed class ScriptRevisionCaseRow
{
    public Guid CaseId { get; set; }

    public string State { get; set; } = string.Empty;

    public int Version { get; set; }

    public bool Deleted { get; set; }
}

/// <summary>One stored <c>script_revision</c> row.</summary>
internal sealed class ScriptRevisionRow
{
    public Guid RevisionId { get; set; }

    public Guid ScriptId { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public string LintState { get; set; } = string.Empty;

    public Guid ApprovedBy { get; set; }

    public DateTimeOffset ApprovedAt { get; set; }

    public Guid ManualTestCaseId { get; set; }

    public int ManualCaseVersionNo { get; set; }
}
