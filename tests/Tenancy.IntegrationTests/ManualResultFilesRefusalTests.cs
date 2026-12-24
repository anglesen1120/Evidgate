using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Refusals of <c>artifact_ids</c> on the append route: every ineligible file answers the same 422 body (unknown,
/// another run case, project or tenant, already used, pending upload, rejected), writes no result row and no link;
/// eleven ids and duplicate ids are refused for their shape.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesRefusalTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    [Fact]
    public async Task Attach_EveryIneligibleFile_OneUniform422_NoResultRowNoLink()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (own, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);
        var (siblingCase, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[1]);
        var (siblingRun, siblingRunCase) = await world.SeedRunAsync(world.Org, world.SiblingProject, world.SiblingCase);
        var (siblingProject, _) = await ManualResultFilesApi.UploadAsync(world, siblingRun, siblingRunCase);
        var (foreignRun, foreignRunCase) = await world.SeedRunAsync(world.ForeignOrg, world.ForeignProject, world.ForeignCase);
        var foreign = await SeedForeignFileAsync(world, foreignRun, foreignRunCase);
        var pending = await ManualResultFilesApi.PendingUploadAsync(world, runId, runCases[0]);
        var rejected = await ManualResultFilesApi.RejectedAsync(world, store, runId, runCases[0]);

        // One accepted append uses its file, so a later result naming it is refused as already used.
        var first = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [own]);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var resultsBefore = await ResultCountAsync(world, runId);
        var linksBefore = await LinkCountAsync(world, runId);

        var causes = new (string Cause, Guid Artifact)[]
        {
            ("sibling run case", siblingCase),
            ("sibling project", siblingProject),
            ("other org", foreign),
            ("already used", own),
            ("pending upload", pending),
            ("rejected", rejected),
            ("unknown", Guid.CreateVersion7()),
        };
        string? expectedBody = null;
        foreach (var (cause, artifact) in causes)
        {
            var refused = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [artifact]);
            AssertUnavailable(refused, cause);
            if (expectedBody is null)
            {
                expectedBody = WithoutRequestId(refused);
            }
            else
            {
                WithoutRequestId(refused).ShouldBe(expectedBody, $"'{cause}' must answer exactly like every other cause");
            }

            (await ResultCountAsync(world, runId)).ShouldBe(resultsBefore, $"'{cause}' writes no result row");
            (await LinkCountAsync(world, runId)).ShouldBe(linksBefore, $"'{cause}' writes no link");
        }

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"causes={causes.Length} uniform-422=true results={resultsBefore} links={linksBefore}"));
    }

    [Fact]
    public async Task Attach_MixedValidAndRefused_WritesNothingAtAll()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (own, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);
        var (siblingCase, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[1]);

        var refused = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [own, siblingCase]);

        AssertUnavailable(refused, "one valid and one foreign file");
        (await ResultCountAsync(world, runId)).ShouldBe(0, "the whole append is rolled back");
        (await LinkCountAsync(world, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task Attach_ElevenIds_AndDuplicateIds_Are422_NoResultRow()
    {
        await using var world = await ManualRunWorld.StartAsync(fixture, hosts, configuration: store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 1);
        var (own, _) = await ManualResultFilesApi.UploadAsync(world, runId, runCases[0]);
        var eleven = Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7()).Prepend(own).ToArray();

        var tooMany = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], eleven);
        AssertInvalid(tooMany, "/artifact_ids", "out_of_range");
        var duplicate = await ManualResultFilesApi.AppendAsync(world, runId, runCases[0], [own, own]);
        AssertInvalid(duplicate, "/artifact_ids", "duplicate");

        (await ResultCountAsync(world, runId)).ShouldBe(0);
        (await LinkCountAsync(world, runId)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(string.Create(
            CultureInfo.InvariantCulture, $"eleven={(int)tooMany.Status} duplicate={(int)duplicate.Status} results=0 links=0"));
    }

    private static async Task<Guid> SeedForeignFileAsync(ManualRunWorld world, Guid runId, Guid runCaseId)
    {
        var artifact = Guid.CreateVersion7();
        var body = AuthoringInputUploadWorld.Png();
        var sha = AuthoringInputUploadWorld.Sha(body);
        var key = $"org/{world.ForeignOrg:D}/project/{world.ForeignProject:D}/input/{artifact:D}";
        await world.ExecuteAsync($"""
            insert into public.artifact
              (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type,
               checksum, sensitivity, scan_state, state, bytes, file_name)
            values ('{artifact:D}', '{world.ForeignOrg:D}', '{world.ForeignProject:D}', '{runId:D}', '{runCaseId:D}',
                    'screenshot', '{key}', 'image/png', '{sha}', 'normal', 'pending', 'ready', {body.LongLength},
                    'foreign.png');
            """);
        return artifact;
    }

    private static void AssertUnavailable(ApiAnswer answer, string cause)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{cause}: {answer.ErrorMessage}");
        answer.ErrorCode.ShouldBe("request_invalid", cause);
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/artifact_ids"
            && detail.GetProperty("reason").GetString() == "artifact_unavailable", cause);
    }

    private static void AssertInvalid(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path
            && detail.GetProperty("reason").GetString() == reason);
    }

    private static Task<long> ResultCountAsync(ManualRunWorld world, Guid runId) =>
        world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_id = '{runId:D}'");

    private static Task<long> LinkCountAsync(ManualRunWorld world, Guid runId) =>
        world.ScalarAsync<long>($"select count(*) from public.manual_result_artifact where manual_run_id = '{runId:D}'");

    /// <summary>The refusal without the per-request trace id, so two refusals can be compared byte for byte.</summary>
    private static string WithoutRequestId(ApiAnswer answer)
    {
        var error = answer.Body.GetProperty("error");
        return string.Join(
            '|',
            error.EnumerateObject().Where(p => p.Name != "request_id").Select(p => p.Name + "=" + p.Value.GetRawText()));
    }
}
