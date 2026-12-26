namespace Evidgate.Modules.Healing.Contracts;

/// <summary>The time a model call may take, shared by the gateway that runs it and the workers that wait for it.</summary>
public static class HealingLlmTimes
{
    /// <summary>One deadline for a whole call: every attempt and any rate-limit wait fall inside it.</summary>
    public static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(240);
}
