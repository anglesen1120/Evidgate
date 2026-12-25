using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Evidgate.Modules.Evidence.Application.Viewer;
using Evidgate.Modules.Evidence.Infrastructure.Parsing;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>The viewer token: what it names, how long it works, what a change to it does, and key rotation.</summary>
public sealed class ViewerTokenTests
{
    private const string Kind = "raw_report";

    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Project = Guid.CreateVersion7();
    private static readonly Guid Artifact = Guid.CreateVersion7();

    [Fact]
    public void Verify_AFreshToken_AnswersItsClaims()
    {
        var clock = new StoppedClock();
        var tokens = Tokens(NewKey(), clock: clock);

        var claims = tokens.Verify(tokens.Issue(Org, Project, Artifact, Kind));

        claims.ShouldNotBeNull();
        (claims.OrgId, claims.ProjectId, claims.ArtifactId, claims.Kind).ShouldBe((Org, Project, Artifact, Kind));
        claims.ExpiresAt.ShouldBe(clock.Now + TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData("org_id")]
    [InlineData("project_id")]
    [InlineData("artifact_id")]
    [InlineData("kind")]
    [InlineData("expires_at")]
    [InlineData("v")]
    public void Verify_AChangedClaim_IsRefused(string claim)
    {
        var tokens = Tokens(NewKey());
        var parts = tokens.Issue(Org, Project, Artifact, Kind).Split('.');
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!.AsObject();
        claims[claim] = claim switch
        {
            "expires_at" => claims[claim]!.GetValue<long>() + 3600,
            "v" => 2,
            "kind" => "trace",
            _ => Guid.CreateVersion7().ToString(),
        };

        var forged = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString())) + "." + parts[1];

        tokens.Verify(forged).ShouldBeNull();
    }

    [Fact]
    public void Verify_ACutExtendedOrAlteredToken_IsRefused()
    {
        var tokens = Tokens(NewKey());
        var token = tokens.Issue(Org, Project, Artifact, Kind);
        var dot = token.IndexOf('.', StringComparison.Ordinal);
        var flipped = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');

        string?[] refused =
        [
            null, string.Empty, ".", token[..dot], token[..(dot + 1)], token[dot..], token[..^1], token + "A",
            flipped, token + "=", token.Replace('.', ' '), new string('a', 4096) + "." + token,
        ];

        foreach (var candidate in refused)
        {
            tokens.Verify(candidate).ShouldBeNull($"'{candidate}'");
        }
    }

    [Theory]
    [InlineData("{\"\\ud800\":1}")]
    [InlineData("{\"a\":{\"\\ud800\":1}}")]
    [InlineData("{\"v\":1,\"v\":1}")]
    [InlineData("{\"v\":\"1\"}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Verify_UnsignedClaimsOfAnyShape_AreRefusedWithoutThrowing(string claims) =>
        Tokens(NewKey()).Verify(Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims)) + ".x").ShouldBeNull();

    [Fact]
    public void Verify_PastItsExpiry_IsRefused()
    {
        var clock = new StoppedClock();
        var tokens = Tokens(NewKey(), clock: clock);
        var token = tokens.Issue(Org, Project, Artifact, Kind);

        clock.Now += TimeSpan.FromSeconds(59);
        tokens.Verify(token).ShouldNotBeNull();

        clock.Now += TimeSpan.FromSeconds(1);
        tokens.Verify(token).ShouldBeNull();
    }

    [Fact]
    public void Verify_DuringAndAfterRotation_TheOldKeyWorksThenStops()
    {
        var old = NewKey();
        var next = NewKey();
        var issued = Tokens(old).Issue(Org, Project, Artifact, Kind);

        var rotating = Tokens(next, version: 2, previous: old, previousVersion: 1);
        rotating.Verify(issued).ShouldNotBeNull();
        rotating.Verify(rotating.Issue(Org, Project, Artifact, Kind)).ShouldNotBeNull();
        Tokens(old).Verify(rotating.Issue(Org, Project, Artifact, Kind)).ShouldBeNull();

        Tokens(next, version: 2).Verify(issued).ShouldBeNull();
    }

    [Fact]
    public void Verify_ATokenOfAnotherKey_IsRefused() =>
        Tokens(NewKey()).Verify(Tokens(NewKey()).Issue(Org, Project, Artifact, Kind)).ShouldBeNull();

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static ViewerTokens Tokens(
        string key, int version = 1, string? previous = null, int? previousVersion = null, TimeProvider? clock = null) =>
        new(
            Options.Create(new ViewerOptions
            {
                Key = key,
                KeyVersion = version,
                PreviousKey = previous,
                PreviousKeyVersion = previousVersion,
            }),
            new ParsingService(),
            clock ?? TimeProvider.System);
}

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class StoppedClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
