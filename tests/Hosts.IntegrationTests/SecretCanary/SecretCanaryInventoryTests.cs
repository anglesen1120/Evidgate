using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>Every secret named in infra/secrets-inventory.json is either scanned for or named here with the reason it cannot be.</summary>
[Trait("Category", "Docker")]
[Collection(SecretCanaryCollection.Name)]
public sealed class SecretCanaryInventoryTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Every_inventory_secret_is_covered_by_a_canary_or_named_with_a_reason()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.RepoRoot, "infra", "secrets-inventory.json"), CanaryWorld.Token));
        var names = document.RootElement.GetProperty("secrets").EnumerateArray().Select(secret => secret.GetProperty("name").GetString()!).ToList();

        names.Count.ShouldBeGreaterThan(30);
        var neither = names.Where(name => !world.Environment.Covered.ContainsKey(name) && !CanaryEnvironment.NotReachable.ContainsKey(name)).ToList();
        var both = names.Where(name => world.Environment.Covered.ContainsKey(name) && CanaryEnvironment.NotReachable.ContainsKey(name)).ToList();
        var stale = CanaryEnvironment.NotReachable.Keys.Where(name => !names.Contains(name)).ToList();

        neither.ShouldBeEmpty("covered by neither a canary nor a stated reason");
        both.ShouldBeEmpty("both covered and given a reason");
        stale.ShouldBeEmpty("a reason for a name the inventory no longer has");
        CanaryEnvironment.NotReachable.Values.ShouldAllBe(reason => reason.Length > CanaryEnvironment.WorkerSideNotCovered.Length + 20);
    }
}
