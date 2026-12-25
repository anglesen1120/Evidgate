using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The one read of a project's effective kind policy (the project's optional row resolved against the static
/// per-kind defaults), shared by the producer upload-url and the authoring input routes so a request and a
/// completion resolve the same cap, accepted media types and sensitivity.
/// </summary>
internal static class ArtifactKindPolicyReader
{
    /// <summary>
    /// The project's kind policy row for <paramref name="kind"/>, or null when it has none (one statement).
    /// </summary>
    /// <param name="contexts">The tenant write model factory.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project the route names.</param>
    /// <param name="kind">One of the contract kinds.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<ArtifactKindPolicy?> ReadRowAsync(
        ITenantDbContextFactory<EvidenceDbContext> contexts,
        Guid orgId,
        Guid projectId,
        string kind,
        CancellationToken cancellationToken)
    {
        await using var context = contexts.Create();

        return await context.KindPolicies
            .AsNoTracking()
            .Where(policy => policy.OrgId == orgId && policy.ProjectId == projectId && policy.Kind == kind)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The effective policy of one kind in one project: the project's row resolved against the static defaults by
    /// <see cref="ArtifactKindDefaults.Resolve"/>. Null when neither a row nor a default exists (fail closed).
    /// </summary>
    /// <param name="contexts">The tenant write model factory.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project the route names.</param>
    /// <param name="kind">One of the contract kinds.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<EffectiveKindPolicy?> ReadEffectiveAsync(
        ITenantDbContextFactory<EvidenceDbContext> contexts,
        Guid orgId,
        Guid projectId,
        string kind,
        CancellationToken cancellationToken)
    {
        var row = await ReadRowAsync(contexts, orgId, projectId, kind, cancellationToken).ConfigureAwait(false);

        // An outline with no row of its own follows the trace switch.
        var trace = row is null && kind == ArtifactKind.A11ySnapshot
            ? await ReadRowAsync(contexts, orgId, projectId, ArtifactKind.Trace, cancellationToken).ConfigureAwait(false)
            : null;

        return ArtifactKindDefaults.Resolve(kind, ToPolicyRow(row), ToPolicyRow(trace));
    }

    private static KindPolicyRow? ToPolicyRow(ArtifactKindPolicy? row) =>
        row is null
            ? null
            : new KindPolicyRow(row.MaxBytes, row.MediaTypes, row.CaptureEnabled, row.DefaultSensitivity);
}
