using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>The case-link and environment reads both the context query and the registration decide from.</summary>
internal static class ScriptGenerationLookups
{
    /// <summary>The one live catalog case linked to the manual case, or null when there is none or more than one.</summary>
    internal static async Task<Guid?> SingleLiveLinkAsync(
        ITenantDb db,
        ICatalogContracts catalog,
        Guid orgId,
        Guid projectId,
        Guid caseId,
        CancellationToken cancellationToken)
    {
        var linked = await db.QueryAsync<Guid>(
            GeneratedScriptSql.CaseLinks,
            new { org_id = orgId, project_id = projectId, case_id = caseId },
            cancellationToken).ConfigureAwait(false);

        if (linked.Count == 0)
        {
            return null;
        }

        var archived = await catalog.GetArchivedCaseIdsAsync(orgId, projectId, linked, cancellationToken).ConfigureAwait(false);
        var live = linked.Where(id => !archived.Contains(id)).ToArray();

        return live.Length == 1 ? live[0] : null;
    }

    /// <summary>The environment's current revision as a generation session may use it, or why it may not.</summary>
    internal static async Task<(ScriptEnvironmentResolution? Resolution, Error? Refusal)> EnvironmentAsync(
        IScriptEnvironmentReader environments,
        Guid projectId,
        string environmentKey,
        CancellationToken cancellationToken)
    {
        var environment = await environments.FindCurrentAsync(projectId, environmentKey, cancellationToken).ConfigureAwait(false);
        if (environment is null)
        {
            return (null, EnvironmentRefused("environment_missing"));
        }

        var (resolution, refusal) = ScriptEnvironmentPolicy.Resolve(environment.Key, environment.RevisionHash, environment.BaseUrls);

        return resolution is null ? (null, EnvironmentRefused(refusal!)) : (resolution, null);
    }

    /// <summary>The refusal of an environment, under its closed reason.</summary>
    internal static Error EnvironmentRefused(string reason) =>
        AuthoringErrors.Invalid("/environment", reason, "the environment cannot be used to generate a script");
}
