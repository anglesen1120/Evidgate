using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The canary world installs process-wide trace and metric listeners while it plants. A collection that never runs
/// beside another test class keeps those listeners from seeing, or breaking, anyone else's spans and meters.
/// </summary>
#pragma warning disable CA1711 // xunit collection definitions are named for the collection
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SecretCanaryCollection
{
    internal const string Name = "SecretCanary";
}
