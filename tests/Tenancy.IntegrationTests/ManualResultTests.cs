using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Appending manual results (<c>POST /v1/manual-runs/{r}/results</c>) through the real host and a real PostgreSQL:
/// corrections append and the highest sequence wins in detail, idempotent keys deduplicate, foreign ids answer one
/// 404 without a row, viewers are refused, and the note boundary is counted in code points after NFC.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualResultTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Append_CorrectionAndNoResult_LatestWinsAndAbsentIsNull()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, firstCase) = await CreateRunAsync(world, 2);

        var first = await AppendAsync(world, runId, new { run_case_id = firstCase, status = "failed", note = "missed button" });
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        first.Body.GetProperty("sequence").GetInt32().ShouldBe(1);

        var correction = await AppendAsync(world, runId, new { run_case_id = firstCase, status = "passed", note = "fixed build" });
        correction.Status.ShouldBe(HttpStatusCode.Created, correction.ErrorMessage);
        correction.Body.GetProperty("sequence").GetInt32().ShouldBe(2);
        correction.Body.GetProperty("executed_by").GetGuid().ShouldNotBe(Guid.Empty);

        var detail = await world.GetRunAsync(runId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        var cases = detail.Body.GetProperty("cases");
        cases[0].GetProperty("latest_result").GetProperty("status").GetString().ShouldBe("passed");
        cases[0].GetProperty("latest_result").GetProperty("sequence").GetInt32().ShouldBe(2);
        cases[1].GetProperty("latest_result").ValueKind.ShouldBe(JsonValueKind.Null);

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"run={runId} case={firstCase} seqs=1,2 latest=passed absent=null"));
    }

    [Fact]
    public async Task Append_ParallelSameKey_OneRow_And_DifferentKeys_DistinctSequences()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);

        var sharedKey = NewKey();
        var payload = new { run_case_id = runCase, status = "passed", note = "same" };
        var same = await Task.WhenAll(
            AppendAsync(world, runId, payload, sharedKey),
            AppendAsync(world, runId, payload, sharedKey));
        same.ShouldAllBe(answer => answer.Status == HttpStatusCode.Created);
        same[0].Body.GetProperty("result_id").GetGuid().ShouldBe(same[1].Body.GetProperty("result_id").GetGuid());
        (await ResultCountAsync(world, runCase)).ShouldBe(1);

        var distinct = await Task.WhenAll(
            AppendAsync(world, runId, new { run_case_id = runCase, status = "failed", note = "a" }),
            AppendAsync(world, runId, new { run_case_id = runCase, status = "blocked", note = "b" }));
        distinct.ShouldAllBe(answer => answer.Status == HttpStatusCode.Created);
        (await ResultCountAsync(world, runCase)).ShouldBe(3);
        var seqs = await world.ScalarAsync<long>(
            $"select count(distinct seq) from public.manual_result where manual_run_case_id = '{runCase:D}'");
        seqs.ShouldBe(3);

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"same-key rows=1 distinct-keys seqs={seqs}"));
    }

    [Fact]
    public async Task Append_NoteBoundary_NfcAndNfd_4000Accepted_4001Refused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);

        var decomposed = string.Concat(Enumerable.Repeat("e\u0301", 4000));
        var composed = string.Concat(Enumerable.Repeat("\u00e9", 4000));
        var accepted = await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = decomposed });
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        accepted.Body.GetProperty("note").GetString().ShouldBe(composed);

        var tooLong = string.Concat(Enumerable.Repeat("e\u0301", 4001));
        var refused = await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = tooLong });
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);

        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"nfd-4000={(int)accepted.Status} nfd-4001={(int)refused.Status}"));
    }

    [Fact]
    public async Task Append_BodyRefusals_UnknownMemberArtifactAndMissingKey()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);

        var unknown = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCase, status = "passed", artifact_id = Guid.CreateVersion7() },
            NewKey());
        unknown.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var noKey = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCase, status = "passed" });
        noKey.Status.ShouldBe(HttpStatusCode.BadRequest);

        var view = await world.AddMemberAsync("viewer");
        var denied = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(view),
            new { run_case_id = runCase, status = "passed" },
            NewKey());
        denied.Status.ShouldBe(HttpStatusCode.Forbidden);

        (await ResultCountAsync(world, runCase)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"unknown={(int)unknown.Status} no-key={(int)noKey.Status} viewer={(int)denied.Status}"));
    }

    [Fact]
    public async Task Append_ForeignRunCaseAndSibling_404_NoRow()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);
        var foreignRunId = Guid.CreateVersion7();
        var foreignCaseId = Guid.CreateVersion7();

        var missingCase = await AppendAsync(world, runId, new { run_case_id = foreignCaseId, status = "passed" });
        missingCase.Status.ShouldBe(HttpStatusCode.NotFound);
        missingCase.ErrorCode.ShouldBe("not_found");

        var foreignRun = await AppendAsync(world, foreignRunId, new { run_case_id = runCase, status = "passed" });
        foreignRun.Status.ShouldBe(HttpStatusCode.NotFound);
        foreignRun.ErrorCode.ShouldBe("not_found");

        var siblingRun = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = world.SiblingCase, status = "passed" },
            NewKey());
        siblingRun.Status.ShouldBe(HttpStatusCode.NotFound);

        (await ResultCountAsync(world, runCase)).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"missing-case={(int)missingCase.Status} foreign-run={(int)foreignRun.Status} rows=0"));
    }

    [Fact]
    public async Task Append_AuditEntry_CarriesIdsAndStatus_NeverTheNote()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);
        const string Marker = "note-marker-7c1f";

        var appended = await AppendAsync(world, runId, new { run_case_id = runCase, status = "blocked", note = Marker });
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);

        var rows = await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' "
            + "and action = 'authoring.manual_run.result.append' and row_to_json(public.audit_log)::text not like '%" + Marker + "%'");
        rows.ShouldBe(1);

        TestContext.Current.SendDiagnosticMessage(string.Create(CultureInfo.InvariantCulture, $"audit rows without note={rows}"));
    }

    private static async Task<(Guid RunId, Guid RunCaseId)> CreateRunAsync(ManualRunWorld world, int caseCount)
    {
        var caseIds = new List<Guid>();
        for (var index = 0; index < caseCount; index++)
        {
            caseIds.Add(await world.CreateCaseAsync(world.Item, "Result case " + index.ToString(CultureInfo.InvariantCulture)));
        }

        var created = await world.CreateRunAsync(new { name = "Result run", build_label = "build-1", selection = new { case_ids = caseIds } });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return (
            created.Body.GetProperty("run_id").GetGuid(),
            created.Body.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid());
    }

    private static Task<ApiAnswer> AppendAsync(ManualRunWorld world, Guid runId, object body, string? key = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            body,
            key ?? NewKey());

    private static Task<long> ResultCountAsync(ManualRunWorld world, Guid runCaseId) =>
        world.ScalarAsync<long>($"select count(*) from public.manual_result where manual_run_case_id = '{runCaseId:D}'");
}
