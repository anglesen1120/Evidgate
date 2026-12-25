using System.Text.Json;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The exchange is meant for agents written for Node: the server's verifier accepts an assertion that Node's
/// <c>crypto</c> signed, from a committed vector the agent package's tests read too.
/// </summary>
public sealed class AgentAssertionNodeVectorTests
{
    private static readonly string VectorPath = Path.Combine(
        RepositoryPaths.RepoRoot, "tests", "Identity.IntegrationTests", "Agents", "agent-assertion.node.json");

    [Fact]
    public async Task NodeSignedAssertion_WithItsPublicKey_IsVerified()
    {
        using var vector = JsonDocument.Parse(await File.ReadAllTextAsync(VectorPath, TestContext.Current.CancellationToken));
        var root = vector.RootElement;
        var identityId = root.GetProperty("identity_id").GetGuid();
        var assertion = root.GetProperty("assertion").GetString()!;
        var now = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("issued_at").GetInt64() + 1);

        AgentAssertion.Claimant(assertion).ShouldBe(identityId);
        var verified = await AgentAssertion.VerifyAsync(
            assertion, identityId, root.GetProperty("public_key").GetBytesFromBase64(), now);

        verified.ShouldNotBeNull();
    }

    [Fact]
    public async Task NodeSignedAssertion_WithOneSignatureByteChanged_IsRefused()
    {
        using var vector = JsonDocument.Parse(await File.ReadAllTextAsync(VectorPath, TestContext.Current.CancellationToken));
        var root = vector.RootElement;
        var assertion = root.GetProperty("assertion").GetString()!;
        var cut = assertion.LastIndexOf('.') + 1;
        var tampered = assertion[..cut] + (assertion[cut] == 'A' ? 'B' : 'A') + assertion[(cut + 1)..];
        var now = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("issued_at").GetInt64() + 1);

        var verified = await AgentAssertion.VerifyAsync(
            tampered,
            root.GetProperty("identity_id").GetGuid(),
            root.GetProperty("public_key").GetBytesFromBase64(),
            now);

        verified.ShouldBeNull();
    }
}
