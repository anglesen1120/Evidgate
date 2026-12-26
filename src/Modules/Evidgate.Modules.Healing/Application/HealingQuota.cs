namespace Evidgate.Modules.Healing.Application;

/// <summary>Whether an organization may take one more healing candidate.</summary>
internal interface IHealingQuota
{
    /// <summary>
    /// Takes one unit in the caller's tenant transaction, so a rolled back candidate costs nothing; false refuses.
    /// </summary>
    ValueTask<bool> TryConsumeAsync(Guid projectId, CancellationToken cancellationToken);
}

/// <summary>The quota of a deployment that sets no limit on healing.</summary>
internal sealed class UnlimitedHealingQuota : IHealingQuota
{
    /// <inheritdoc />
    public ValueTask<bool> TryConsumeAsync(Guid projectId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);
}
