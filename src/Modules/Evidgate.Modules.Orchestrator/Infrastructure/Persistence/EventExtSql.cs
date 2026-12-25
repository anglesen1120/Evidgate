namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>Where the ext members of a stored event are, for SQL that names the event table <c>e</c>.</summary>
internal static class EventExtSql
{
    // Stored events are immutable and have two shapes: live ingestion stores the ext members as the whole payload,
    // the raw-report writers wrap them in "ext". The live allow list drops a member of that name.
    internal const string Members = "coalesce(e.payload -> 'ext', e.payload)";
}
