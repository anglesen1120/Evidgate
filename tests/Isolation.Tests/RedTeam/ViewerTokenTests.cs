using System.Buffers.Text;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The viewer hosts serve whoever holds a token, so a token must open its one file, on its one host, until it
/// expires, and no claims may carry it across organizations.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ViewerTokenTests(RedTeamFixture red) : RedTeamTest(red)
{
    private const string Report = "raw_report";
    private const string Trace = "trace";

    [Fact]
    [Attack(AttackClass.ViewerHosts)]
    public async Task AViewerToken_OpensNoFileButItsOwn()
    {
        foreach (var own in (SeededArtifact[])[Red.AttackerFiles.Report, Red.AttackerFiles.Trace])
        {
            var content = await ContentAddressAsync(own.Id);
            await AssertServesAsync(content, own.Id == Red.AttackerFiles.Trace.Id ? Trace : Report);
            var token = TokenOf(content);
            Guid[] others =
            [
                Red.AttackerFiles.Report.Id, Red.AttackerFiles.Trace.Id, Red.VictimFiles.Report.Id,
                Red.VictimFiles.Trace.Id, Red.VictimMarked.Id, Guid.CreateVersion7(),
            ];
            foreach (var other in others.Where(id => id != own.Id))
            {
                await AssertRefusedAsync(At(RedTeamFixture.ContentHost, other, token));
            }
        }
    }

    [Fact]
    [Attack(AttackClass.ViewerHosts)]
    public async Task AViewerToken_IsRefusedOnEveryOtherHost()
    {
        foreach (var own in (SeededArtifact[])[Red.AttackerFiles.Report, Red.AttackerFiles.Trace])
        {
            var content = await ContentAddressAsync(own.Id);
            await AssertServesAsync(content, own.Id == Red.AttackerFiles.Trace.Id ? Trace : Report);
            var token = TokenOf(content);
            string[] viewers =
            [
                $"{own.Id:N}.{RedTeamFixture.TraceBaseHost}",
                $"{Red.VictimFiles.Trace.Id:N}.{RedTeamFixture.TraceBaseHost}",
                RedTeamFixture.TraceBaseHost,
            ];
            foreach (var host in viewers)
            {
                await AssertRefusedAsync(At(host, own.Id, token));
            }

            // The application host answers with its own error envelope, never with the file.
            using var app = await Red.OpenViewAsync(At(RedTeamFixture.AppHost, own.Id, token));
            app.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var body = await Red.Victim.AssertNoForeignAsync(app, "a viewer token on the application host", own.Id);
            body.ShouldNotContain("the same bytes in both organizations");
        }
    }

    [Fact]
    [Attack(AttackClass.ViewerHosts)]
    public async Task AnExpiredViewerToken_IsRefused()
    {
        var own = Red.AttackerFiles.Report;
        var fresh = Mint(TimeSpan.Zero, own.OrgId, own.ProjectId, own.Id, Report);
        await AssertServesAsync(At(RedTeamFixture.ContentHost, own.Id, fresh), Report);

        var expired = Mint(TimeSpan.FromMinutes(-2), own.OrgId, own.ProjectId, own.Id, Report);

        await AssertRefusedAsync(At(RedTeamFixture.ContentHost, own.Id, expired));
    }

    [Fact]
    [Attack(AttackClass.ViewerHosts)]
    public async Task AViewerTokenWithForeignClaims_ReadsNoRow()
    {
        var own = Red.AttackerFiles.Report;
        var theirs = Red.VictimMarked;
        await AssertServesAsync(
            At(RedTeamFixture.ContentHost, own.Id, Mint(TimeSpan.Zero, own.OrgId, own.ProjectId, own.Id, Report)), Report);

        // Signed by the platform itself, so only the row re-read under the claimed tenant stands in the way.
        (Guid Org, Guid Project, Guid Artifact)[] crossed =
        [
            (own.OrgId, own.ProjectId, theirs.Id),
            (own.OrgId, theirs.ProjectId, theirs.Id),
            (theirs.OrgId, theirs.ProjectId, own.Id),
            (theirs.OrgId, own.ProjectId, own.Id),
        ];
        foreach (var (org, project, artifact) in crossed)
        {
            var token = Mint(TimeSpan.Zero, org, project, artifact, Report);
            await AssertRefusedAsync(At(RedTeamFixture.ContentHost, artifact, token));
        }

        // What an attacker can do without the key: rewrite the claims of an own token and keep its signature.
        var issued = TokenOf(await ContentAddressAsync(own.Id)).Split('.');
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(issued[0]))!.AsObject();
        claims["org_id"] = theirs.OrgId.ToString("D");
        claims["project_id"] = theirs.ProjectId.ToString("D");
        claims["artifact_id"] = theirs.Id.ToString("D");
        var forged = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString())) + "." + issued[1];
        await AssertRefusedAsync(At(RedTeamFixture.ContentHost, theirs.Id, forged));
    }

    private static Uri At(string host, Guid artifact, string token) => new($"https://{host}/{artifact:D}?t={token}");

    private static string TokenOf(Uri content)
    {
        content.Query.ShouldStartWith("?t=");
        return content.Query["?t=".Length..];
    }

    // The stored bytes' address inside the view_url: itself for a report, the viewer's trace parameter for a trace.
    private async Task<Uri> ContentAddressAsync(Guid artifact)
    {
        using var attacker = Red.AttackerClient();
        var issued = await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Get, $"/v1/artifacts/{artifact}/download-url", null, HttpStatusCode.OK);
        var view = new Uri(issued.GetProperty("view_url").GetString().ShouldNotBeNull());

        return view.Query.StartsWith("?trace=", StringComparison.Ordinal)
            ? new Uri(Uri.UnescapeDataString(view.Query["?trace=".Length..]))
            : view;
    }

    private async Task AssertServesAsync(Uri content, string kind)
    {
        using var response = await Red.OpenViewAsync(content);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, content.AbsoluteUri);
        var bytes = await response.Content.ReadAsByteArrayAsync(FilesProbes.Token);
        if (kind == Trace)
        {
            bytes.ShouldBe(RedTeamFixture.TraceBytes);
        }
        else
        {
            Encoding.UTF8.GetString(bytes).ShouldContain("the same bytes in both organizations");
        }
    }

    // A bare 404: no byte of any file, and nothing that tells one refusal from another.
    private async Task AssertRefusedAsync(Uri address)
    {
        using var response = await Red.OpenViewAsync(address);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, address.AbsoluteUri);
        (await response.Content.ReadAsByteArrayAsync(FilesProbes.Token)).ShouldBeEmpty(address.AbsoluteUri);
    }

    // The signer is internal to the Evidence module and takes its key from the host, so it is built from the host's
    // services with a clock moved by the offset.
    private string Mint(TimeSpan offset, Guid org, Guid project, Guid artifact, string kind)
    {
        var type = Assembly.Load("Evidgate.Modules.Evidence")
            .GetType("Evidgate.Modules.Evidence.Application.Viewer.ViewerTokens", throwOnError: true)!;
        var signer = ActivatorUtilities.CreateInstance(Red.Factory.Services, type, new ShiftedClock(offset));
        var issue = type.GetMethod("Issue", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull();

        return (string)issue.Invoke(signer, [org, project, artifact, kind])!;
    }

    private sealed class ShiftedClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + offset;
    }
}
