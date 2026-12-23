namespace Evidgate.Modules.Catalog.Infrastructure.Persistence;

/// <summary>The Dapper statements of the imported identities. Row level security supplies the tenant predicate on reads.</summary>
internal static class CaseImportSql
{
    private const string Columns = """
               m.id, m.project_id, m.producer_id, m.suite_key, m.display_name, m.name_hash, m.case_id, m.proposed_case_id,
               m.state, m.first_seen_run_id, m.resolved_at, m.created_at, m.version
        """;

    /// <summary>
    /// One report's batch: inserts the keys the project does not know, in key order, up to the per-report bound and the
    /// room left under the project's pending bound, and answers how many new keys did not fit.
    /// </summary>
    internal const string RecordObserved = """
        with incoming as (
          select r.id, r.suite_key, r.name_hash, r.display_name
            from jsonb_to_recordset(@rows::jsonb) as r(id uuid, suite_key text, name_hash text, display_name text)
        ), fresh as (
          select i.id, i.suite_key, i.name_hash, i.display_name,
                 row_number() over (order by i.suite_key, i.name_hash) as n
            from incoming i
           where not exists (
                   select 1 from public.case_import_identity m
                    where m.org_id = evidgate.current_org_id() and m.project_id = @project_id
                      and m.producer_id = @producer_id and m.suite_key = i.suite_key and m.name_hash = i.name_hash)
        ), room as (
          select least(@per_report, greatest(@pending_bound - count(*), 0)) as remaining
            from (select 1 from public.case_import_identity m
                   where m.org_id = evidgate.current_org_id() and m.project_id = @project_id
                     and m.state in ('unmapped', 'conflicted')
                   limit @pending_bound) pending
        ), inserted as (
          insert into public.case_import_identity
                 (id, org_id, project_id, producer_id, suite_key, name_hash, display_name, first_seen_run_id)
          select f.id, evidgate.current_org_id(), @project_id, @producer_id, f.suite_key, f.name_hash, f.display_name, @run_id
            from fresh f, room r
           where f.n <= r.remaining
           order by f.n
          on conflict (org_id, project_id, producer_id, suite_key, name_hash) do nothing
        )
        select greatest((select count(*) from fresh) - (select remaining from room), 0)::int
        """;

    /// <summary>The keys that may still receive a proposal; a conflicted one is left for a person.</summary>
    internal const string UnmappedKeys = """
        select m.id, m.suite_key, m.display_name, m.proposed_case_id
          from public.case_import_identity m
         where m.project_id = @project_id and m.state = 'unmapped'
         order by m.id
        """;

    internal const string ApplyProposals = """
        update public.case_import_identity m
           set state = p.state, proposed_case_id = p.proposed_case_id
          from jsonb_to_recordset(@rows::jsonb) as p(id uuid, state text, proposed_case_id uuid)
         where m.id = p.id and m.state = 'unmapped'
        """;

    internal const string FirstPage = $"""
        select {Columns}
          from public.case_import_identity m
         where m.org_id = @org_id and m.project_id = @project_id and m.state = @state
         order by m.created_at, m.id
         limit @limit
        """;

    internal const string NextPage = $"""
        select {Columns}
          from public.case_import_identity m
         where m.org_id = @org_id and m.project_id = @project_id and m.state = @state
           and (m.created_at, m.id) > (@cursor_created_at::timestamptz, @cursor_id::uuid)
         order by m.created_at, m.id
         limit @limit
        """;

    internal const string LockById = $"""
        select {Columns}
          from public.case_import_identity m
         where m.id = @id
           for update
        """;

    internal const string LockByKey = $"""
        select {Columns}
          from public.case_import_identity m
         where m.project_id = @project_id and m.producer_id = @producer_id
           and m.suite_key = @suite_key and m.name_hash = @name_hash
           for update
        """;

    internal const string InsertIfMissing = """
        insert into public.case_import_identity (id, org_id, project_id, producer_id, suite_key, name_hash, display_name)
        values (@id, evidgate.current_org_id(), @project_id, @producer_id, @suite_key, @name_hash, @display_name)
        on conflict (org_id, project_id, producer_id, suite_key, name_hash) do nothing
        """;

    /// <summary>A decision: a case to bind, or none (dismissed). The version predicate refuses a row read before another decision.</summary>
    internal const string Decide = """
        update public.case_import_identity
           set state = 'mapped', case_id = @case_id, proposed_case_id = null, resolved_by = @resolved_by, resolved_at = now()
         where id = @id and version = @version
        """;

    internal const string BindableCase = """
        select coalesce(last_seen_commit, first_seen_commit)
          from public.test_case
         where id = @case_id and project_id = @project_id and status <> 'archived'
        """;

    internal const string InsertProvenance = """
        insert into public.case_identity_source (id, org_id, case_id, source, raw_key, commit_sha)
        values (@id, evidgate.current_org_id(), @case_id, 'imported', @raw_key, @commit_sha)
        """;
}
