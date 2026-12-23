using Xunit;

namespace Evidgate.Testing;

/// <summary>
/// The collection of the reset-based suites: <c>tests/Isolation.Tests</c> resets between
/// tests, and <c>DisableParallelization</c> keeps its classes from resetting over one
/// another — the tenant-per-test suites run in parallel without it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HarnessSuite
{
    public const string Name = "postgres-harness";
}
