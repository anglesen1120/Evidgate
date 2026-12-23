using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Options;
using Evidgate.Modules.Identity.Tokens;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The report share token without a host: the exact grammar checked before any lookup, the purpose-labelled HMAC
/// that keeps a share hash apart from an API token hash of the same secret, pepper rotation and the redacted
/// <see cref="Evidgate.BuildingBlocks.SharedKernel.Security.IssuedShareToken.ToString"/>.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
public sealed class ShareTokenFormatTests
{
    private const string ValidPrefix = "Ab3dEf6hIj9L";
    private static readonly string ValidSecret = string.Concat(Enumerable.Repeat("Az09-_", 7)) + "A";
    private static readonly string Valid = $"evg_share_{ValidPrefix}_{ValidSecret}";

    [Fact]
    public void Generate_ProducesTheShareShapeWithADistinctPrefixAndSecretEveryTime()
    {
        var first = ShareTokenFormat.Generate();
        var second = ShareTokenFormat.Generate();

        first.Full.ShouldBe($"evg_share_{first.Prefix}_{first.Secret}");
        first.Full.Length.ShouldBe(ShareTokenFormat.ExactLength);
        first.Prefix.Length.ShouldBe(12);
        first.Secret.Length.ShouldBe(43);
        first.Prefix.ShouldNotBe(second.Prefix);
        first.Secret.ShouldNotBe(second.Secret);
    }

    [Fact]
    public void TryParse_AcceptsOnlyTheShareShape()
    {
        var generated = ShareTokenFormat.Generate();

        ShareTokenFormat.TryParse(generated.Full, out var prefix, out var secret).ShouldBeTrue();
        prefix.ShouldBe(generated.Prefix);
        secret.ShouldBe(generated.Secret);

        ShareTokenFormat.TryParse(Valid, out var fixedPrefix, out var fixedSecret).ShouldBeTrue(
            "the control must be accepted, or the refusals below prove nothing about the grammar");
        fixedPrefix.ShouldBe(ValidPrefix);
        fixedSecret.ShouldBe(ValidSecret);

        var apiShaped = $"evg_{ValidPrefix}_{ValidSecret}";
        foreach (var rejected in new[]
                 {
                     null,
                     string.Empty,
                     " " + Valid,
                     Valid + " ",
                     "hunter2",
                     apiShaped,
                     "egt_" + ValidPrefix + "_" + ValidSecret,
                     "EVG_SHARE_" + ValidPrefix + "_" + ValidSecret,
                     "evg_share_" + ValidPrefix[..11] + "_" + ValidSecret,
                     "evg_share_" + ValidPrefix + "a_" + ValidSecret,
                     "evg_share_" + ValidPrefix + "_" + ValidSecret[..42],
                     "evg_share_" + ValidPrefix + "_" + ValidSecret + "A",
                     "evg_share_" + ValidPrefix + "_" + ValidSecret[..20] + "+" + ValidSecret[21..],
                     "evg_share_" + ValidPrefix + "_" + ValidSecret[..42] + "=",
                     "evg_share" + ValidPrefix + "_" + ValidSecret,
                 })
        {
            var shown = rejected ?? "(null)";
            ShareTokenFormat.TryParse(rejected, out var refusedPrefix, out var refusedSecret).ShouldBeFalse(
                $"the parser accepted a value outside the share grammar: {shown}");
            refusedPrefix.ShouldBeEmpty();
            refusedSecret.ShouldBeEmpty();
        }
    }

    [Fact]
    public void ShareHash_DiffersFromAnApiTokenHashOfTheSameSecret_InBothDirections()
    {
        var options = new CiAuthOptions { Pepper = Key(1), PepperVersion = 1 };
        var secrets = new CiSecrets(Options.Create(options));
        var shares = new ShareTokens(secrets);

        var issued = shares.Issue();
        ShareTokenFormat.TryParse(issued.Token, out _, out var secret).ShouldBeTrue();
        var (_, apiStyle) = secrets.HashCurrent(CiSecrets.Bytes(secret));

        // A share hash never equals the bare-secret hash an API token row stores for the same secret.
        issued.Hash.SequenceEqual(apiStyle).ShouldBeFalse();
        shares.Matches(issued.PepperVersion, secret, issued.Hash).ShouldBeTrue();
        shares.Matches(issued.PepperVersion, secret, apiStyle).ShouldBeFalse();

        // A share token is refused by the API token's own hash check for the same reason.
        var apiToken = new Evidgate.Modules.Identity.Domain.ApiToken
        {
            Id = Guid.CreateVersion7(),
            Prefix = issued.Prefix,
            TokenHmac = apiStyle,
            PepperVersion = issued.PepperVersion,
        };
        apiToken.MatchesHash(issued.Hash).ShouldBeFalse();
    }

    [Fact]
    public void Matches_FollowsThePepperRing_AndFailsClosedForAnUnknownVersion()
    {
        var oldSecrets = new CiSecrets(Options.Create(new CiAuthOptions { Pepper = Key(1), PepperVersion = 1 }));
        var oldShares = new ShareTokens(oldSecrets);
        var oldIssued = oldShares.Issue();

        var rotatedSecrets = new CiSecrets(Options.Create(new CiAuthOptions
        {
            Pepper = Key(2),
            PepperVersion = 2,
            PreviousPepper = Key(1),
            PreviousPepperVersion = 1,
        }));
        var rotatedShares = new ShareTokens(rotatedSecrets);

        // The previous ring entry still verifies a token minted before the rotation.
        rotatedShares.Matches(oldIssued.PepperVersion, Secret(oldIssued.Token), oldIssued.Hash).ShouldBeTrue();

        // An unknown version, a wrong secret and a flipped hash bit all fail.
        rotatedShares.Matches(9, Secret(oldIssued.Token), oldIssued.Hash).ShouldBeFalse();
        rotatedShares.Matches(oldIssued.PepperVersion, Secret(rotatedShares.Issue().Token), oldIssued.Hash).ShouldBeFalse();
        var flipped = oldIssued.Hash.ToArray();
        flipped[0] ^= 0x01;
        rotatedShares.Matches(oldIssued.PepperVersion, Secret(oldIssued.Token), flipped).ShouldBeFalse();

        // Without key material nothing can be issued or verified.
        var bare = new ShareTokens(new CiSecrets(Options.Create(new CiAuthOptions())));
        bare.CanIssue.ShouldBeFalse();
    }

    [Fact]
    public void IssuedToken_ToString_RedactsTheTokenText()
    {
        var shares = new ShareTokens(new CiSecrets(Options.Create(new CiAuthOptions { Pepper = Key(1), PepperVersion = 1 })));
        var issued = shares.Issue();

        issued.ToString().ShouldNotContain(issued.Token);
        issued.ToString().ShouldNotContain(Secret(issued.Token));
        issued.ToString().ShouldNotContain(issued.Prefix);
    }

    private static string Secret(string token)
    {
        ShareTokenFormat.TryParse(token, out _, out var secret).ShouldBeTrue();
        return secret;
    }

    private static string Key(byte seed) => Convert.ToBase64String(Enumerable.Repeat(seed, 32).ToArray());
}
