using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Fx = Tenancy.IntegrationTests.AuthoringExtractionFixtures;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Two parallel completes of one upload both answer 200 with the same outcome, leave one artifact row and write one
/// completion audit row; a replay adds none.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadRaceTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task TwoParallelCompletes_LeaveOneRowOneAuditRow_AndReplaysAddNone()
    {
        await using var world = await AuthoringInputUploadWorld.StartAsync(fixture, store);
        var body = Fx.Docx("The checkout total is shown in the header.");
        var minted = await world.MintAsync(
            AuthoringInputUploadWorld.Document, AuthoringInputUploadWorld.DocxType, body);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();

        var firstKey = NewKey();
        var secondKey = NewKey();
        var answers = await Task.WhenAll(
            world.CompleteAsync(artifact, key: firstKey),
            world.CompleteAsync(artifact, key: secondKey));

        foreach (var answer in answers)
        {
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            answer.Text("state").ShouldBe("ready");
            answer.Text("scan_state").ShouldBe("pending");
            answer.Body.GetProperty("bytes").GetInt64().ShouldBe(body.LongLength);
            answer.Text("failure_code").ShouldBeNull();
        }

        answers[0].Body.GetRawText().ShouldBe(answers[1].Body.GetRawText());
        (await world.RowsAsync()).ShouldBe(1);
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(1, "one completion, one audit row");

        var replaySameKey = await world.CompleteAsync(artifact, key: firstKey);
        replaySameKey.Status.ShouldBe(HttpStatusCode.OK, replaySameKey.ErrorMessage);
        replaySameKey.Text("state").ShouldBe("ready");
        var replayNewKey = await world.CompleteAsync(artifact, key: NewKey());
        replayNewKey.Status.ShouldBe(HttpStatusCode.OK, replayNewKey.ErrorMessage);
        replayNewKey.Text("state").ShouldBe("ready");

        (await world.RowsAsync()).ShouldBe(1);
        (await world.AuditAsync("artifact.complete", artifact)).ShouldBe(1, "a replay adds no audit row");
    }
}
