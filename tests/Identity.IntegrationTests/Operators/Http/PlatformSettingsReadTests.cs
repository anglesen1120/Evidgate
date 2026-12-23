using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 1 over the real operator host: baseline revision, ETag, history and the drift warning.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsReadTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task First_read_creates_the_baseline_revision_and_answers_its_etag()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);

        var first = await SettingsApi.ViewAsync(actor);

        first.Status.ShouldBe(HttpStatusCode.OK);
        var revisionId = first.RevisionId;
        first.ETag.ShouldBe($"\"{revisionId:D}\"");
        first.Sequence.ShouldBe(1L);
        first.Json.GetProperty("group").GetString().ShouldBe(PlatformSettingsGroups.Default);
        first.Json.GetProperty("schema_version").GetInt32().ShouldBe(1);
        var revision = first.Json.GetProperty("revision");
        revision.GetProperty("actor_type").GetString().ShouldBe("system");
        revision.GetProperty("actor_id").ValueKind.ShouldBe(JsonValueKind.Null);
        first.Fields.GetProperty("limit").GetInt32().ShouldBe(PlatformSettingsGroups.DefaultLimit);
        first.Fields.GetProperty("mode").GetString().ShouldBe(PlatformSettingsGroups.DefaultMode);
        var secret = first.Json.GetProperty("secrets").GetProperty(PlatformSettingsGroups.SecretSlot);
        secret.GetProperty("configured").GetBoolean().ShouldBeFalse();
        secret.GetProperty("rotated_at").ValueKind.ShouldBe(JsonValueKind.Null);

        var state = await SettingsDb.StateAsync(world.Database);
        state.Revisions.ShouldBe(1);
        state.CurrentRevision.ShouldBe(revisionId);
        state.Notices.ShouldBe(0);
        (await SettingsDb.AuditCountAsync(
                world.Database, PlatformSettingsGroups.Default, "platform_setting.bootstrap"))
            .ShouldBe(1);

        var second = await SettingsApi.ViewAsync(actor);
        second.Status.ShouldBe(HttpStatusCode.OK);
        second.RevisionId.ShouldBe(revisionId);
        second.ETag.ShouldBe(first.ETag);
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(state);
    }

    [Fact]
    public async Task Unknown_group_reads_404_and_an_unknown_publish_is_refused_without_changes()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);

        var view = await SettingsApi.ViewAsync(actor, "no.such.group");
        view.Status.ShouldBe(HttpStatusCode.NotFound);
        view.ErrorCode.ShouldBe("not_found");
        var history = await SettingsApi.HistoryAsync(actor, "no.such.group");
        history.Status.ShouldBe(HttpStatusCode.NotFound);
        history.ErrorCode.ShouldBe("not_found");

        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        var publish = await SettingsApi.PublishAsync(
            actor, $"\"{Guid.CreateVersion7():D}\"", SettingsApi.PublishJson(31), "no.such.group");
        publish.Status.ShouldBe(HttpStatusCode.Forbidden);
        publish.ErrorCode.ShouldBe("forbidden");

        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
        (await SettingsDb.CountAsync(
                world.Database,
                "select count(*) from public.platform_setting_revision where group_name = @group",
                ("group", "no.such.group")))
            .ShouldBe(0);
    }

    [Fact]
    public async Task History_pages_newest_first_without_gaps_or_repeats()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);

        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var etag = baseline.ETag;
        var ids = new List<Guid> { baseline.RevisionId };
        foreach (var limit in new[] { 31, 32, 33, 34 })
        {
            var published = await SettingsApi.PublishAsync(actor, etag, SettingsApi.PublishJson(limit));
            published.Status.ShouldBe(HttpStatusCode.OK);
            etag = published.ETag;
            ids.Add(published.RevisionId);
        }

        var rows = new List<(long Seq, Guid Id, Guid? Predecessor)>();
        var pageSizes = new List<int>();
        string? cursor = null;
        do
        {
            var page = await SettingsApi.HistoryAsync(actor, cursor: cursor, limit: 2);
            page.Status.ShouldBe(HttpStatusCode.OK);
            var items = page.Json.GetProperty("items");
            pageSizes.Add(items.GetArrayLength());
            foreach (var item in items.EnumerateArray())
            {
                rows.Add((
                    item.GetProperty("seq").GetInt64(),
                    item.GetProperty("id").GetGuid(),
                    item.GetProperty("predecessor_id").ValueKind == JsonValueKind.Null
                        ? null
                        : item.GetProperty("predecessor_id").GetGuid()));
            }

            cursor = page.Json.GetProperty("next_cursor").ValueKind == JsonValueKind.String
                ? page.Json.GetProperty("next_cursor").GetString()
                : null;
        }
        while (cursor is not null);

        pageSizes.ShouldBe([2, 2, 1]);
        rows.Select(row => row.Seq).ShouldBe([5L, 4L, 3L, 2L, 1L]);
        rows.Select(row => row.Id).ShouldBe(Enumerable.Reverse(ids));
        rows.ShouldAllBe(row => row.Seq == 1 ? row.Predecessor == null : row.Predecessor != null);
        foreach (var row in rows.Where(row => row.Predecessor is not null))
        {
            rows.Single(other => other.Seq == row.Seq - 1).Id.ShouldBe(row.Predecessor!.Value);
        }
    }

    [Fact]
    public async Task Concurrent_first_reads_create_exactly_one_baseline_revision()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var first = await world.SignInOperatorAsync(host);
        var second = await world.SignInOperatorAsync(host);

        var requests = new List<Task<SettingsAnswer>>();
        for (var index = 0; index < 3; index++)
        {
            requests.Add(SettingsApi.ViewAsync(first));
            requests.Add(SettingsApi.ViewAsync(second));
        }

        var answers = await Task.WhenAll(requests);
        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.OK);
        answers.Select(answer => answer.RevisionId).Distinct().Count().ShouldBe(1);
        answers.Select(answer => answer.ETag).Distinct().Count().ShouldBe(1);

        var state = await SettingsDb.StateAsync(world.Database);
        state.Revisions.ShouldBe(1);
        state.Notices.ShouldBe(0);
        (await SettingsDb.AuditCountAsync(
                world.Database, PlatformSettingsGroups.Default, "platform_setting.bootstrap"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Startup_warns_when_the_configured_value_differs_from_the_stored_revision_naming_only_the_key()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var hostA = world.NewHost(new SettingsHostConfig
        {
            Extra = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [PlatformSettingsGroups.LimitKey] = "111",
            },
        });
        var actorA = await world.SignInOperatorAsync(hostA);
        var baseline = await SettingsApi.ViewAsync(actorA);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        baseline.Fields.GetProperty("limit").GetInt32().ShouldBe(111);

        var logs = new CapturingLoggerProvider();
        var hostB = world.NewHost(new SettingsHostConfig
        {
            Logs = logs,
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
            Extra = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [PlatformSettingsGroups.LimitKey] = "222",
            },
        });
        _ = hostB.Services;

        bool IsDrift(CapturedLog entry) =>
            entry.Category.EndsWith("PlatformSettingsReader", StringComparison.Ordinal)
            && entry.Level == LogLevel.Warning
            && entry.Message.Contains(PlatformSettingsGroups.LimitKey, StringComparison.Ordinal);

        var warned = await SettingsDb.WaitUntilAsync(
            () => logs.Entries.Any(IsDrift), TimeSpan.FromSeconds(15));
        warned.ShouldBeTrue("a configured value changed after the baseline must be reported at startup");

        var warning = logs.Entries.First(IsDrift);
        warning.Message.ShouldNotContain("111");
        warning.Message.ShouldNotContain("222");
        warning.State.ShouldAllBe(text => !text.Contains("111") && !text.Contains("222"));

        var actorB = await world.SignInOperatorAsync(hostB);
        var viewB = await SettingsApi.ViewAsync(actorB);
        viewB.Status.ShouldBe(HttpStatusCode.OK);
        viewB.Fields.GetProperty("limit").GetInt32().ShouldBe(111);
    }
}
