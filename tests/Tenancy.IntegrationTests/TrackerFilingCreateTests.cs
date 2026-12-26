using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Filing one bug from a failed result through the real host and PostgreSQL: both providers, both source kinds, the
/// previewed bytes, one create under concurrent presses, lost answers and link retries, and the redaction boundary.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerFilingCreateTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public TrackerFilingCreateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task ManualFailure_FilesExactlyOneLinkedBugWithPreviewedBytes(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);
        var caseId = await world.World.CreateCaseAsync(world.World.Item, "Payment with a saved card fails");
        var resultId = await world.CreateFailedManualResultAsync("Payment with a saved card fails", "Card was declined", caseId);

        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Text("provider").ShouldBe(TrackerProviders.ToWire(provider));
        var manualRunId = await world.ScalarAsync<Guid>(
            $"select manual_run_id from public.manual_result where org_id = '{world.Org:D}' and id = '{resultId:D}'");
        var evidenceUrl = $"https://evidgate.test/orgs/{world.Org:D}/projects/{world.Project:D}/authoring/manual-runs/{manualRunId:D}";
        preview.Text("evidence_url").ShouldBe(evidenceUrl);
        preview.Text("description")!.ShouldContain("Open the screen");
        preview.Text("description")!.ShouldContain("It shows");
        preview.Text("description")!.ShouldContain("Left out of this issue");

        var filed = await world.FileManualAsync(connection, resultId, preview.Text("content_hash"));
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        filed.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();
        filed.Text("refusal_reason").ShouldBeNull();
        filed.Text("issue_key").ShouldNotBeNullOrEmpty();
        var operationId = filed.Id("id");
        var itemId = filed.Body.GetProperty("tracker_item_id").GetGuid();

        var read = await world.ReadOperationAsync(operationId);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Body.TryGetProperty("already_filed", out _).ShouldBeFalse();

        var creates = world.Provider.Requests.Where(world.Provider.IsCreate).ToList();
        creates.Count.ShouldBe(1);
        AssertSentBytes(provider, creates[0].Body, preview);

        var link = provider == TrackerProvider.JiraCloud
            ? world.Provider.Requests.Single(r => r.Method == "POST" && r.Url.Contains("/remotelink", StringComparison.Ordinal))
            : world.Provider.Requests.Single(r => r.Method == "POST" && r.Body.Contains("attachmentCreate(", StringComparison.Ordinal));
        using var linkBody = JsonDocument.Parse(link.Body);
        var linkedUrl = provider == TrackerProvider.JiraCloud
            ? linkBody.RootElement.GetProperty("object").GetProperty("url").GetString()
            : linkBody.RootElement.GetProperty("variables").GetProperty("input").GetProperty("url").GetString();
        linkedUrl.ShouldBe(evidenceUrl);

        var issue = world.Provider.Issues.Single(i => i.Key != "LINK");
        var stored = await world.ScalarAsync<string>(
            $"select kind || '|' || provider_id || '|' || title from public.tracker_item where org_id = '{world.Org:D}' and id = '{itemId:D}'");
        stored.ShouldBe($"bug|{issue.ProviderId}|{preview.Text("title")}");
        (await world.CountAsync("tracker_item", $"provider_id = '{issue.ProviderId}'")).ShouldBe(1);
        (await world.CountAsync("tracker_item_link",
            $"tracker_item_id = '{itemId:D}' and manual_test_case_id = '{caseId:D}'")).ShouldBe(1);
        (await world.CountAsync("tracker_issue_operation",
            $"id = '{operationId:D}' and state = 'linked' and provider_issue_id = '{issue.ProviderId}'")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'tracker.issue.created'")).ShouldBe(1);
        world.Provider.Requests.Where(world.Provider.IsWrite).Count().ShouldBe(2, "one create and one link");
        world.Provider.Requests.ShouldAllBe(r => !r.Body.Contains("jira-client-secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task AutomatedFailure_FilesOneLinkedBug(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var (runId, executionKey, attemptNo) = await world.SeedFailedAttemptAsync("Checkout total is wrong", "Expected 10 got 9");
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);

        var preview = await world.PreviewAttemptAsync(connection, runId, executionKey, attemptNo);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Text("title").ShouldBe("Checkout total is wrong");
        preview.Text("description")!.ShouldContain("Expected 10 got 9");
        preview.Text("evidence_url").ShouldBe(
            $"https://evidgate.test/orgs/{world.Org:D}/projects/{world.Project:D}/runs/{runId:D}");

        var filed = await world.FileAttemptAsync(connection, runId, executionKey, attemptNo, preview.Text("content_hash")!);
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        filed.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();
        var itemId = filed.Body.GetProperty("tracker_item_id").GetGuid();

        AssertSentBytes(provider, world.Provider.Requests.Single(world.Provider.IsCreate).Body, preview);
        var link = provider == TrackerProvider.JiraCloud
            ? world.Provider.Requests.Single(r => r.Method == "POST" && r.Url.Contains("/remotelink", StringComparison.Ordinal))
            : world.Provider.Requests.Single(r => r.Method == "POST" && r.Body.Contains("attachmentCreate(", StringComparison.Ordinal));
        using var linkBody = JsonDocument.Parse(link.Body);
        var linkedUrl = provider == TrackerProvider.JiraCloud
            ? linkBody.RootElement.GetProperty("object").GetProperty("url").GetString()
            : linkBody.RootElement.GetProperty("variables").GetProperty("input").GetProperty("url").GetString();
        linkedUrl.ShouldBe(preview.Text("evidence_url"));
        (await world.CountAsync("tracker_item", $"id = '{itemId:D}' and kind = 'bug'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "kind = 'bug'")).ShouldBe(1);
        (await world.CountAsync("tracker_item_link", $"tracker_item_id = '{itemId:D}' and test_case_id is not null")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'tracker.issue.created'")).ShouldBe(1);
    }

    [Fact]
    public async Task AutomatedFailure_KeepsTheLiveMessage_WhenARawReportEventArrivesAfterIt()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var (runId, executionKey, attemptNo) = await world.SeedFailedAttemptAsync("Checkout total is wrong", "Expected 10 got 9");
        await world.ExecuteAsync($$$"""
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash, payload)
            values ('{{{Guid.CreateVersion7()}}}', '{{{world.Org}}}', '{{{runId}}}', '{{{Guid.CreateVersion7()}}}',
                    'shard-1', 2, '{{{executionKey}}}', {{{attemptNo}}}, 'test.finished', 'failed',
                    'sha256:{{{new string('f', 64)}}}', '{"ext":{"schema":"playwright/1"}}'::jsonb)
            """);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);

        var preview = await world.PreviewAttemptAsync(connection, runId, executionKey, attemptNo);

        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Text("description")!.ShouldContain("Expected 10 got 9");
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task RepeatedPresses_AndTwoCallers_SendOneCreate(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Search ignores the filter", "No results shown");
        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        var hash = preview.Text("content_hash")!;

        var key = NewKey();
        var first = await world.FileManualAsync(connection, resultId, hash, key);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("linked");
        first.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();

        var sameKey = await world.FileManualAsync(connection, resultId, hash, key);
        sameKey.Status.ShouldBe(HttpStatusCode.OK, sameKey.ErrorMessage);
        sameKey.Text("state").ShouldBe("linked");
        sameKey.Body.GetProperty("already_filed").GetBoolean().ShouldBeTrue();
        sameKey.Id("id").ShouldBe(first.Id("id"));

        var otherUser = await world.World.AddMemberAsync("qa_engineer");
        var otherCaller = await world.FileManualAsync(connection, resultId, hash, NewKey(), otherUser);
        otherCaller.Status.ShouldBe(HttpStatusCode.OK, otherCaller.ErrorMessage);
        otherCaller.Body.GetProperty("already_filed").GetBoolean().ShouldBeTrue();
        otherCaller.Id("id").ShouldBe(first.Id("id"));
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    [Fact]
    public async Task ParallelCallersWithDifferentKeys_SendOneCreate()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Parallel press", "One bug only");
        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        var hash = preview.Text("content_hash")!;

        var answers = await Task.WhenAll(
            world.FileManualAsync(connection, resultId, hash, NewKey()),
            world.FileManualAsync(connection, resultId, hash, NewKey()));
        answers.ShouldAllBe(a => a.Status == HttpStatusCode.OK);
        answers.Select(a => a.Id("id")).Distinct().Count().ShouldBe(1);
        answers.Count(a => !a.Body.GetProperty("already_filed").GetBoolean()).ShouldBe(1);
        answers.Count(a => a.Body.GetProperty("already_filed").GetBoolean()).ShouldBe(1);
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task LostAnswer_IsReconciledByMarkerAndNeverCreatesTwice(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Lost answer", "The provider filed it");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;

        world.Provider.CreateStatus = 500;
        world.Provider.RecordCreateEvenOnError = true;
        var first = await world.FileManualAsync(connection, resultId, hash);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("unknown");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);

        world.Provider.CreateStatus = 200;
        world.Provider.RecordCreateEvenOnError = false;
        var second = await world.FileManualAsync(connection, resultId, hash, NewKey());
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        second.Text("state").ShouldBe("linked");
        second.Id("id").ShouldBe(first.Id("id"));
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    [Fact]
    public async Task Timeout_LeavesUnknownAndLaterCallOnlyLooksUp()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Timeout", "No answer");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;

        world.Provider.HangCreate = true;
        var pending = world.FileManualAsync(connection, resultId, hash);
        await TrackerFilingWorld.UntilAsync(() => world.Provider.Requests.Any(world.Provider.IsCreate));
        world.Clock.Advance(TimeSpan.FromSeconds(31));
        var first = await pending;
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("unknown");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);

        world.Provider.HangCreate = false;
        var second = await world.FileManualAsync(connection, resultId, hash, NewKey());
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        second.Text("state").ShouldBe("unknown");
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task LinkFailure_IsRetriedWithoutASecondCreate(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Link failed", "Evidence link down");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;

        world.Provider.FailLink = true;
        var first = await world.FileManualAsync(connection, resultId, hash);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("link_failed");
        first.Text("issue_key").ShouldNotBeNullOrEmpty();
        first.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();

        world.Provider.FailLink = false;
        var retry = await world.FileManualAsync(connection, resultId, hash, NewKey());
        retry.Status.ShouldBe(HttpStatusCode.OK, retry.ErrorMessage);
        retry.Text("state").ShouldBe("linked");
        retry.Body.GetProperty("already_filed").GetBoolean().ShouldBeTrue();
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.tracker_item_link where org_id = '{world.Org:D}' and tracker_item_id = '{retry.Body.GetProperty("tracker_item_id").GetGuid():D}'")).ShouldBe(1);
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task LinkAlreadyPresentOnRetry_IsReusedWithoutASecondLinkOrCreate(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(provider);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Existing link", "Link already at provider");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;
        var evidenceUrl = preview.Text("evidence_url")!;

        world.Provider.FailLink = true;
        var first = await world.FileManualAsync(connection, resultId, hash);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("link_failed");
        var itemId = first.Body.GetProperty("tracker_item_id").GetGuid();
        var issue = world.Provider.Issues.Single(i => i.Key != "LINK");
        world.Provider.SeedIssue(new FakeTrackerIssue(issue.ProviderId, "LINK", "link", evidenceUrl, "linked:" + evidenceUrl));

        world.Provider.FailLink = false;
        var retry = await world.FileManualAsync(connection, resultId, hash, NewKey());
        retry.Status.ShouldBe(HttpStatusCode.OK, retry.ErrorMessage);
        retry.Text("state").ShouldBe("linked");
        retry.Body.GetProperty("tracker_item_id").GetGuid().ShouldBe(itemId);
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
        (await world.CountAsync("tracker_item_link", $"tracker_item_id = '{itemId:D}'")).ShouldBe(1);
        if (provider == TrackerProvider.JiraCloud)
        {
            world.Provider.Requests.Where(r => r.Method == "POST" && r.Url.Contains("/remotelink", StringComparison.Ordinal)).Count().ShouldBe(1);
        }
        else
        {
            world.Provider.Requests.Where(r => r.Body.Contains("attachmentCreate(", StringComparison.Ordinal)).Count().ShouldBe(1);
        }
    }

    [Fact]
    public async Task ProviderRefusal_AllowsANewFiling()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Refused then fixed", "Provider says no");
        var preview = await world.PreviewManualAsync(connection, resultId);
        var hash = preview.Text("content_hash")!;

        world.Provider.CreateStatus = 400;
        var refused = await world.FileManualAsync(connection, resultId, hash);
        refused.Status.ShouldBe(HttpStatusCode.OK, refused.ErrorMessage);
        refused.Text("state").ShouldBe("refused");
        refused.Text("refusal_reason").ShouldBe("provider_refused");
        refused.Body.GetProperty("tracker_item_id").ValueKind.ShouldBe(JsonValueKind.Null);
        refused.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();

        world.Provider.CreateStatus = 200;
        var retried = await world.FileManualAsync(connection, resultId, hash, NewKey());
        retried.Status.ShouldBe(HttpStatusCode.OK, retried.ErrorMessage);
        retried.Text("state").ShouldBe("linked");
        retried.Body.GetProperty("already_filed").GetBoolean().ShouldBeFalse();
        retried.Id("id").ShouldNotBe(refused.Id("id"));
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(2);
    }

    [Fact]
    public async Task LongCaseTitle_IsCappedAt200WithEllipsis_AndStored()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var title = new string('T', 230);
        var resultId = await world.CreateFailedManualResultAsync(title, "Long title");
        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Text("title")!.Length.ShouldBe(200);
        preview.Text("title")!.EndsWith('…').ShouldBeTrue();

        var filed = await world.FileManualAsync(connection, resultId, preview.Text("content_hash"));
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        var itemId = filed.Body.GetProperty("tracker_item_id").GetGuid();
        var storedTitle = await world.ScalarAsync<string>(
            $"select title from public.tracker_item where org_id = '{world.Org:D}' and id = '{itemId:D}'");
        storedTitle.Length.ShouldBe(200);
        storedTitle.EndsWith('…').ShouldBeTrue();
    }

    [Fact]
    public async Task CanarySecret_NeverLeavesTheRedactedTextOrAuthorizationHeader()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var canary = "ghp_" + new string('A', 36);
        await world.ExecuteAsync($"""
            update public.environment set name = '{canary}'
             where id = (select environment_id from public.environment_revision where id = '{world.World.EnvironmentRevision:D}')
            """);
        var connection = await world.ConnectWriteAsync(TrackerProvider.JiraCloud);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync(
            "Secret note", $"the card failed with token {canary} in the header");
        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        preview.Body.GetRawText().ShouldNotContain(canary);

        var filed = await world.FileManualAsync(connection, resultId, preview.Text("content_hash"));
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        (await world.AuditTextAsync()).ShouldNotContain(canary);
        world.Provider.Requests.ShouldAllBe(r => !r.Body.Contains(canary, StringComparison.Ordinal));
        world.Provider.Requests.ShouldAllBe(r => !r.Url.Contains(canary, StringComparison.Ordinal));
        foreach (var request in world.Provider.Requests.Where(r => r.Token is not null))
        {
            request.Body.ShouldNotContain(request.Token!, Case.Sensitive);
            request.Url.ShouldNotContain(request.Token!, Case.Sensitive);
        }

        // The stored item's title and description are redacted together with the environment name.
        var itemText = await world.ScalarAsync<string>(
            $"""
            select coalesce(title, '') || '|' || coalesce((select string_agg(audit_log::text, ' ') from public.audit_log audit_log where audit_log.org_id = '{world.Org:D}'), '')
              from public.tracker_item where org_id = '{world.Org:D}'
            """);
        itemText.ShouldNotContain(canary);
    }

    [Fact]
    public async Task RedirectOnCreate_IsNotFollowed()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Redirect", "Provider bounces");
        var preview = await world.PreviewManualAsync(connection, resultId);
        world.Provider.RedirectCreate = true;

        var filed = await world.FileManualAsync(connection, resultId, preview.Text("content_hash"));
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("unknown");
        world.Provider.Requests.ShouldAllBe(r => !r.Url.Contains("evil.example.test", StringComparison.Ordinal));
        world.Provider.Requests.Where(world.Provider.IsCreate).Count().ShouldBe(1);
    }

    private static void AssertSentBytes(TrackerProvider provider, string createBody, ApiAnswer preview)
    {
        using var document = JsonDocument.Parse(createBody);
        if (provider == TrackerProvider.JiraCloud)
        {
            var fields = document.RootElement.GetProperty("fields");
            fields.GetProperty("summary").GetString().ShouldBe(preview.Text("title"));
            var sentDescription = fields.GetProperty("description");
            var sent = sentDescription.ValueKind == JsonValueKind.String
                ? sentDescription.GetString()
                : sentDescription.GetRawText();
            sent.ShouldBe(preview.Text("description"));
            fields.GetProperty("labels").EnumerateArray().Select(x => x.GetString()!)
                .ShouldContain(label => label.StartsWith("evidgate-", StringComparison.Ordinal));
        }
        else
        {
            var input = document.RootElement.GetProperty("variables").GetProperty("input");
            input.GetProperty("title").GetString().ShouldBe(preview.Text("title"));
            input.GetProperty("description").GetString().ShouldBe(preview.Text("description")!);
        }
    }
}
