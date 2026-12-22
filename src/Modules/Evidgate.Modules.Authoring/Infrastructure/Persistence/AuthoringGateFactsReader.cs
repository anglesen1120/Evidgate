using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Catalog.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The phase-gate counts of one organization: the window's generation and version activity, plus current coverage.</summary>
/// <param name="db">The open tenant scope's data access.</param>
/// <param name="catalog">The catalog contract, for which of the project's linked cases are archived.</param>
internal sealed class AuthoringGateFactsReader(ITenantDb db, ICatalogContracts catalog) : IAuthoringGateFactsReader
{
    /// <inheritdoc />
    public async ValueTask<AuthoringGateFacts> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken)
    {
        var window = new { org_id = orgId, from = windowStart, to = windowEnd };
        var days = await db.QueryAsync<string>(AuthoringGateFactsSql.ActiveDays, window, cancellationToken).ConfigureAwait(false);
        var generation = await db.QuerySingleOrDefaultAsync<GenerationWindowRow>(
            AuthoringGateFactsSql.GenerationWindow, window, cancellationToken).ConfigureAwait(false) ?? new GenerationWindowRow();
        var callRunIds = await db.QueryAsync<Guid>(
            AuthoringGateFactsSql.CallRunIds,
            new { org_id = orgId, from = windowStart - AuthoringGateFactsSql.QueueLead, to = windowEnd },
            cancellationToken).ConfigureAwait(false);
        var liveCases = await db.ScalarAsync<long>(
            AuthoringGateFactsSql.LiveCases, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);
        var manualCaseLinks = await db.ScalarAsync<long>(
            AuthoringGateFactsSql.ManualCaseLinks, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);
        var coveredCases = await CoveredCasesAsync(orgId, cancellationToken).ConfigureAwait(false);

        return new AuthoringGateFacts(
            [.. days.Select(day => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture))],
            callRunIds,
            generation.CacheHitRuns,
            generation.NoCallRuns,
            coveredCases,
            liveCases,
            manualCaseLinks);
    }

    /// <summary>
    /// Counts the live manual cases with a link to a non-archived catalog case: the same rule as the case list's
    /// <c>covered</c> filter, with each project's archived ids resolved through the catalog contract.
    /// </summary>
    private async Task<long> CoveredCasesAsync(Guid orgId, CancellationToken cancellationToken)
    {
        var links = await db.QueryAsync<LiveCaseLinkRow>(
            AuthoringGateFactsSql.LiveCaseLinks, new { org_id = orgId }, cancellationToken).ConfigureAwait(false);

        long covered = 0;
        foreach (var project in links.GroupBy(link => link.ProjectId))
        {
            var linked = project.Select(link => link.TestCaseId).Distinct().ToArray();
            var archived = (await catalog
                    .GetArchivedCaseIdsAsync(orgId, project.Key, linked, cancellationToken)
                    .ConfigureAwait(false))
                .ToHashSet();

            covered += project
                .GroupBy(link => link.CaseId)
                .Count(caseLinks => caseLinks.Any(link => !archived.Contains(link.TestCaseId)));
        }

        return covered;
    }
}

/// <summary>The window's generation counts.</summary>
internal sealed class GenerationWindowRow
{
    /// <summary>Generations served from cache (<c>cache_hit</c> or outcome <c>cache_hit</c>).</summary>
    public long CacheHitRuns { get; set; }

    /// <summary>Terminal, non-cache-hit generations that placed no provider call.</summary>
    public long NoCallRuns { get; set; }
}

/// <summary>One live manual case's link to a catalog case.</summary>
internal sealed class LiveCaseLinkRow
{
    /// <summary>The project both rows belong to.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>The live manual case.</summary>
    public Guid CaseId { get; set; }

    /// <summary>The linked catalog case.</summary>
    public Guid TestCaseId { get; set; }
}

/// <summary>The statements of <see cref="AuthoringGateFactsReader"/>; every statement names the org beside row security.</summary>
internal static class AuthoringGateFactsSql
{
    /// <summary>Distinct UTC days of the window that hold an authoring version or a generation.</summary>
    internal const string ActiveDays = """
        select distinct to_char(d.day, 'YYYY-MM-DD') as day
          from (
            select (v.created_at at time zone 'utc')::date as day
              from public.authoring_version v
             where v.org_id = @org_id
               and v.created_at >= @from
               and v.created_at < @to
            union all
            select (g.created_at at time zone 'utc')::date as day
              from public.authoring_generation g
             where g.org_id = @org_id
               and g.created_at >= @from
               and g.created_at < @to
          ) d
         order by day
        """;

    /// <summary>Cache hits and terminal no-call generations of the window.</summary>
    internal const string GenerationWindow = """
        select count(*) filter (where g.cache_hit or g.outcome_code = 'cache_hit')::bigint as cache_hit_runs,
               count(*) filter (where g.state in ('succeeded', 'failed', 'blocked', 'canceled')
                                  and g.ai_run_id is null
                                  and not g.cache_hit
                                  and g.outcome_code is distinct from 'cache_hit')::bigint as no_call_runs
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.created_at >= @from
           and g.created_at < @to
        """;

    /// <summary>How long before the window a generation can be queued and still send its call inside it.</summary>
    internal static readonly TimeSpan QueueLead = TimeSpan.FromDays(7);

    /// <summary>
    /// Distinct call ids of the non-cache-hit generations that could have a call in the window; the cost reader
    /// places each one by its call's own timestamp.
    /// </summary>
    internal const string CallRunIds = """
        select distinct g.ai_run_id
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.created_at >= @from
           and g.created_at < @to
           and g.ai_run_id is not null
           and not g.cache_hit
           and g.outcome_code is distinct from 'cache_hit'
         order by g.ai_run_id
        """;

    /// <summary>Live manual cases now.</summary>
    internal const string LiveCases = """
        select count(*)::bigint
          from public.manual_test_case m
         where m.org_id = @org_id
           and m.deleted_at is null
        """;

    /// <summary>Manual-case to catalog links now.</summary>
    internal const string ManualCaseLinks = """
        select count(*)::bigint
          from public.manual_case_link l
         where l.org_id = @org_id
        """;

    /// <summary>The links of live manual cases to catalog cases now, for the coverage rule.</summary>
    internal const string LiveCaseLinks = """
        select l.project_id, l.manual_test_case_id as case_id, l.test_case_id
          from public.manual_case_link l
          join public.manual_test_case m
            on m.org_id = l.org_id
           and m.project_id = l.project_id
           and m.id = l.manual_test_case_id
         where l.org_id = @org_id
           and m.deleted_at is null
        """;
}
