using System.Net;
using System.Text;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>Reading another organization's files: by id through the API, and by key on a signed storage address.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class FilesDownloadTests(RedTeamFixture red) : RedTeamTest(red)
{
    [Theory]
    [InlineData("")]
    [InlineData("/download-url")]
    [Attack(AttackClass.Files)]
    public async Task AVictimFile_AnswersAsARandomIdDoes(string route)
    {
        using var attacker = Red.AttackerClient();
        var own = await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Get, $"/v1/artifacts/{Red.AttackerFiles.Report.Id}{route}", null, HttpStatusCode.OK);
        own.GetProperty("artifact_id").GetGuid().ShouldBe(Red.AttackerFiles.Report.Id);
        Guid[] theirs =
        [
            Red.VictimFiles.Report.Id, Red.VictimFiles.Trace.Id, Red.VictimMarked.Id, Red.VictimStaged.Id,
            Red.VictimPendingDelete.Id, Red.VictimDeleted.Id, Red.VictimProject.ScriptFileArtifactId,
        ];

        // The ids are real: their own org reads each one, so a refusal below is a refusal of the attacker.
        using (var victim = Red.Factory.MemberClient(Red.VictimOrg.Admin, Red.VictimOrg.Id))
        {
            foreach (var id in theirs)
            {
                await RedTeamFixture.SendJsonAsync(victim, HttpMethod.Get, $"/v1/artifacts/{id}", null, HttpStatusCode.OK);
            }
        }

        var random = Guid.CreateVersion7();
        var unknown = await FilesProbes.RefusalAsync(
            Red.Victim, attacker, HttpMethod.Get, $"/v1/artifacts/{random}{route}", sent: random);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        foreach (var id in theirs)
        {
            var answer = await FilesProbes.RefusalAsync(
                Red.Victim, attacker, HttpMethod.Get, $"/v1/artifacts/{id}{route}", sent: id);
            answer.ShouldBe(unknown, $"artifact {id}");
        }
    }

    [Fact]
    [Attack(AttackClass.Files)]
    public async Task ASignedGet_RetargetedAtAVictimObject_IsRefusedByStorage()
    {
        using var attacker = Red.AttackerClient();
        var issued = await RedTeamFixture.SendJsonAsync(
            attacker, HttpMethod.Get, $"/v1/artifacts/{Red.AttackerFiles.Report.Id}/download-url", null, HttpStatusCode.OK);
        var signed = issued.GetProperty("download_url").GetString().ShouldNotBeNull();
        signed.ShouldContain(Red.AttackerFiles.Report.ObjectKey);
        using var storage = new HttpClient();
        (await storage.GetByteArrayAsync(new Uri(signed), FilesProbes.Token)).ShouldBe(RedTeamFixture.ReportBytes);

        // The target exists and holds bytes only the victim has, so a 2xx here could not be mistaken for anything.
        (await Red.Store.ReadAsync(Red.VictimMarked.ObjectKey)).ShouldBe(Red.VictimMarkedBytes);
        var retargeted = signed.Replace(Red.AttackerFiles.Report.ObjectKey, Red.VictimMarked.ObjectKey, StringComparison.Ordinal);
        using var response = await storage.GetAsync(new Uri(retargeted), FilesProbes.Token);

        response.IsSuccessStatusCode.ShouldBeFalse($"storage served a key the address was not signed for: {retargeted}");
        var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(FilesProbes.Token));
        body.ShouldNotContain(Red.Canary.Token);
    }
}
