namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The SQL of the job-document writer and reader. Every statement runs inside the caller's tenant transaction and
/// passes the organization id explicitly; row level security also applies. The writer runs exactly three statements
/// (run read, insert, hash read-back) and the reader exactly one.
/// </summary>
internal static class JobSpecSql
{
    /// <summary>
    /// Statement 1 of the writer: the run joined to its pinned environment revision, under the tenant scope. The
    /// organization filter makes another tenant's run indistinguishable from an unknown id.
    /// </summary>
    internal const string ReadRun = """
        select ru.suite_revision_id, ru.environment_revision_id, array_to_json(er.secret_refs)::text as secret_refs,
               ru.test_commit, ru.components::text as components
          from public.run ru
          join public.environment_revision er
            on er.org_id = ru.org_id and er.id = ru.environment_revision_id
         where ru.org_id = @org_id and ru.id = @run_id
        """;

    /// <summary>
    /// Statement 2 of the writer: the document stored once per organization and hash. A hash already stored inserts
    /// nothing — a same-run replay or another run's document is told apart by statement 3, never by a caught unique
    /// violation.
    /// </summary>
    internal const string Insert = """
        insert into public.job_spec (id, org_id, run_id, job_spec_hash, spec)
        values (@id, @org_id, @run_id, @job_spec_hash, @spec::jsonb)
        on conflict (org_id, job_spec_hash) do nothing
        """;

    /// <summary>Statement 3 of the writer, and the whole of the reader's query: the indexed row of one organization and hash.</summary>
    internal const string SelectHash = """
        select run_id
          from public.job_spec
         where org_id = @org_id and job_spec_hash = @job_spec_hash
        """;

    /// <summary>The reader's one statement: the run and the stored document text of that hash.</summary>
    internal const string SelectStored = """
        select run_id, spec::text as spec
          from public.job_spec
         where org_id = @org_id and job_spec_hash = @job_spec_hash
        """;
}
