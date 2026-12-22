using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// The provider adapter seam is reachable from production code through one component: the Healing gateway owns the
/// consent gate, schema validation, retry, recording and fail-closed behaviour, and an adapter owns transport only.
/// A second production dependency on <see cref="IHealingLlmProvider"/> would be a send path that skips the gateway.
/// </summary>
public sealed class HealingLlmProviderBoundaryTests
{
    private const string Needle = "IHealingLlmProvider";

    private const string GatewayFile =
        "src/Modules/Evidgate.Modules.Healing/Application/HealingLlmGateway.cs";

    /// <summary>
    /// The files of <c>src/</c> that legitimately name the contract: its declaration, the three implementations and
    /// the module's DI registration.
    /// </summary>
    private static readonly string[] AllowedFiles =
    [
        "src/Modules/Evidgate.Modules.Healing.Contracts/IHealingLlmProvider.cs",
        "src/Modules/Evidgate.Modules.Healing/Application/DisabledHealingLlmProvider.cs",
        GatewayFile,
        "src/Modules/Evidgate.Modules.Healing/Application/HttpHealingLlmProvider.cs",
        "src/Modules/Evidgate.Modules.Healing/Application/MockHealingLlmProvider.cs",
        "src/Modules/Evidgate.Modules.Healing/HealingModule.cs",
    ];

    /// <summary>Only the gateway consumes the seam; the others declare, implement or register it.</summary>
    [Fact]
    public void Only_the_gateway_and_its_adapters_name_the_provider_contract() =>
        Scan("src").Order(StringComparer.Ordinal).ShouldBe(AllowedFiles);

    /// <summary>Non-vacuity: the gateway really holds the adapter dependency and invokes it.</summary>
    [Fact]
    public void The_gateway_holds_the_provider_dependency()
    {
        var text = File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, GatewayFile));

        text.ShouldContain("IHealingLlmProvider provider");
    }

    private static List<string> Scan(string root) =>
        SolutionLayout.SourceFiles(root)
            .Where(file => File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, file))
                .Contains(Needle, StringComparison.Ordinal))
            .ToList();
}
