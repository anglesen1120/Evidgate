using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The read side of the manual runs: the detail's pinned content and latest result, cursor pages of the detail's cases
/// and of the project list, refusal of a bad cursor and limit, a closed run still read, a foreign tenant's run hidden,
/// and the fixed statement count of both routes whatever the run's size.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualRunReadTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualRunReadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    /// <summary>AC3: a case without a result reads latest_result null; one with results reads the highest seq with its fields.</summary>
    [Fact]
    public async Task Detail_LatestResult_IsNullWithoutResults_AndHighestSeqWithResults()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var withResult = await world.CreateCaseAsync(world.Item, "Case with results");
        var noResult = await world.CreateCaseAsync(world.Item, "Case without result");
        var created = await world.CreateRunAsync(new
        {
            name = "Result detail",
            build_label = "v1",
            selection = new { case_ids = new[] { withResult, noResult } },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var resultCase = created.Body.GetProperty("cases").EnumerateArray()
            .First(c => c.GetProperty("manual_test_case_id").GetGuid() == withResult);
        var resultRunCaseId = resultCase.GetProperty("run_case_id").GetGuid();

        // The later sequence carries the earlier clock time: the sequence decides what is latest, not the timestamp.
        await world.ExecuteAsync($"""
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, note, executed_by, executed_at)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{resultRunCaseId:D}', 1,
                   'failed', 'first note', m.id, now()
              from public.membership m
             where m.org_id = '{world.Org:D}' and m.user_id = '{world.Admin:D}';
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, note, executed_by, executed_at)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{resultRunCaseId:D}', 2,
                   'passed', 'latest note', m.id, now() - interval '1 hour'
              from public.membership m
             where m.org_id = '{world.Org:D}' and m.user_id = '{world.Admin:D}';
            """);

        var detail = await world.GetRunAsync(runId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Body.GetProperty("case_count").GetInt32().ShouldBe(2);
        var cases = detail.Body.GetProperty("cases").EnumerateArray().ToArray();
        cases.Length.ShouldBe(2);

        var withResultCase = cases.First(c => c.GetProperty("manual_test_case_id").GetGuid() == withResult);
        AssertStoredCaseContent(withResultCase.GetProperty("content"));
        withResultCase.GetProperty("version_no").GetInt32().ShouldBe(2, "create and approve are two versions");
        withResultCase.GetProperty("content").GetProperty("title").GetString().ShouldBe("Case with results");
        var latest = withResultCase.GetProperty("latest_result");
        latest.ValueKind.ShouldBe(JsonValueKind.Object, "a result exists");
        latest.GetProperty("status").GetString().ShouldBe("passed", "seq 2 is the latest");
        latest.GetProperty("note").GetString().ShouldBe("latest note");
        latest.GetProperty("sequence").GetInt32().ShouldBe(2);
        latest.GetProperty("executed_by").GetGuid().ShouldNotBe(Guid.Empty);
        latest.GetProperty("executed_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.MinValue);
        latest.GetProperty("result_id").GetGuid().ShouldNotBe(Guid.Empty);

        var without = cases.First(c => c.GetProperty("manual_test_case_id").GetGuid() == noResult);
        without.GetProperty("latest_result").ValueKind.ShouldBe(JsonValueKind.Null, "AC3: no result reads null");
        without.GetProperty("content").GetProperty("title").GetString().ShouldBe("Case without result");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"AC3: case without result latest_result={without.GetProperty("latest_result").ValueKind}; " +
            $"case with two results reads seq={latest.GetProperty("sequence").GetInt32()} status={latest.GetProperty("status").GetString()} note={latest.GetProperty("note").GetString()}");
    }

    /// <summary>
    /// The run page reads <c>content.steps.steps</c>: the served content is the stored document, so the steps sit inside
    /// an object, and no case-level expected result exists.
    /// </summary>
    private static void AssertStoredCaseContent(JsonElement content)
    {
        Members(content).ShouldBe("checklist_item_id,code,description,precondition,priority,state,steps,title");
        var document = content.GetProperty("steps");
        Members(document).ShouldBe("steps");
        var step = document.GetProperty("steps").EnumerateArray().ShouldHaveSingleItem();
        Members(step).ShouldBe("action,expected,no");
        step.GetProperty("action").GetString().ShouldBe("Open the screen");
        step.GetProperty("expected").GetString().ShouldBe("It shows");
    }

    private static string Members(JsonElement element) =>
        string.Join(',', element.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));

    /// <summary>The detail pages its cases by position, refuses a bad cursor or limit, reads a closed run, and hides a foreign run.</summary>
    [Fact]
    public async Task Detail_PagingBadCursorClosedStateAndForeignTenant()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var caseIds = new List<Guid>();
        for (var i = 1; i <= 3; i++)
        {
            caseIds.Add(await world.CreateCaseAsync(world.Item, "Paged case " + i));
        }

        var created = await world.CreateRunAsync(new
        {
            name = "Paged run",
            build_label = "v1",
            selection = new { case_ids = caseIds.ToArray() },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        var first = await world.GetRunAsync(runId, "?limit=2");
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Body.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("position").GetInt32()).ShouldBe([1, 2]);
        var cursor = first.Body.GetProperty("next_cursor").GetString();
        cursor.ShouldNotBeNullOrEmpty();

        var second = await world.GetRunAsync(runId, "?limit=2&cursor=" + Uri.EscapeDataString(cursor!));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        var page2 = second.Body.GetProperty("cases").EnumerateArray().ToArray();
        page2.Length.ShouldBe(1);
        page2[0].GetProperty("position").GetInt32().ShouldBe(3);
        second.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

        Refused(await world.GetRunAsync(runId, "?cursor=not-a-cursor"), "/cursor", "invalid");
        Refused(await world.GetRunAsync(runId, "?limit=201"), "/limit", "out_of_range");
        Refused(await world.GetRunAsync(runId, "?limit=0"), "/limit", "out_of_range");

        var receipt = await world.CloseRunAsync(runId);
        receipt.Status.ShouldBe(HttpStatusCode.OK, receipt.ErrorMessage);
        var closed = await world.GetRunAsync(runId);
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);
        closed.Body.GetProperty("state").GetString().ShouldBe("closed");

        var foreignRun = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values ('{foreignRun:D}', '{world.ForeignOrg:D}', '{world.ForeignProject:D}', 'Foreign run', 'v9');
            """);
        var foreign = await world.GetRunAsync(foreignRun);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);
        foreign.ErrorCode.ShouldBe("not_found");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"detail paging: limit=2 -> positions 1,2 + cursor; next page position 3 next_cursor=null; bad cursor=422 /cursor invalid; limit 201/0=422 /limit out_of_range; closed run reads state=closed; foreign run=404 not_found");
    }

    /// <summary>The project list pages newest first, counts cases, excludes a sibling project's runs, and refuses a bad cursor or limit.</summary>
    [Fact]
    public async Task List_PagingNewestFirst_CountsCasesExcludesSibling_AndRefusesBadCursor()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "List case");
        var names = new[] { "Run 1", "Run 2", "Run 3", "Run 4", "Run 5" };
        var runIds = new List<Guid>();
        foreach (var name in names)
        {
            var created = await world.CreateRunAsync(new
            {
                name,
                build_label = "v1",
                selection = new { case_ids = new[] { approved } },
            });
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            runIds.Add(created.Id("run_id"));
        }

        var siblingRun = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.SiblingProject:D}/manual-runs",
            world.As(world.Admin),
            new { name = "Sibling run", build_label = "v1", selection = new { case_ids = new[] { world.SiblingCase } } },
            NewKey());
        siblingRun.Status.ShouldBe(HttpStatusCode.Created, siblingRun.ErrorMessage);
        var siblingRunId = siblingRun.Id("run_id");

        var seen = new List<Guid>();
        var seenNames = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var query = cursor is null ? "?limit=2" : "?limit=2&cursor=" + Uri.EscapeDataString(cursor);
            var page = await world.ListRunsAsync(query);
            page.Status.ShouldBe(HttpStatusCode.OK, page.ErrorMessage);
            var items = page.Body.GetProperty("items").EnumerateArray().ToArray();
            pages++;
            items.Length.ShouldBeLessThanOrEqualTo(2);
            foreach (var item in items)
            {
                seen.Add(item.GetProperty("run_id").GetGuid());
                seenNames.Add(item.GetProperty("name").GetString()!);
                item.GetProperty("case_count").GetInt32().ShouldBe(1);
                item.GetProperty("build_label").GetString().ShouldBe("v1");
                item.GetProperty("state").GetString().ShouldBe("open");
            }

            var next = page.Body.GetProperty("next_cursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        }
        while (cursor is not null);

        pages.ShouldBe(3, "5 runs in pages of 2");
        seen.Distinct().Count().ShouldBe(5);
        seen.ToArray().ShouldBe(runIds.AsEnumerable().Reverse().ToArray(), "newest first");
        seenNames.ShouldBe(names.Reverse().ToArray());
        seen.Contains(siblingRunId).ShouldBeFalse("another project of the same tenant is not on this list");

        var siblingList = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.SiblingProject:D}/manual-runs",
            world.As(world.Admin));
        siblingList.Status.ShouldBe(HttpStatusCode.OK, siblingList.ErrorMessage);
        var siblingItems = siblingList.Body.GetProperty("items").EnumerateArray().ToArray();
        siblingItems.Length.ShouldBe(1);
        siblingItems[0].GetProperty("run_id").GetGuid().ShouldBe(siblingRunId);

        Refused(await world.ListRunsAsync("?cursor=garbage"), "/cursor", "invalid");
        Refused(await world.ListRunsAsync("?limit=201"), "/limit", "out_of_range");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"list paging: {pages} pages of limit=2, order names=[{string.Join(", ", seenNames)}], case_count=1, sibling run excluded, sibling list=1; bad cursor=422 /cursor invalid; limit=201=422 /limit out_of_range");
    }

    /// <summary>
    /// AC1/AC4: the list carries the five buckets of every run of the page, a correction moves one count, closed_at is
    /// null while open and set after close, and a closed run's detail serves the receipt's revision id and hash.
    /// </summary>
    [Fact]
    public async Task List_CountsBucketsClosedAt_AndDetailReceipt()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var cases = new List<Guid>();
        for (var i = 1; i <= 5; i++)
        {
            cases.Add(await world.CreateCaseAsync(world.Item, "Bucket case " + i));
        }

        var created = await world.CreateRunAsync(new
        {
            name = "Buckets",
            build_label = "v1",
            selection = new { case_ids = cases.ToArray() },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var runCases = created.Body.GetProperty("cases").EnumerateArray().ToDictionary(
            item => item.GetProperty("manual_test_case_id").GetGuid(),
            item => item.GetProperty("run_case_id").GetGuid());

        async Task<JsonElement> ListItemAsync(Guid id)
        {
            var list = await world.ListRunsAsync("?limit=200");
            list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
            return list.Body.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("run_id").GetGuid() == id).Clone();
        }

        static void AssertCounts(JsonElement counts, int total, int passed, int failed, int blocked, int skipped, int notExecuted)
        {
            counts.GetProperty("total").GetInt32().ShouldBe(total);
            counts.GetProperty("passed").GetInt32().ShouldBe(passed);
            counts.GetProperty("failed").GetInt32().ShouldBe(failed);
            counts.GetProperty("blocked").GetInt32().ShouldBe(blocked);
            counts.GetProperty("skipped").GetInt32().ShouldBe(skipped);
            counts.GetProperty("not_executed").GetInt32().ShouldBe(notExecuted);
            (passed + failed + blocked + skipped + notExecuted).ShouldBe(total, "the buckets sum to total");
        }

        (await ManualOutcomeTestData.AppendAsync(world, runId, runCases[cases[0]], "failed"))
            .Status.ShouldBe(HttpStatusCode.Created);
        (await ManualOutcomeTestData.AppendAsync(world, runId, runCases[cases[1]], "failed"))
            .Status.ShouldBe(HttpStatusCode.Created);
        (await ManualOutcomeTestData.AppendAsync(world, runId, runCases[cases[2]], "blocked"))
            .Status.ShouldBe(HttpStatusCode.Created);
        (await ManualOutcomeTestData.AppendAsync(world, runId, runCases[cases[3]], "skipped"))
            .Status.ShouldBe(HttpStatusCode.Created);

        var beforeCorrection = await ListItemAsync(runId);
        AssertCounts(beforeCorrection.GetProperty("counts"), 5, 0, 2, 1, 1, 1);
        beforeCorrection.GetProperty("counts").GetProperty("total").GetInt32()
            .ShouldBe(beforeCorrection.GetProperty("case_count").GetInt32());
        beforeCorrection.GetProperty("closed_at").ValueKind.ShouldBe(JsonValueKind.Null);

        (await ManualOutcomeTestData.AppendAsync(world, runId, runCases[cases[0]], "passed"))
            .Status.ShouldBe(HttpStatusCode.Created);

        var otherCase = await world.CreateCaseAsync(world.Item, "Other run case");
        var other = await world.CreateRunAsync(new
        {
            name = "Other run",
            build_label = "v1",
            selection = new { case_ids = new[] { otherCase } },
        });
        other.Status.ShouldBe(HttpStatusCode.Created, other.ErrorMessage);
        var otherRunId = other.Id("run_id");

        var openDetail = await world.GetRunAsync(runId);
        openDetail.Status.ShouldBe(HttpStatusCode.OK, openDetail.ErrorMessage);
        openDetail.Body.GetProperty("closed_at").ValueKind.ShouldBe(JsonValueKind.Null);
        openDetail.Body.GetProperty("manual_evidence_revision_id").ValueKind.ShouldBe(JsonValueKind.Null);
        openDetail.Body.GetProperty("content_hash").ValueKind.ShouldBe(JsonValueKind.Null);
        AssertCounts(openDetail.Body.GetProperty("counts"), 5, 1, 1, 1, 1, 1);

        var receipt = await world.CloseRunAsync(runId);
        receipt.Status.ShouldBe(HttpStatusCode.OK, receipt.ErrorMessage);
        var revisionId = receipt.Body.GetProperty("manual_evidence_revision_id").GetGuid();
        var contentHash = receipt.Body.GetProperty("content_hash").GetString()!;

        var closedItem = await ListItemAsync(runId);
        AssertCounts(closedItem.GetProperty("counts"), 5, 1, 1, 1, 1, 1);
        closedItem.GetProperty("counts").GetProperty("total").GetInt32()
            .ShouldBe(closedItem.GetProperty("case_count").GetInt32());
        var closedAt = closedItem.GetProperty("closed_at").GetDateTimeOffset();
        closedAt.ShouldBeGreaterThan(DateTimeOffset.MinValue);

        var openItem = await ListItemAsync(otherRunId);
        AssertCounts(openItem.GetProperty("counts"), 1, 0, 0, 0, 0, 1);
        openItem.GetProperty("closed_at").ValueKind.ShouldBe(JsonValueKind.Null);

        var closedDetail = await world.GetRunAsync(runId);
        closedDetail.Status.ShouldBe(HttpStatusCode.OK, closedDetail.ErrorMessage);
        AssertCounts(closedDetail.Body.GetProperty("counts"), 5, 1, 1, 1, 1, 1);
        closedDetail.Body.GetProperty("closed_at").GetDateTimeOffset().ShouldBe(closedAt);
        closedDetail.Body.GetProperty("manual_evidence_revision_id").GetGuid().ShouldBe(revisionId);
        closedDetail.Body.GetProperty("content_hash").GetString().ShouldBe(contentHash);

        var otherDetail = await world.GetRunAsync(otherRunId);
        otherDetail.Status.ShouldBe(HttpStatusCode.OK, otherDetail.ErrorMessage);
        AssertCounts(otherDetail.Body.GetProperty("counts"), 1, 0, 0, 0, 0, 1);
        otherDetail.Body.GetProperty("closed_at").ValueKind.ShouldBe(JsonValueKind.Null);
        otherDetail.Body.GetProperty("manual_evidence_revision_id").ValueKind.ShouldBe(JsonValueKind.Null);
        otherDetail.Body.GetProperty("content_hash").ValueKind.ShouldBe(JsonValueKind.Null);

        // A closed row without a revision (only reachable outside the close route) answers nulls and zero counts.
        var orphan = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label, state, closed_at)
            values ('{orphan:D}', '{world.Org:D}', '{world.Project:D}', 'Closed without revision', 'v1', 'closed', now());
            """);
        var orphanDetail = await world.GetRunAsync(orphan);
        orphanDetail.Status.ShouldBe(HttpStatusCode.OK, orphanDetail.ErrorMessage);
        AssertCounts(orphanDetail.Body.GetProperty("counts"), 0, 0, 0, 0, 0, 0);
        orphanDetail.Body.GetProperty("closed_at").ValueKind.ShouldBe(JsonValueKind.String);
        orphanDetail.Body.GetProperty("manual_evidence_revision_id").ValueKind.ShouldBe(JsonValueKind.Null);
        orphanDetail.Body.GetProperty("content_hash").ValueKind.ShouldBe(JsonValueKind.Null);
        AssertCounts((await ListItemAsync(orphan)).GetProperty("counts"), 0, 0, 0, 0, 0, 0);
    }

    /// <summary>AC8: the list and the detail each issue a fixed number of statements for 1 run and for several runs, and for 1 case and 100 cases.</summary>
    [Fact]
    public async Task Read_StatementCount_EqualForOneRunAndSeveralRuns()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var oneCase = await world.CreateCaseAsync(world.Item, "Single case");
        var oneRun = await world.CreateRunAsync(new
        {
            name = "One case",
            build_label = "v1",
            selection = new { case_ids = new[] { oneCase } },
        });
        oneRun.Status.ShouldBe(HttpStatusCode.Created, oneRun.ErrorMessage);
        var oneRunId = oneRun.Id("run_id");

        async Task<(int List, int Detail)> MeasureAsync(Guid runId, int expectedItems, int expectedCases)
        {
            world.Api.Statements.Clear();
            var list = await world.ListRunsAsync("?limit=200");
            list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
            list.Body.GetProperty("items").GetArrayLength().ShouldBe(expectedItems);
            var listCount = world.Api.Statements.Snapshot()
                .Count(statement => statement.Contains("public.manual_run", StringComparison.Ordinal));

            world.Api.Statements.Clear();
            var detail = await world.GetRunAsync(runId, "?limit=200");
            detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
            detail.Body.GetProperty("cases").GetArrayLength().ShouldBe(expectedCases);
            var detailCount = world.Api.Statements.Snapshot()
                .Count(statement => statement.Contains("public.manual_run", StringComparison.Ordinal));
            return (listCount, detailCount);
        }

        var single = await MeasureAsync(oneRunId, 1, 1);

        var hundredCases = await world.SeedBulkCasesAsync(world.Item, "PAGE", 100);
        var hundredRun = await world.CreateRunAsync(new
        {
            name = "Hundred cases",
            build_label = "v1",
            selection = new { case_ids = hundredCases },
        });
        hundredRun.Status.ShouldBe(HttpStatusCode.Created, hundredRun.ErrorMessage);
        hundredRun.Body.GetProperty("cases").GetArrayLength().ShouldBe(100);
        var hundredRunId = hundredRun.Id("run_id");

        for (var i = 1; i <= 3; i++)
        {
            var extra = await world.CreateRunAsync(new
            {
                name = "Extra run " + i,
                build_label = "v1",
                selection = new { case_ids = new[] { oneCase } },
            });
            extra.Status.ShouldBe(HttpStatusCode.Created, extra.ErrorMessage);
        }

        var several = await MeasureAsync(hundredRunId, 5, 100);

        several.Detail.ShouldBe(single.Detail, "the detail statement count does not grow with the run's cases");
        several.List.ShouldBe(single.List, "the list statement count does not grow with the runs on the page or their cases");
        single.List.ShouldBe(2, "one list statement and one counts statement for the page");
        single.Detail.ShouldBe(3, "one header statement, one cases statement and one counts statement");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"AC8: list statements 1-run={single.List}, 5-runs={several.List}; detail statements 1-case={single.Detail}, 100-case={several.Detail}; equality asserted");
    }

    private static void Refused(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason);
    }
}
