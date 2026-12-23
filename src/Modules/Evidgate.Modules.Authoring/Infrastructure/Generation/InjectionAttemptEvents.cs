using System.Data.Common;
using System.Diagnostics;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// The <c>injection_attempt</c> security events of a generation, written in the generation's own transaction. They are
/// a signal: a row that cannot be stored leaves the transaction usable and the generation as it was.
/// </summary>
internal static class InjectionAttemptEvents
{
    private const string Savepoint = "savepoint injection_attempt_event";

    private const string Release = "release savepoint injection_attempt_event";

    private const string Rollback = "rollback to savepoint injection_attempt_event";

    private const string Insert =
        """
        insert into public.security_event (id, org_id, project_id, type, severity, actor, details, request_id)
        values (@id, @org_id, @project_id, 'injection_attempt', 'info',
                jsonb_build_object('kind', 'system', 'id', 'system'),
                jsonb_build_object('surface', @surface::text, 'payload_hash', @payload_hash::text,
                                   'pattern_id', @pattern_id::text, 'generation_id', @generation_id::text),
                @request_id)
        """;

    /// <summary>Writes one event per signal.</summary>
    /// <returns>How many could not be stored; the caller counts them once its transaction commits.</returns>
    internal static async Task<int> RecordAsync(
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        Guid generationId,
        IReadOnlyList<InjectionSignal> signals,
        CancellationToken cancellationToken)
    {
        var lost = 0;
        foreach (var signal in signals)
        {
            _ = await db.ExecuteAsync(Savepoint, null, cancellationToken).ConfigureAwait(false);
            try
            {
                _ = await db.ExecuteAsync(
                    Insert,
                    new
                    {
                        id = Guid.CreateVersion7(),
                        org_id = orgId,
                        project_id = projectId,
                        surface = signal.Surface,
                        payload_hash = signal.PayloadHash,
                        pattern_id = signal.PatternId,
                        generation_id = generationId,
                        request_id = Activity.Current?.GetBaggageItem(AuditTrail.RequestIdBaggage),
                    },
                    cancellationToken).ConfigureAwait(false);
                _ = await db.ExecuteAsync(Release, null, cancellationToken).ConfigureAwait(false);
            }
            catch (DbException)
            {
                _ = await db.ExecuteAsync(Rollback, null, cancellationToken).ConfigureAwait(false);
                lost++;
            }
        }

        return lost;
    }
}
