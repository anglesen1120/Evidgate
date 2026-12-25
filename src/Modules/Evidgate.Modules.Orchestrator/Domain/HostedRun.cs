namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>The words of a hosted run that more than one place has to agree on.</summary>
internal static class HostedRun
{
    /// <summary><c>run.origin</c> of a run Evidgate executes; it counts as evidence like <c>ci</c>.</summary>
    internal const string Origin = "hosted";

    /// <summary><c>job.executor</c> of a job no customer agent may claim.</summary>
    internal const string Executor = "hosted";

    internal const string Queued = "queued";

    internal const string Running = "running";

    internal const string Done = "done";

    internal const string Refused = "refused";

    /// <summary>The request's state, derived so it cannot disagree with the job and the run it is read from.</summary>
    internal static (string State, string? Reason) StateOf(string jobState, string runState) => jobState switch
    {
        "queued" when runState is "complete" or "incomplete" or "canceled" => (Refused, "run_ended"),
        "queued" => (Queued, null),
        "leased" or "running" => (Running, null),
        "finished" => (Done, null),
        "unschedulable" => (Refused, "queue_timeout"),
        "lost" => (Refused, "lease_lost"),
        _ => (Refused, "canceled"),
    };

    /// <summary>The producer slot's owner of a hosted job; the runner of that job reports under this identity.</summary>
    internal static string ProducerOwner(Guid jobId) => $"hosted:{jobId:D}";
}
