// Request URLs are written inline so each test reads as the request it sends.
#pragma warning disable CA1861
using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>GET /v1/runs/{r}/reports</c>: the run's stored reports newest first, keyset-paged, with the comparison route's
/// not-found answers and nothing that locates or fingerprints the report bytes.
/// </summary>
public sealed partial class ReportComparisonTests
{
    [Fact]
    public async Task List_Reports_AreNewestFirstWithoutGapOrRepeatAcrossPages()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        var oldest = await SeedReportAsync(world, runId);
        var refused = await SeedReportAsync(world, runId, outcome: "unsupported", reason: "unknown_producer_kind");
        var newest = await SeedReprocessAsync(world, runId, oldest);

        var first = await ListAsync(world, runId, "?limit=2");
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        ReportIds(first).ShouldBe([newest.Id, refused.Id]);
        var cursor = first.Body.GetProperty("next_cursor").GetString().ShouldNotBeNull();

        var second = await ListAsync(world, runId, "?limit=2&cursor=" + Uri.EscapeDataString(cursor));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        ReportIds(second).ShouldBe([oldest.Id]);
        second.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

        var reprocess = Items(first)[0];
        reprocess.GetProperty("reprocessed").GetBoolean().ShouldBeTrue();
        reprocess.GetProperty("parser_version").GetString().ShouldBe(ReprocessVersion);
        var unsupported = Items(first)[1];
        unsupported.GetProperty("reprocessed").GetBoolean().ShouldBeFalse();
        unsupported.GetProperty("outcome").GetString().ShouldBe("unsupported");
        unsupported.GetProperty("reason").GetString().ShouldBe("unknown_producer_kind");
        unsupported.GetProperty("parser_id").ValueKind.ShouldBe(JsonValueKind.Null);
        unsupported.GetProperty("raw_report_artifact_id").GetGuid().ShouldBe(refused.ArtifactId);
        unsupported.GetProperty("producer_kind").GetString().ShouldBe(ProducerKind);
        unsupported.GetProperty("created_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task List_Item_CarriesNoChecksumObjectKeyOrFileName()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await SeedReportAsync(world, runId);

        var answer = await ListAsync(world, runId);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Keys(answer.Body).ShouldBe(["items", "next_cursor", "unread"]);
        Keys(Items(answer)[0]).ShouldBe(
        [
            "created_at", "outcome", "parser_id", "parser_version", "producer_kind", "raw_report_artifact_id",
            "reason", "report_id", "reprocessed",
        ]);
        var text = answer.Body.GetRawText();
        text.ShouldNotContain("sha256:");
        text.ShouldNotContain("org/");
    }

    [Fact]
    public async Task List_RunWithoutReports_IsAnEmptyPage()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await SeedReportAsync(world, await SeedRunAsync(world));

        var answer = await ListAsync(world, runId);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).ShouldBeEmpty();
        answer.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task List_UnknownRunAndOtherTenantsRun_AreTheOneNotFound()
    {
        await using var world = await StartAsync();
        var (otherOrg, otherProject, otherRunId) = await CreateOtherTenantAsync(world);
        await SeedReportAsync(world, otherRunId, org: otherOrg, project: otherProject);

        var unknown = await ListAsync(world, Guid.CreateVersion7());
        var foreign = await ListAsync(world, otherRunId);

        unknown.Status.ShouldBe(HttpStatusCode.NotFound, unknown.ErrorMessage);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound, foreign.ErrorMessage);
        foreign.ErrorCode.ShouldBe("not_found");
        foreign.ErrorCode.ShouldBe(unknown.ErrorCode);
        foreign.ErrorMessage.ShouldBe(unknown.ErrorMessage);
    }

    [Fact]
    public async Task List_ProjectScopedCaller_ReadsItsOwnProjectAndNotASibling()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await SeedReportAsync(world, runId);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("comparison-sibling"));
        var unknown = await ListAsync(world, Guid.CreateVersion7());

        var own = await ListAsProjectAsync(world, world.Project, runId);
        var other = await ListAsProjectAsync(world, sibling, runId);

        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        Items(own).Length.ShouldBe(1);
        other.Status.ShouldBe(HttpStatusCode.NotFound, other.ErrorMessage);
        other.ErrorMessage.ShouldBe(unknown.ErrorMessage);
    }

    [Fact]
    public async Task List_WithoutRunRead_IsForbidden()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);

        var answer = await world.Client.SendAsync(
            HttpMethod.Get,
            ListUrl(runId),
            TenancyApiFactory.Resolved(serviceOrg: world.Org, servicePermissions: ["run:create"]));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
    }

    [Theory]
    [InlineData("?limit=0", HttpStatusCode.UnprocessableEntity, "limit")]
    [InlineData("?limit=201", HttpStatusCode.UnprocessableEntity, "limit")]
    [InlineData("?limit=01", HttpStatusCode.BadRequest, "limit")]
    [InlineData("?cursor=2", HttpStatusCode.UnprocessableEntity, "cursor")]
    [InlineData("?cursor=d.nothing", HttpStatusCode.UnprocessableEntity, "cursor")]
    public async Task List_UnusablePageRequest_IsRefusedAndNamed(string query, HttpStatusCode status, string path)
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);

        var answer = await ListAsync(world, runId, query);

        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetRawText().ShouldContain($"\"{path}\"");
    }

    /// <summary>
    /// 500 reports stored by one statement share one <c>created_at</c>, so the walk also proves the id tie-break, and
    /// the plan of the handler's own statement is read back and printed.
    /// </summary>
    [Fact]
    public async Task List_FiveHundredReports_WalkEveryOneOnceThroughTheRunIndex()
    {
        await using var world = await StartAsync();
        var runId = await SeedRunAsync(world);
        await SeedManyReportsAsync(world, runId, 500);
        await SeedManyReportsAsync(world, await SeedRunAsync(world), 500);
        await _fixture.ExecuteAsync(world.Database, "analyze public.raw_report; analyze public.artifact");

        var walked = new List<Guid>();
        string? cursor = null;
        do
        {
            var answer = await ListAsync(
                world,
                runId,
                "?limit=200" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor)));
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            walked.AddRange(ReportIds(answer));
            cursor = answer.Body.GetProperty("next_cursor").GetString();
        }
        while (cursor is not null && walked.Count <= 500);

        walked.Count.ShouldBe(500);
        walked.Distinct().Count().ShouldBe(500);

        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await scope.SetAsync("enable_seqscan", "off");
        var statement = RunReportListSql.FirstPage
            .Replace("@run_id", $"'{runId:D}'::uuid", StringComparison.Ordinal)
            .Replace("@limit", "51", StringComparison.Ordinal);
        var plan = await scope.ScalarAsync<string>("explain (format json) " + statement);
        TestContext.Current.TestOutputHelper?.WriteLine(plan);
        ShouldReachReportsThroughTheRun(plan);
    }

    // Two paths are bounded by the run, and the artifact estimate decides which one the planner takes.
    private static void ShouldReachReportsThroughTheRun(string plan)
    {
        var byRun = plan.Contains("raw_report_run_idx", StringComparison.Ordinal);
        var byArtifact = (plan.Contains("artifact_org_id_run_key", StringComparison.Ordinal)
                || plan.Contains("artifact_run_attempt_page_idx", StringComparison.Ordinal))
            && plan.Contains("raw_report_artifact_idx", StringComparison.Ordinal);
        (byRun || byArtifact).ShouldBeTrue(plan);

        using var document = JsonDocument.Parse(plan);
        SequentialScans(document.RootElement[0].GetProperty("Plan"))
            .ShouldNotContain(relation => relation == "raw_report" || relation == "artifact", plan);
    }

    private static IEnumerable<string?> SequentialScans(JsonElement node)
    {
        if (node.GetProperty("Node Type").GetString() is "Seq Scan")
        {
            yield return node.GetProperty("Relation Name").GetString();
        }

        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var relation in children.EnumerateArray().SelectMany(SequentialScans))
            {
                yield return relation;
            }
        }
    }

    private static string ListUrl(Guid runId, string query = "") =>
        string.Create(CultureInfo.InvariantCulture, $"/v1/runs/{runId}/reports{query}");

    private static Task<ApiAnswer> ListAsync(World world, Guid runId, string query = "") =>
        world.Client.SendAsync(HttpMethod.Get, ListUrl(runId, query), world.Admin);

    private async Task<ApiAnswer> ListAsProjectAsync(World world, Guid project, Guid runId)
    {
        using var narrowed = TenancyApiFactory.WithPrincipal(
            _fixture.AppConnectionString(world.Database),
            world.Org,
            project,
            RequestPrincipal.Member(world.User));
        using var client = narrowed.CreateClient();

        return await client.SendAsync(
            HttpMethod.Get,
            ListUrl(runId),
            TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org));
    }

    private static JsonElement[] Items(ApiAnswer answer) => [.. answer.Body.GetProperty("items").EnumerateArray()];

    private static Guid[] ReportIds(ApiAnswer answer) =>
        [.. Items(answer).Select(item => item.GetProperty("report_id").GetGuid())];

    /// <summary>Artifacts and their reports in bulk, written with owner privileges; no event or slot is needed to list them.</summary>
    private async Task SeedManyReportsAsync(World world, Guid runId, int count)
    {
        var scope = string.Create(
            CultureInfo.InvariantCulture,
            $"org/{world.Org:D}/project/{world.Project:D}/run/{runId:D}/attempt/");
        await _fixture.ExecuteAsync(
            world.Database,
            "with ids as (select gen_random_uuid() as id from generate_series(1, " + count.ToString(CultureInfo.InvariantCulture)
            + ")), artifacts as (insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, "
            + "kind, object_key, media_type, checksum, sensitivity, state) "
            + $"select id, '{world.Org:D}', '{world.Project:D}', '{runId:D}', replace(id::text, '-', '') || replace(id::text, '-', ''), "
            + $"1, 'raw_report', '{scope}' || replace(id::text, '-', '') || replace(id::text, '-', '') || '/1/' || id::text, "
            + $"'application/xml', '{Checksum}', 'normal', 'ready' from ids returning id) "
            + "insert into public.raw_report (id, org_id, run_id, artifact_id, producer_kind, parser_id, parser_version, "
            + "outcome, observed_tests, observed_failures, discrepancies) "
            + $"select gen_random_uuid(), '{world.Org:D}', '{runId:D}', id, '{ProducerKind}', '{ParserId}', '{ParserVersion}', "
            + "'mapped', 0, 0, '[]'::jsonb from artifacts");
    }
}
