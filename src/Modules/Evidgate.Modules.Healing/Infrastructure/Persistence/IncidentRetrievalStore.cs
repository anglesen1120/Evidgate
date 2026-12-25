using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary><see cref="IIncidentRetrievalStore"/> over the tenant transaction: two bounded reads, org and project filtered.</summary>
internal sealed class IncidentRetrievalStore(ITenantDb db, ITenantScopeAccessor scopes) : IIncidentRetrievalStore
{
    // Earlier means created before the subject, and never of its own run: one broken run records many incidents at once
    // and they would crowd every older one out of the candidate limits.
    // One statement reads the captured subject and the newest earlier same-fingerprint incidents of its project; the
    // partial index incident_project_fingerprint_recent serves the lateral read in created_at, id order.
    internal const string SubjectAndFingerprint = """
        with subject as (
            select id, run_id, case_id, fingerprint, fingerprint_version, error_class, locator_strategy,
                   old_locator, old_locator_name, locator_action, engine, created_at, error_text
              from public.incident
             where org_id = @org_id
               and project_id = @project_id
               and id = @incident_id
               and content_hash is not null
        ), rows as (
            select s.id, s.run_id, s.case_id, s.fingerprint, s.fingerprint_version, s.error_class,
                   s.locator_strategy, s.old_locator, s.old_locator_name, s.locator_action, s.engine,
                   s.created_at, s.error_text
              from subject s
            union all
            select c.id, c.run_id, c.case_id, c.fingerprint, c.fingerprint_version, c.error_class,
                   c.locator_strategy, c.old_locator, c.old_locator_name, c.locator_action, c.engine,
                   c.created_at, c.error_text
              from subject s
              cross join lateral (
                select c.id, c.run_id, c.case_id, c.fingerprint, c.fingerprint_version, c.error_class,
                       c.locator_strategy, c.old_locator, c.old_locator_name, c.locator_action, c.engine,
                       c.created_at, c.error_text
                  from public.incident c
                 where c.org_id = @org_id
                   and c.project_id = @project_id
                   and c.fingerprint is not null
                   and c.fingerprint = s.fingerprint
                   and c.fingerprint_version = s.fingerprint_version
                   and c.run_id <> s.run_id
                   and (c.created_at, c.id) < (s.created_at, s.id)
                 order by c.created_at desc, c.id desc
                 limit 50
              ) c
        )
        select r.id as "Id",
               r.run_id as "RunId",
               r.case_id as "CaseId",
               r.fingerprint as "Fingerprint",
               r.fingerprint_version as "FingerprintVersion",
               r.error_class as "ErrorClass",
               r.locator_strategy as "LocatorStrategy",
               r.old_locator as "OldLocator",
               r.old_locator_name as "OldLocatorName",
               r.locator_action as "LocatorAction",
               r.engine as "Engine",
               l.label as "Label",
               l.label_source as "LabelSource",
               r.created_at as "CreatedAt",
               r.error_text as "ErrorText"
          from rows r
          left join public.incident_label l
            on l.org_id = @org_id
           and l.incident_id = r.id
           and l.superseded_by is null
        """;

    // Newest earlier same-error-class incidents of the project, served by incident_project_error_class in that order.
    internal const string ErrorClass = """
        select i.id as "Id",
               i.run_id as "RunId",
               i.case_id as "CaseId",
               i.fingerprint as "Fingerprint",
               i.fingerprint_version as "FingerprintVersion",
               i.error_class as "ErrorClass",
               i.locator_strategy as "LocatorStrategy",
               i.old_locator as "OldLocator",
               i.old_locator_name as "OldLocatorName",
               i.locator_action as "LocatorAction",
               i.engine as "Engine",
               l.label as "Label",
               l.label_source as "LabelSource",
               i.created_at as "CreatedAt",
               i.error_text as "ErrorText"
          from public.incident i
          left join public.incident_label l
            on l.org_id = @org_id
           and l.incident_id = i.id
           and l.superseded_by is null
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.content_hash is not null
           and i.error_class = @error_class
           and i.run_id <> @run_id
           and (i.created_at, i.id) < (@created_at, @incident_id)
         order by i.created_at desc, i.id desc
         limit 200
        """;

    /// <inheritdoc />
    public async Task<IncidentRetrievalSet?> ReadAsync(
        Guid projectId, Guid incidentId, CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var rows = await db.QueryAsync<IncidentFacts>(
            SubjectAndFingerprint,
            new { org_id = orgId, project_id = projectId, incident_id = incidentId },
            cancellationToken);
        var subject = rows.FirstOrDefault(row => row.Id == incidentId);
        if (subject is null)
        {
            return null;
        }

        var sameClass = await db.QueryAsync<IncidentFacts>(
            ErrorClass,
            new
            {
                org_id = orgId,
                project_id = projectId,
                incident_id = incidentId,
                run_id = subject.RunId,
                created_at = subject.CreatedAt,
                error_class = subject.ErrorClass,
            },
            cancellationToken);
        return new IncidentRetrievalSet(subject, [.. rows, .. sameClass]);
    }
}
