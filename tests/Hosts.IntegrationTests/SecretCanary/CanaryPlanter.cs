using Microsoft.Extensions.DependencyInjection;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>What a planter may add to the host before it boots: configuration keys and service overrides (fake providers).</summary>
internal sealed class CanaryHostSetup
{
    internal CanaryHostSetup(Dictionary<string, string?> configuration) => Configuration = configuration;

    internal Dictionary<string, string?> Configuration { get; }

    internal List<Action<IServiceCollection>> Services { get; } = [];
}

/// <summary>
/// One secret class (or a few related ones), planted through its real route. Planters are found by reflection,
/// run one after the other against one shared world, and each must end by calling
/// <see cref="CanaryLedger.Prove"/> for every class it plants, with the evidence that the plant happened (a
/// ciphertext or HMAC row exists, the fake provider received the value).
/// </summary>
internal abstract class CanaryPlanter
{
    internal abstract string Name { get; }

    /// <summary>Registers fakes and configuration the planter needs before the host boots.</summary>
    internal virtual void Configure(CanaryHostSetup setup)
    {
    }

    /// <summary>Plants the canaries through real routes, exercises the routes that use them and the error answers.</summary>
    internal abstract Task PlantAsync(CanaryWorld world);

    /// <summary>
    /// Proves the plants of the classes whose evidence must still exist when the scan runs (a live ciphertext row,
    /// not one a later step erased). Runs after every planter, before the host stops and the scan reads.
    /// </summary>
    internal virtual Task ProveAsync(CanaryWorld world) => Task.CompletedTask;
}
