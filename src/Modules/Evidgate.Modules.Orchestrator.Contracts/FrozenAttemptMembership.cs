namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// Which attempts a frozen evidence revision holds, shared by every reader of a revision's attempts so they cannot
/// drift. The statement names the attempt <c>a</c> and the revision <c>er</c>.
/// </summary>
public static class FrozenAttemptMembership
{
    /// <summary>
    /// A revision holds the attempts numbered before its watermark; both numbers are drawn under the run lock. A
    /// revision without a watermark predates the numbering and keeps the time rule it was evaluated with.
    /// </summary>
    public const string Sql =
        "case when er.attempt_watermark is null then a.created_at <= er.created_at "
        + "else coalesce(a.write_seq, 0) <= er.attempt_watermark end";
}
