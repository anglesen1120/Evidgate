using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary><see cref="IGeneratedScriptEvidenceTargets"/> over the ambient tenant scope.</summary>
internal sealed class GeneratedScriptEvidenceTargets(ITenantDb db) : IGeneratedScriptEvidenceTargets
{
    private const string Sql = """
        select g.project_id as "ProjectId",
               g.state = 'retired' as "Retired",
               array(select s.step_no
                       from public.generated_script_step s
                      where s.org_id = g.org_id and s.script_id = g.id
                      order by s.step_no) as "StepNos"
          from public.generated_script g
         where g.org_id = @org_id
           and g.id = @script_id
        """;

    /// <inheritdoc />
    public async ValueTask<GeneratedScriptEvidenceTarget?> FindAsync(
        Guid orgId,
        Guid scriptId,
        CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<GeneratedScriptEvidenceTarget>(
            Sql,
            new { org_id = orgId, script_id = scriptId },
            cancellationToken).ConfigureAwait(false);
}
