// ArtifactKeyMinter.TryParse accepts exactly the two server-minted key forms under the organisation in scope and
// answers the artifact id; every other shape, and any key naming another organisation, is refused. Pure unit tests.
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class EvidenceSweeperKeyParseTests
{
    private const string ExecutionKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static readonly Guid Org = Guid.Parse("0192f3a4-0000-7000-8000-000000000001");
    private static readonly Guid Project = Guid.Parse("0192f3a4-0000-7000-8000-000000000002");
    private static readonly Guid Run = Guid.Parse("0192f3a4-0000-7000-8000-000000000003");
    private static readonly Guid Artifact = Guid.Parse("0192f3a4-0000-7000-8000-000000000004");

    [Fact]
    public void TryParse_MintedFinalKey_ReturnsItsArtifactId()
    {
        var key = ArtifactKeyMinter.Mint(Org, Project, Run, ExecutionKey, 1, Artifact);

        ArtifactKeyMinter.TryParse(key, Org, out var id).ShouldBeTrue();

        id.ShouldBe(Artifact);
    }

    [Fact]
    public void TryParse_StagingKey_ReturnsItsArtifactId()
    {
        var key = ArtifactKeyMinter.StagingKey(Org, Artifact);

        ArtifactKeyMinter.TryParse(key, Org, out var id).ShouldBeTrue();

        id.ShouldBe(Artifact);
    }

    [Fact]
    public void TryParse_KeyOfAnotherOrganisation_IsRefused()
    {
        var other = Guid.Parse("0192f3a4-0000-7000-8000-000000000009");
        var final = ArtifactKeyMinter.Mint(other, Project, Run, ExecutionKey, 1, Artifact);
        var staging = ArtifactKeyMinter.StagingKey(other, Artifact);

        ArtifactKeyMinter.TryParse(final, Org, out var fromFinal).ShouldBeFalse();
        ArtifactKeyMinter.TryParse(staging, Org, out var fromStaging).ShouldBeFalse();
        fromFinal.ShouldBe(Guid.Empty);
        fromStaging.ShouldBe(Guid.Empty);
    }

    [Fact]
    public void TryParse_UppercaseOrganisationForm_IsRefused()
    {
        var key = ArtifactKeyMinter.StagingKey(Org, Artifact).ToUpperInvariant();

        ArtifactKeyMinter.TryParse(key, Org, out var id).ShouldBeFalse();
        id.ShouldBe(Guid.Empty);
    }

    [Theory]
    [InlineData("")]
    [InlineData("org/")]
    [InlineData("notes.txt")]
    [InlineData("pending/0192f3a4-0000-7000-8000-000000000001/")]
    [InlineData("pending/0192f3a4-0000-7000-8000-000000000001/not-a-uuid")]
    [InlineData("pending/0192f3a4-0000-7000-8000-000000000001/0192f3a4-0000-7000-8000-000000000004/extra")]
    [InlineData("org/0192f3a4-0000-7000-8000-000000000001/notes.txt")]
    [InlineData("org/0192f3a4-0000-7000-8000-000000000001/project/not-a-uuid/run/0192f3a4-0000-7000-8000-000000000003/attempt/0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef/1/0192f3a4-0000-7000-8000-000000000004")]
    [InlineData(" org/0192f3a4-0000-7000-8000-000000000001/0192f3a4-0000-7000-8000-000000000004")]
    [InlineData("pending/0192f3a4-0000-7000-8000-000000000001/0192f3a4-0000-7000-8000-000000000004/")]
    [InlineData("pending/0192f3a4-0000-7000-8000-000000000001/../../etc/passwd")]
    public void TryParse_OtherShapes_AreRefused(string key)
    {
        ArtifactKeyMinter.TryParse(key, Org, out var id).ShouldBeFalse();
        id.ShouldBe(Guid.Empty);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("-1")]
    [InlineData("x")]
    public void TryParse_FinalKeyWithInvalidAttemptNumber_IsRefused(string attemptNo)
    {
        var key = ArtifactKeyMinter.Mint(Org, Project, Run, ExecutionKey, 2, Artifact)
            .Replace("/2/", "/" + attemptNo + "/", StringComparison.Ordinal);

        ArtifactKeyMinter.TryParse(key, Org, out var id).ShouldBeFalse();
        id.ShouldBe(Guid.Empty);
    }

    [Fact]
    public void TryParse_MintedFinalKeyWithEmptyOrganisation_IsRefused()
    {
        var key = ArtifactKeyMinter.Mint(Org, Project, Run, ExecutionKey, 1, Artifact);

        ArtifactKeyMinter.TryParse(key, Guid.Empty, out var id).ShouldBeFalse();
        id.ShouldBe(Guid.Empty);
    }
}
