using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The release component-set hash is the one evidence pins: it must depend on every declared fact, ignore input order,
/// and match an independently computed canonical-JSON golden vector.
/// </summary>
public sealed class ReleaseComponentSetTests
{
    private const string Expected =
        "sha256:002bfec7a304180e74384b7bf7e43304ddb230b4d11ae25fd139469a543d0ce9";

    private static readonly Guid Environment =
        Guid.Parse("0192f0a0-0000-7000-8000-000000000001");

    private static ReleaseComponentSetMember Api() =>
        new("api", "build-42", "sha256:" + new string('a', 64), Environment);

    private static ReleaseComponentSetMember Web() =>
        new("web", "nightly", null, null);

    [Fact]
    public void Hash_MatchesIndependentGoldenVector_AndIsOrderIndependent()
    {
        var api = Api();
        var web = Web();

        ReleaseComponentSet.Hash([api, web]).ShouldBe(Expected);
        ReleaseComponentSet.Hash([web, api]).ShouldBe(Expected);
    }

    [Fact]
    public void Hash_ChangesWithEveryMember()
    {
        var api = Api();
        var web = Web();

        ReleaseComponentSet.Hash([api with { ComponentKey = "worker" }, web]).ShouldNotBe(Expected);
        ReleaseComponentSet.Hash([api with { Label = "build-43" }, web]).ShouldNotBe(Expected);
        ReleaseComponentSet.Hash([api with { Digest = "sha256:" + new string('b', 64) }, web]).ShouldNotBe(Expected);
        ReleaseComponentSet.Hash(
            [api with { EnvironmentRevisionId = Guid.Parse("0192f0a0-0000-7000-8000-000000000002") }, web])
            .ShouldNotBe(Expected);
        ReleaseComponentSet.Hash([api, web with { Label = "stable" }]).ShouldNotBe(Expected);
        ReleaseComponentSet.Hash([api, web with { Digest = "sha256:" + new string('c', 64) }]).ShouldNotBe(Expected);
        ReleaseComponentSet.Hash([api, web with { EnvironmentRevisionId = Environment }]).ShouldNotBe(Expected);
    }
}
