using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// The provider adapter seam is reachable from production code through one component: the Healing gateway owns the
/// consent gate, schema validation, retry, recording and fail-closed behaviour, and an adapter owns transport only.
/// A second production dependency on <see cref="IHealingLlmProvider"/> or <see cref="IHealingAdmittedProvider"/> would
/// be a send path that skips the gateway.
/// </summary>
public sealed class HealingLlmProviderBoundaryTests
{
    private const string Needle = "IHealingLlmProvider";

    private const string AdmittedNeedle = "IHealingAdmittedProvider";

    private const string HttpAdapterNeedle = "AnthropicMessagesProvider";

    private const string KeyCheckFile =
        "src/Modules/Evidgate.Modules.Healing/Application/AiProviderKeyCheck.cs";

    private const string GatewayFile =
        "src/Modules/Evidgate.Modules.Healing/Application/HealingLlmGateway.cs";

    private const string HttpAdapterFile =
        "src/Modules/Evidgate.Modules.Healing/Application/AnthropicMessagesProvider.cs";

    private const string ModuleFile = "src/Modules/Evidgate.Modules.Healing/HealingModule.cs";

    /// <summary>
    /// The files of <c>src/</c> that legitimately name the contract: its declaration, the three implementations and
    /// the module's DI registration.
    /// </summary>
    private static readonly string[] AllowedFiles =
    [
        "src/Modules/Evidgate.Modules.Healing.Contracts/IHealingLlmProvider.cs",
        HttpAdapterFile,
        "src/Modules/Evidgate.Modules.Healing/Application/DisabledHealingLlmProvider.cs",
        "src/Modules/Evidgate.Modules.Healing/Application/HealingLlmGateway.Attempt.cs",
        GatewayFile,
        "src/Modules/Evidgate.Modules.Healing/Application/MockHealingLlmProvider.cs",
        ModuleFile,
    ];

    /// <summary>Only the gateway consumes the seam; the others declare, implement or register it.</summary>
    [Fact]
    public void Only_the_gateway_and_its_adapters_name_the_provider_contract() =>
        Scan("src", Needle).Union(Scan("src", AdmittedNeedle)).Order(StringComparer.Ordinal).ShouldBe(AllowedFiles);

    /// <summary>Resolving the concrete adapter would be the same bypass under another name.</summary>
    [Fact]
    public void Only_the_key_check_and_the_registration_name_the_http_adapter() =>
        Scan("src", HttpAdapterNeedle).Order(StringComparer.Ordinal).ShouldBe(
            [KeyCheckFile, HttpAdapterFile, ModuleFile]);

    /// <summary>
    /// The one send that does not go through the gateway: checking a candidate provider key, which has no tenant and no
    /// tenant data. It builds its own adapter, so no other file may.
    /// </summary>
    [Fact]
    public void Only_the_key_check_builds_its_own_adapter() =>
        Scan("src", "new AnthropicMessagesProvider(")
            .Union(Scan("src", "CreateInstance<AnthropicMessagesProvider>"))
            .ShouldBe([KeyCheckFile]);

    /// <summary>What that send carries is fixed in the file: no caller text reaches its prompt.</summary>
    [Fact]
    public void The_key_check_sends_a_fixed_prompt()
    {
        var text = File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, KeyCheckFile));

        text.ShouldContain("private const string Prompt = \"ping\";");
        text.ShouldContain("new HealingLlmRequest(Guid.Empty, Purpose, null, null, model, Purpose, Prompt, null)");
    }

    /// <summary>Non-vacuity: the gateway really holds the adapter dependency and invokes it.</summary>
    [Fact]
    public void The_gateway_holds_the_provider_dependency()
    {
        var text = File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, GatewayFile));

        text.ShouldContain("IHealingLlmProvider provider");
    }

    private static List<string> Scan(string root, string needle) =>
        SolutionLayout.SourceFiles(root)
            .Where(file => File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, file))
                .Contains(needle, StringComparison.Ordinal))
            .ToList();
}
