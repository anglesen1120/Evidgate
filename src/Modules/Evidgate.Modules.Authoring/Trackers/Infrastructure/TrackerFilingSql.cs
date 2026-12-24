namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>Issue filing. Every statement binds the organization and the project.</summary>
internal static class TrackerFilingSql
{
    internal const string ManualSource = """
        select m.status, m.note,
               m.seq < (select max(x.seq)
                          from public.manual_result x
                         where x.org_id = m.org_id and x.manual_run_case_id = m.manual_run_case_id) as superseded,
               m.manual_run_id, c.manual_test_case_id, v.content::text as content,
               r.build_label, r.release_id, r.environment_revision_id
          from public.manual_result m
          join public.manual_run_case c
            on c.org_id = m.org_id and c.project_id = m.project_id and c.id = m.manual_run_case_id
          join public.manual_run r
            on r.org_id = m.org_id and r.project_id = m.project_id and r.id = m.manual_run_id
          join public.authoring_version v
            on v.org_id = c.org_id and v.project_id = c.project_id and v.id = c.authoring_version_id
         where m.org_id = @org_id and m.project_id = @project_id and m.id = @result_id
        """;

    internal const string Target = """
        select c.upstream_resource_id, s.selection::text as selection, s.selection_hash
          from public.tracker_connection c
          left join public.tracker_sync s
            on s.org_id = c.org_id and s.project_id = c.project_id and s.connection_id = c.id
         where c.org_id = @org_id and c.project_id = @project_id and c.id = @connection_id
        """;

    // A share lock: a withdrawal or a disconnect waits for the unit that is about to record a dispatch.
    internal const string LockWriteState = """
        select state, create_issue_enabled
          from public.tracker_connection
         where org_id = @org_id and project_id = @project_id and id = @connection_id
         for share
        """;

    private const string Operation = """
        select id, project_id, connection_id, provider, requested_by_membership_id, manual_result_id,
               manual_test_case_id, run_id, execution_key, attempt_no, test_case_id, client_issue_id,
               target_resource_id, target_project_ref, content_hash, evidence_url, state, refusal_reason,
               reserved_at, dispatched_at, provider_issue_id, issue_key, tracker_item_id
          from public.tracker_issue_operation
         where org_id = @org_id and project_id = @project_id
        """;

    internal const string BySource = Operation + """

           and connection_id = @connection_id
           and state <> 'refused'
           and (manual_result_id = @manual_result_id::uuid
                or (run_id = @run_id::uuid and execution_key = @execution_key::text
                    and attempt_no = @attempt_no::integer))
        """;

    internal const string ById = Operation + """

           and id = @id
        """;

    internal const string Lock = ById + """

         for no key update
        """;

    // Either partial unique index may refuse: a source is filed once per connection.
    internal const string Reserve = """
        insert into public.tracker_issue_operation
            (id, org_id, project_id, connection_id, provider, requested_by_membership_id, manual_result_id,
             manual_test_case_id, run_id, execution_key, attempt_no, test_case_id, client_issue_id,
             target_resource_id, target_project_ref, content_hash, evidence_url, reserved_at)
        values
            (@id, @org_id, @project_id, @connection_id, @provider, @requested_by_membership_id, @manual_result_id,
             @manual_test_case_id, @run_id, @execution_key, @attempt_no, @test_case_id, @client_issue_id,
             @target_resource_id, @target_project_ref, @content_hash, @evidence_url, @reserved_at)
        on conflict do nothing
        returning id
        """;

    internal const string MarkDispatched = """
        update public.tracker_issue_operation
           set dispatched_at = @now
         where org_id = @org_id and project_id = @project_id and id = @id
           and state = 'reserved'
           and dispatched_at is null
        """;

    internal const string SetState = """
        update public.tracker_issue_operation
           set state = @to, refusal_reason = @refusal_reason
         where org_id = @org_id and project_id = @project_id and id = @id
           and state = @from
        """;

    internal const string SetCreated = """
        update public.tracker_issue_operation
           set state = 'created',
               provider_issue_id = @provider_issue_id,
               issue_key = @issue_key,
               tracker_item_id = @tracker_item_id
         where org_id = @org_id and project_id = @project_id and id = @id
           and state in ('reserved', 'unknown')
        """;

    internal const string LiveManualCase = """
        select 1
          from public.manual_test_case
         where org_id = @org_id and project_id = @project_id and id = @id and deleted_at is null
        """;
}

internal sealed class TrackerManualSourceRow
{
    public string Status { get; set; } = string.Empty;

    public string? Note { get; set; }

    public bool Superseded { get; set; }

    public Guid ManualRunId { get; set; }

    public Guid ManualTestCaseId { get; set; }

    public string Content { get; set; } = string.Empty;

    public string BuildLabel { get; set; } = string.Empty;

    public Guid? ReleaseId { get; set; }

    public Guid? EnvironmentRevisionId { get; set; }
}

internal sealed class TrackerTargetRow
{
    public string? UpstreamResourceId { get; set; }

    public string? Selection { get; set; }

    public string? SelectionHash { get; set; }
}

internal sealed class TrackerWriteStateRow
{
    public string State { get; set; } = string.Empty;

    public bool CreateIssueEnabled { get; set; }
}

internal sealed class TrackerIssueOperationRow
{
    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public Guid ConnectionId { get; set; }

    public string Provider { get; set; } = string.Empty;

    public Guid RequestedByMembershipId { get; set; }

    public Guid? ManualResultId { get; set; }

    public Guid? ManualTestCaseId { get; set; }

    public Guid? RunId { get; set; }

    public string? ExecutionKey { get; set; }

    public int? AttemptNo { get; set; }

    public Guid? TestCaseId { get; set; }

    public Guid ClientIssueId { get; set; }

    public string TargetResourceId { get; set; } = string.Empty;

    public string? TargetProjectRef { get; set; }

    public string ContentHash { get; set; } = string.Empty;

    public string EvidenceUrl { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public string? RefusalReason { get; set; }

    public DateTime ReservedAt { get; set; }

    public DateTime? DispatchedAt { get; set; }

    public string? ProviderIssueId { get; set; }

    public string? IssueKey { get; set; }

    public Guid? TrackerItemId { get; set; }
}
