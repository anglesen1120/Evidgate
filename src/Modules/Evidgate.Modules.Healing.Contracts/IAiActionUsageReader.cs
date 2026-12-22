namespace Evidgate.Modules.Healing.Contracts;

/// <summary>One authoring generation action's provider-calling runs and the credit they settled.</summary>
/// <param name="Action">The generation action, as stored.</param>
/// <param name="Calls">Runs of the window that placed a call.</param>
/// <param name="CreditsMicro">The settled credit, or null when any counted run has none.</param>
public sealed record AiActionUsage(string Action, long Calls, long? CreditsMicro);

/// <summary>Credit use by generation action, answered by the module that owns the generation rows.</summary>
public interface IAiActionUsageReader
{
    /// <summary>
    /// One entry per generation action, in a fixed order, for the half-open window; runs on the ambient tenant scope.
    /// </summary>
    ValueTask<IReadOnlyList<AiActionUsage>> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken);
}
