using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The bounds of one import over the real host and a real PostgreSQL with a scripted source on a fake clock: the item cap
/// and its off-by-one, the throttle retries and their clamp, the deadline, the refusal categories, and that a scan which
/// stops early never marks an item removed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportBoundsTests
{
    private const int Cap = 120;
    private const int PerPage = 40;
    private static readonly TimeSpan Long = TimeSpan.FromHours(1);

    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportBoundsTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Import_ExactlyTheCapOfIssues_IsCompleteWithNoCursor()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxItems = Cap });
        ScriptBugs(world.Source, PerPage, PerPage, PerPage, lastCursor: null);

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("issues_read").ShouldBe(Cap);
        answer.Flag("partial").ShouldBeFalse();
        answer.Optional("next_cursor").ShouldBeNull();
        (await world.CountAsync("tracker_item")).ShouldBe(Cap);
    }

    [Fact]
    public async Task Import_CapReachedWithMorePages_StopsPartialAtTheNextCursor()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxItems = Cap });
        ScriptBugs(world.Source, PerPage, PerPage, PerPage, lastCursor: "c4");

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("item_cap");
        answer.Optional("next_cursor").ShouldBe("c4");
        answer.Count("issues_read").ShouldBe(Cap);
        world.Source.Calls.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Import_OneIssueOverTheCap_WritesTheCapAndResumesAtThatPage()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxItems = Cap });
        ScriptBugs(world.Source, PerPage, PerPage, PerPage + 1, lastCursor: null);

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("item_cap");
        answer.Optional("next_cursor").ShouldBe("c3");
        answer.Count("issues_read").ShouldBe(Cap);
        (await world.CountAsync("tracker_item")).ShouldBe(Cap);
    }

    [Fact]
    public async Task Import_PartialScan_NeverMarksAnItemRemoved()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxItems = 1 });
        world.Source.Pages[Start] = PageOf(null, Issue("A", TrackerItemKind.Bug));
        (await world.ImportAsync()).Flag("partial").ShouldBeFalse();

        world.Source.Pages[Start] = PageOf(null, Issue("B", TrackerItemKind.Bug), Issue("C", TrackerItemKind.Bug));
        var partial = await world.ImportAsync();

        partial.Flag("partial").ShouldBeTrue();
        (await world.CountAsync("tracker_item")).ShouldBe(2);
        (await world.CountAsync("tracker_item", "removed_at is not null")).ShouldBe(0);
    }

    [Fact]
    public async Task Import_ThrottledThenServed_WaitsTheClampedRetryAfterOnTheFakeClock()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { Deadline = Long });
        world.Source.Script.Enqueue(new ImportPageResult.Throttled(TimeSpan.FromSeconds(10)));
        world.Source.Script.Enqueue(new ImportPageResult.Throttled(TimeSpan.Zero));
        world.Source.Pages[Start] = PageOf(null, Issue("A", TrackerItemKind.Bug));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeFalse();
        answer.Count("issues_read").ShouldBe(1);
        var calls = world.Source.Calls;
        calls.Count.ShouldBe(3);

        // 10 s as asked, then the 1 s floor for a zero Retry-After; the fake clock moved by exactly each wait.
        world.Waits.ShouldBe([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1)]);
        (calls[1].At - calls[0].At).ShouldBe(TimeSpan.FromSeconds(10));
        (calls[2].At - calls[1].At).ShouldBe(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Import_ThrottledPastTheRetryBudget_StopsPartialAndWaitsAtMostAMinuteEach()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { Deadline = Long });
        for (var attempt = 0; attempt < 4; attempt++)
        {
            world.Source.Script.Enqueue(new ImportPageResult.Throttled(TimeSpan.FromHours(1)));
        }

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("throttled");
        answer.Count("issues_read").ShouldBe(0);
        var calls = world.Source.Calls;
        calls.Count.ShouldBe(4);

        // Each wait is the provider's hour clamped to 60 s, and the fake clock moved by exactly that between calls.
        world.Waits.ShouldBe([TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60)]);
        for (var index = 1; index < calls.Count; index++)
        {
            (calls[index].At - calls[index - 1].At).ShouldBe(TimeSpan.FromSeconds(60));
        }
    }

    [Fact]
    public async Task Import_DeadlinePassesBetweenPages_StopsPartialAtTheNextCursorAndKeepsThePageWritten()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(30) });
        world.Source.Pages[Start] = PageOf("c2", Issue("A", TrackerItemKind.Bug));
        world.Source.Pages["c2"] = PageOf(null, Issue("B", TrackerItemKind.Bug));
        world.Source.OnFetch = () => world.Clock.Advance(TimeSpan.FromMinutes(1));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("deadline");
        answer.Optional("next_cursor").ShouldBe("c2");
        answer.Count("issues_read").ShouldBe(1);
        (await world.CountAsync("tracker_item")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_UnauthorizedOnTheFirstPage_AnswersReauthRequiredWithoutDetail()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = new ImportPageResult.Failed("unauthorized");

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.ErrorCode.ShouldBe("tracker_reauth_required");
        (await world.CountAsync("tracker_item")).ShouldBe(0);
    }

    [Fact]
    public async Task Import_UnauthorizedAfterAFirstPage_KeepsThePageAndStopsPartial()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf("c2", Issue("A", TrackerItemKind.Bug));
        world.Source.Pages["c2"] = new ImportPageResult.Failed("unauthorized");

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("unauthorized");
        answer.Optional("next_cursor").ShouldBe("c2");
        (await world.CountAsync("tracker_item")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_ProviderUnavailableOnTheFirstPage_Answers503()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = new ImportPageResult.Failed("unavailable");

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Import_ResourceTheTokenWasNotOffered_Answers422OnTheResourceField()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = new ImportPageResult.Failed("resource_not_offered");

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.Body.GetRawText().ShouldContain("/resource_id");
    }

    [Fact]
    public async Task Import_ThrottledSecondPage_KeepsTheCursorAndTheCommittedFirstPage()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxThrottleWaits = 0 });
        world.Source.Pages[Start] = PageOf("c2", Issue("S1"));
        world.Source.Pages["c2"] = new ImportPageResult.Throttled(TimeSpan.FromSeconds(5));

        var partial = await world.ImportAsync();

        partial.Status.ShouldBe(HttpStatusCode.OK);
        partial.Optional("stop_reason").ShouldBe("throttled");
        partial.Optional("next_cursor").ShouldBe("c2");
        partial.Count("issues_read").ShouldBe(1);
        (await world.CountAsync("requirement_version")).ShouldBe(1);
        world.Source.Pages["c2"] = PageOf(null, Issue("S2"));
        var resumed = await world.ImportAsync(TrackerImportWorld.Selection(partial.Optional("next_cursor")));
        resumed.Status.ShouldBe(HttpStatusCode.OK);
        resumed.Flag("partial").ShouldBeFalse();
        (await world.CountAsync("tracker_item")).ShouldBe(2);
    }

    [Theory]
    [InlineData("invalid_filter", "/query")]
    [InlineData("invalid_cursor", "/cursor")]
    public async Task ImportAndPreview_InvalidProviderInput_AnswersSafe422(string category, string path)
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = new ImportPageResult.Failed(category);

        foreach (var answer in new[] { await world.ImportAsync(), await world.PreviewAsync() })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("request_invalid");
            answer.Body.GetRawText().ShouldContain(path);
            answer.Body.GetRawText().ShouldNotContain(TrackerImportWorld.AccessCanary);
        }

        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(2, "item_cap")]
    [InlineData(12, "parent_overflow")]
    public async Task Import_StoppedWithWaitingChildren_HandsOutACursorOnlyWhenTheyFit(int children, string reason)
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxItems = children });
        var longParent = new string('p', 190);
        world.Source.Pages[Start] = PageOf(
            "c2", [.. Enumerable.Range(0, children).Select(index => Issue($"S{index}", TrackerItemKind.Story, longParent + index))]);

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe(reason);
        (answer.Optional("next_cursor") is null).ShouldBe(reason == "parent_overflow");
        answer.Count("parents_unresolved").ShouldBe(children);
        (await world.CountAsync("requirement")).ShouldBe(children);
    }

    [Theory]
    [InlineData(2048, true)]
    [InlineData(2049, false)]
    public void Parse_CursorLength_AcceptsOnlyTheContractBound(int length, bool accepted)
    {
        var body = System.Text.Json.JsonSerializer.SerializeToElement(new { resource_id = "team-1", cursor = new string('x', length) });

        var parsed = TrackerImportRequest.Parse(body);

        parsed.IsSuccess.ShouldBe(accepted);
        if (accepted)
        {
            parsed.Value.Cursor.ShouldNotBeNull().Length.ShouldBe(length);
        }
        else
        {
            parsed.Error.ShouldNotBeNull().Code.ShouldBe("request_invalid");
        }
    }

    // Pages of bug issues with distinct provider ids: items only, so a cap case stays cheap.
    private static void ScriptBugs(FakeImportSource source, int first, int second, int third, string? lastCursor)
    {
        source.Pages[Start] = PageOf("c2", Bugs(1, first));
        source.Pages["c2"] = PageOf("c3", Bugs(2, second));
        source.Pages["c3"] = PageOf(lastCursor, Bugs(3, third));
    }

    private static ImportedIssue[] Bugs(int page, int count) =>
        [.. Enumerable.Range(0, count).Select(index => Issue($"P{page}-{index}", TrackerItemKind.Bug))];
}
