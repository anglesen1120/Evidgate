using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements of the testability measurement and the newest-snapshot read.</summary>
internal static class TestabilitySql
{
    /// <summary>Serialises measurements per project; held to commit so a second registration measures after the first.</summary>
    internal const string LockProject = "select pg_advisory_xact_lock(7420, hashtext(@lock_key))";

    /// <summary>
    /// One bounded aggregate: the newest script of each approved case at its current version, grouped by the three
    /// step counts. The lateral limit reads one script per approved case through the case index of generated_script,
    /// so the cost follows the number of cases and not the number of scripts ever registered.
    /// </summary>
    internal const string Aggregate = """
        select newest.bound_count as bound_count,
               newest.unbound_count as unbound_count,
               newest.not_applicable_count as not_applicable_count,
               count(*) as case_count
          from public.manual_test_case c
         cross join lateral (
               select s.bound_count, s.unbound_count, s.not_applicable_count
                 from public.generated_script s
                where s.org_id = c.org_id
                  and s.project_id = c.project_id
                  and s.manual_test_case_id = c.id
                  and s.manual_case_version_no = c.version
                order by s.created_at desc, s.id desc
                limit 1
               ) newest
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.state = 'approved'
           and c.deleted_at is null
         group by newest.bound_count, newest.unbound_count, newest.not_applicable_count
        """;

    /// <summary>Stores one measurement; the id is minted by the caller.</summary>
    internal const string InsertSnapshot = """
        insert into public.project_testability_snapshot
          (id, org_id, project_id, score, formula_version, evidence_counts, unavailable_reason)
        values
          (@id, @org_id, @project_id, @score, @formula_version,
           jsonb_build_object('bound', @bound, 'not_applicable', @not_applicable, 'unbound', @unbound,
                              'cases', @cases, 'cases_without_element_steps', @cases_without_element_steps),
           @unavailable_reason)
        """;

    /// <summary>The newest measurement of one project; the snapshot index answers it in one seek.</summary>
    internal const string NewestSnapshot = """
        select score, formula_version, measured_at, unavailable_reason,
               (evidence_counts->>'bound')::bigint as bound,
               (evidence_counts->>'not_applicable')::bigint as not_applicable,
               (evidence_counts->>'unbound')::bigint as unbound,
               (evidence_counts->>'cases')::bigint as cases,
               (evidence_counts->>'cases_without_element_steps')::bigint as cases_without_element_steps
          from public.project_testability_snapshot
         where org_id = @org_id
           and project_id = @project_id
         order by measured_at desc, id desc
         limit 1
        """;
}

/// <summary>One grouped newest-script count triple with how many approved cases share it.</summary>
internal sealed class TestabilityGroupRow
{
    public int BoundCount { get; set; }

    public int UnboundCount { get; set; }

    public int NotApplicableCount { get; set; }

    public long CaseCount { get; set; }
}

/// <summary>One stored testability measurement as the read selects it.</summary>
internal sealed class TestabilitySnapshotRow
{
    public int? Score { get; set; }

    public int FormulaVersion { get; set; }

    public DateTimeOffset MeasuredAt { get; set; }

    public string? UnavailableReason { get; set; }

    public long Bound { get; set; }

    public long NotApplicable { get; set; }

    public long Unbound { get; set; }

    public long Cases { get; set; }

    public long CasesWithoutElementSteps { get; set; }
}

/// <summary>Measures a project's testability inside the caller's transaction and reads its newest snapshot.</summary>
internal static class TestabilityStore
{
    /// <summary>
    /// Takes the per-project measurement lock, aggregates the newest scripts, computes the score and stores one
    /// snapshot. The lock is held until the transaction commits, so two parallel registrations cannot leave an older
    /// measurement newest.
    /// </summary>
    internal static async Task MeasureAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            TestabilitySql.LockProject,
            new { lock_key = projectId.ToString("D") },
            cancellationToken).ConfigureAwait(false);

        var groups = await db.QueryAsync<TestabilityGroupRow>(
            TestabilitySql.Aggregate,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);

        var measurement = TestabilityFormula.Measure(
            [.. groups.Select(group => new TestabilityGroup(
                group.BoundCount, group.UnboundCount, group.NotApplicableCount, group.CaseCount))]);

        await db.ExecuteAsync(
            TestabilitySql.InsertSnapshot,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = projectId,
                score = measurement.Score,
                formula_version = TestabilityFormula.FormulaVersion,
                bound = measurement.Evidence.Bound,
                not_applicable = measurement.Evidence.NotApplicable,
                unbound = measurement.Evidence.Unbound,
                cases = measurement.Evidence.Cases,
                cases_without_element_steps = measurement.Evidence.CasesWithoutElementSteps,
                unavailable_reason = measurement.UnavailableReason,
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The newest stored measurement of one project, or null when the project was never measured.</summary>
    internal static Task<TestabilitySnapshotRow?> NewestAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<TestabilitySnapshotRow>(
            TestabilitySql.NewestSnapshot,
            new { org_id = orgId, project_id = projectId },
            cancellationToken);
}
