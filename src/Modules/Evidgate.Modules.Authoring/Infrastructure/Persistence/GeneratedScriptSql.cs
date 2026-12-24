namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements of the generated script routes: case context, register, list and detail.</summary>
internal static class GeneratedScriptSql
{
    /// <summary>The case row a context or register request names, approved or not; the handler judges its state.</summary>
    internal const string CaseById = """
        select m.id as case_id, m.code, m.title, m.state, m.version, m.steps::text as steps,
               (m.deleted_at is not null) as deleted
          from public.manual_test_case m
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = @case_id
        """;

    /// <summary>The catalog case links of one manual case, live or archived.</summary>
    internal const string CaseLinks = """
        select l.test_case_id
          from public.manual_case_link l
         where l.org_id = @org_id
           and l.project_id = @project_id
           and l.manual_test_case_id = @case_id
        """;

    /// <summary>
    /// Inserts the script row unless the derived id already exists; the primary key is the arbiter, so two concurrent
    /// registrations of the same content collapse to one row and the loser gets no id back.
    /// </summary>
    internal const string InsertScript = """
        insert into public.generated_script
          (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
           environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
           not_applicable_count, created_by)
        values
          (@id, @org_id, @project_id, @manual_test_case_id, @manual_case_version_no, @test_case_id, @environment_name,
           @environment_url_hash, 'draft', @content, @content_hash, @lint_state, @bound_count, @unbound_count,
           @not_applicable_count, @created_by)
        on conflict do nothing
        returning id
        """;

    /// <summary>Inserts every step row of one script in one statement; the JSON rows carry the server-written ids.</summary>
    internal const string InsertSteps = """
        insert into public.generated_script_step
          (id, org_id, project_id, script_id, step_no, binding_state, binding_source, reason,
           locator_strategy, locator_value, locator_name, pre_action_check)
        select s.id, @org_id, @project_id, @script_id, s.step_no, s.binding_state, s.binding_source, s.reason,
               s.locator_strategy, s.locator_value, s.locator_name, s.pre_action_check
          from jsonb_to_recordset(@steps::jsonb) as s(
            id uuid, step_no integer, binding_state text, binding_source text, reason text,
            locator_strategy text, locator_value text, locator_name text, pre_action_check jsonb)
        """;

    /// <summary>The active membership named by a token's creator; no row means the creator is no longer an active member.</summary>
    internal const string MembershipActive = """
        select m.id
          from public.membership m
         where m.org_id = @org_id
           and m.id = @membership_id
           and m.status = 'active'
        """;

    /// <summary>One stored script row, by id in the project, with the case it names and its revision, if any.</summary>
    internal const string ScriptRow = """
        select g.id as script_id, g.manual_test_case_id, m.code, g.manual_case_version_no, g.test_case_id,
               g.environment_name, g.state, g.content_hash, g.lint_state, g.bound_count, g.unbound_count,
               g.not_applicable_count, g.version, g.created_at, g.activated_at, g.retired_at, g.retire_reason,
               r.id as revision_id, r.content_hash as revision_content_hash, r.approved_at as revision_approved_at,
               r.lint_state as revision_lint_state
          from public.generated_script g
          join public.manual_test_case m
            on m.org_id = g.org_id
           and m.project_id = g.project_id
           and m.id = g.manual_test_case_id
          left join public.script_revision r
            on r.org_id = g.org_id
           and r.script_id = g.id
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @script_id
        """;

    /// <summary>
    /// One keyset page of the project's scripts, newest first, with optional state, case and revision-state filters.
    /// The revision join is one-to-one (<c>script_revision_script_key</c>), so a page never repeats a script.
    /// </summary>
    internal const string ScriptPage = """
        select g.id as script_id, g.manual_test_case_id, m.code, g.manual_case_version_no, g.environment_name,
               g.state, g.bound_count, g.unbound_count, g.not_applicable_count, g.lint_state, g.created_at,
               (r.id is not null) as has_revision
          from public.generated_script g
          join public.manual_test_case m
            on m.org_id = g.org_id
           and m.project_id = g.project_id
           and m.id = g.manual_test_case_id
          left join public.script_revision r
            on r.org_id = g.org_id
           and r.script_id = g.id
         where g.org_id = @org_id
           and g.project_id = @project_id
           and (@state::text is null or g.state = @state)
           and (@case_id::uuid is null or g.manual_test_case_id = @case_id)
           and (@revision_state::text is null
                or (@revision_state = 'approved' and r.id is not null)
                or (@revision_state = 'none' and r.id is null))
           and (@cursor_at::timestamptz is null
                or (g.created_at, g.id) < (@cursor_at::timestamptz, @cursor_id::uuid))
         order by g.created_at desc, g.id desc
         limit @take
        """;

    /// <summary>The step bindings of one script, in step order.</summary>
    internal const string ScriptSteps = """
        select step_no, binding_state, binding_source, reason, locator_strategy, locator_value, locator_name,
               (pre_action_check is not null) as has_check
          from public.generated_script_step
         where org_id = @org_id
           and project_id = @project_id
           and script_id = @script_id
         order by step_no
        """;
}

/// <summary>One <c>manual_test_case</c> row as the context and register reads select it.</summary>
internal sealed class GeneratedScriptCaseRow
{
    public Guid CaseId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public int Version { get; set; }

    public string Steps { get; set; } = "{}";

    public bool Deleted { get; set; }
}

/// <summary>One stored <c>generated_script</c> row with its case's code.</summary>
internal sealed class GeneratedScriptRow
{
    public Guid ScriptId { get; set; }

    public Guid ManualTestCaseId { get; set; }

    public string Code { get; set; } = string.Empty;

    public int ManualCaseVersionNo { get; set; }

    public Guid? TestCaseId { get; set; }

    public string EnvironmentName { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public string ContentHash { get; set; } = string.Empty;

    public string LintState { get; set; } = string.Empty;

    public int BoundCount { get; set; }

    public int UnboundCount { get; set; }

    public int NotApplicableCount { get; set; }

    public int Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ActivatedAt { get; set; }

    public DateTimeOffset? RetiredAt { get; set; }

    public string? RetireReason { get; set; }

    public Guid? RevisionId { get; set; }

    public string? RevisionContentHash { get; set; }

    public DateTimeOffset? RevisionApprovedAt { get; set; }

    public string? RevisionLintState { get; set; }

    public bool HasRevision { get; set; }
}

/// <summary>One stored <c>generated_script_step</c> row as the detail read selects it.</summary>
internal sealed class GeneratedScriptStepRow
{
    public int StepNo { get; set; }

    public string BindingState { get; set; } = string.Empty;

    public string BindingSource { get; set; } = string.Empty;

    public string? Reason { get; set; }

    public string? LocatorStrategy { get; set; }

    public string? LocatorValue { get; set; }

    public string? LocatorName { get; set; }

    public bool HasCheck { get; set; }
}
