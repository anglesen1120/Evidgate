namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    private MachineWorld? _machines;

    /// <summary>Each org's agent and hosted worker, with the job each holds.</summary>
    public MachineWorld Machines => _machines ?? throw new InvalidOperationException("the red-team fixture has not been initialised");

    /// <summary>The rows the agent, job and token probes need, seeded before the victim snapshot.</summary>
    protected virtual async Task SeedMachinesAsync(CancellationToken cancellationToken) =>
        _machines = await MachineSeeding.SeedAsync(this, cancellationToken).ConfigureAwait(false);
}
