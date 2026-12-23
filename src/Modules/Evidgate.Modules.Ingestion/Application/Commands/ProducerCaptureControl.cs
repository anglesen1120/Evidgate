using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Ingestion.Application.Commands;

/// <summary>
/// Records on the producer slot what its capability declared about honouring the run's capture configuration. A
/// declared false marks the run <c>capture_uncontrolled</c> and is never reverted; a repeated declaration writes no
/// row, so it moves neither the slot's version nor its triggers.
/// </summary>
internal static class ProducerCaptureControl
{
    private const string UpdateSql = """
        update public.producer_slot s
           set capture_control = (@capture_control and coalesce(s.capture_control, true))
         where s.org_id = @org_id
           and s.run_id = @run_id
           and s.producer_id = @producer_id
           and s.capture_control is distinct from (@capture_control and coalesce(s.capture_control, true))
        """;

    internal static Task<int> DeclareAsync(
        ITenantDb db,
        Guid orgId,
        Guid runId,
        string producerId,
        bool captureControl,
        CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            UpdateSql,
            new { org_id = orgId, run_id = runId, producer_id = producerId, capture_control = captureControl },
            cancellationToken);
}
