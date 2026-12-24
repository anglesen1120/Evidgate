using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The approval's edges beyond the happy path and the closed refusals: a reused key with another body, a key
/// reused after a failed attempt, a stale version after a real script move, malformed If-Match forms, an existing
/// revision answering after its case is retired, the contract's 4 KiB cap and check order, and the canary in
/// telemetry and responses.
/// </summary>
public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private const int ApproveBodyCapBytes = 4096;

    [Fact]
    public async Task Approve_SameKeyWithAnotherBody_IsIdempotencyConflictAndLeavesTheStoredRevisionAlone()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "conflict-body");
        var key = NewKey();
        var first = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var revisionId = first.Id("revision_id");

        var conflict = await ApproveAsync(
            world, script.ScriptId, "sha256:" + new string('b', 64), key: key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.ErrorMessage);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        conflict.Body.GetRawText().ShouldNotContain(script.ContentHash);
        (await CountAsync(world, "script_revision", $"script_id = '{script.ScriptId:D}'")).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(1);
        var stored = await StoredRevisionAsync(world, script.ScriptId);
        stored.Id.ShouldBe(revisionId);
        stored.ContentHash.ShouldBe(script.ContentHash);

        var replay = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: key);
        replay.Status.ShouldBe(HttpStatusCode.Created, "the first approval's stored answer still replays");
        replay.Body.GetRawText().ShouldBe(first.Body.GetRawText());

        var otherKey = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        otherKey.Status.ShouldBe(HttpStatusCode.OK, otherKey.ErrorMessage);
        otherKey.Id("revision_id").ShouldBe(revisionId);
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Approve_FailedAttempt_LeavesTheKeyForTheCorrectedRetry()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "key-after-failure");
        var key = NewKey();

        var wrong = await ApproveAsync(world, script.ScriptId, "sha256:" + new string('c', 64), key: key);
        wrong.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, wrong.ErrorMessage);
        wrong.ErrorCode.ShouldBe("request_invalid");
        wrong.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/content_hash"
            && detail.GetProperty("reason").GetString() == "hash_mismatch");
        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));

        var retry = await ApproveAsync(world, script.ScriptId, script.ContentHash, key: key);
        retry.Status.ShouldBe(HttpStatusCode.Created, "a failed request never completes the key");
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Approve_StaleIfMatchAfterTheScriptMoves_Is412AndTheCurrentEtagApproves()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "stale-after-move");

        var atV1 = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), world.As);
        atV1.Status.ShouldBe(HttpStatusCode.OK, atV1.ErrorMessage);
        atV1.ETag.ShouldBe("\"1\"");

        // A real update of the script row moves its version; the stored content and hash stay the same.
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.generated_script set state = state where id = '{script.ScriptId:D}'");

        var atV2 = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), world.As);
        atV2.Status.ShouldBe(HttpStatusCode.OK, atV2.ErrorMessage);
        atV2.ETag.ShouldBe("\"2\"");
        atV2.Text("content").ShouldBe(script.Content);

        var stale = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: atV1.ETag);
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, stale.ErrorMessage);
        stale.ErrorCode.ShouldBe("precondition_failed");
        stale.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/If-Match" && detail.GetProperty("reason").GetString() == "stale");
        stale.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/version" && detail.GetProperty("reason").GetString() == "2");
        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));

        var current = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: atV2.ETag);
        current.Status.ShouldBe(HttpStatusCode.Created, current.ErrorMessage);
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("draft");
    }

    [Fact]
    public async Task Approve_IfMatchOtherThanAPositiveVersion_Is422InvalidWhileWeakQuotesAccept()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "if-match-forms");

        foreach (var raw in new[] { "\"abc\"", "\"0\"", "\"1.5\"", "W/\"-1\"", "\" 1 \"" })
        {
            var answer = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: raw);
            await AssertErrorAsync(world, answer, HttpStatusCode.UnprocessableEntity, "request_invalid", "/If-Match", "invalid");
        }

        var weak = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: "W/\"1\"");
        weak.Status.ShouldBe(HttpStatusCode.Created, weak.ErrorMessage);
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Approve_ExistingRevision_StillAnswersStoredRevisionAfterTheCaseIsRetired()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "existing-after-retire");
        var first = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);

        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.manual_test_case set state = 'retired' where id = '{approved:D}'");

        var replay = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        replay.Status.ShouldBe(HttpStatusCode.OK, "an existing revision is returned unchanged without a new refusal");
        replay.Id("revision_id").ShouldBe(first.Id("revision_id"));
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task Approve_UnknownProjectAndScript_AnswerInTheContractsCheckOrder()
    {
        await using var world = await StartAsync();
        var unknownScript = Guid.CreateVersion7();

        var unknownProject = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{Guid.CreateVersion7():D}/generated-scripts/{unknownScript:D}/approve",
            world.As,
            new { },
            NewKey(),
            "\"1\"");
        unknownProject.Status.ShouldBe(HttpStatusCode.NotFound, "the project is judged before the body's members");

        var shapeless = await ApproveAsync(
            world, unknownScript, "sha256:" + new string('a', 64), body: new { });
        shapeless.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, "the body's members are judged before the script");

        var unknown = await ApproveAsync(world, unknownScript, "sha256:" + new string('a', 64));
        unknown.Status.ShouldBe(HttpStatusCode.NotFound, unknown.ErrorMessage);
        unknown.ErrorCode.ShouldBe("not_found");
        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Approve_BodyOverThe4KiBCap_Is413PayloadTooLarge()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "body-cap");
        var json = "{\"content_hash\":\"" + script.ContentHash + "\"}";

        var over = await SendRawApprovalAsync(world, script.ScriptId, json.PadRight(ApproveBodyCapBytes + 1));
        over.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge, "the approval body is capped at 4 KiB");
        using var document = JsonDocument.Parse(over.Text);
        document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("payload_too_large");
        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));

        var atCap = await SendRawApprovalAsync(world, script.ScriptId, json.PadRight(ApproveBodyCapBytes));
        atCap.Status.ShouldBe(HttpStatusCode.Created, atCap.Text);
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    private static async Task<(HttpStatusCode Status, string Text)> SendRawApprovalAsync(World world, Guid scriptId, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ApproveUrl(world, scriptId))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        world.As(request.Headers);
        request.Headers.Add("Idempotency-Key", NewKey());
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var response = await world.Client.SendAsync(request, Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task ApproveAndTestability_Canary_StaysOutOfTelemetryAuditAndResponses()
    {
        var logs = new CapturingLoggerProvider();
        await using var world = await StartAsync(services => services.AddLogging(logging => logging.AddProvider(logs)));
        var item = await SeedChecklistItemAsync(world);
        var steps = $$"""{"steps":[{"no":1,"action":"{{Canary}} step","expected":"Shown"},{"no":2,"action":"Click pay","expected":"Paid"}]}""";
        const string titleCanary = "title-canary-do-not-log";
        const string locatorCanary = "locator-canary-do-not-log";
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved", steps, titleCanary);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        // Starts after the seed: the listener is process-wide and Npgsql spans carry the fixture's own SQL text.
        using var telemetry = new TelemetryCapture();
        var script = await RegisterBoundScriptAsync(world, approved, "leak-" + Canary, locatorCanary);
        script.Content.ShouldContain(Canary);

        var bad = await ApproveAsync(world, script.ScriptId, "sha256:" + new string('d', 64));
        bad.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, bad.ErrorMessage);
        var stale = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: "\"9\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, stale.ErrorMessage);
        foreach (var forbidden in new[] { Canary, titleCanary, locatorCanary })
        {
            bad.Body.GetRawText().ShouldNotContain(forbidden);
            stale.Body.GetRawText().ShouldNotContain(forbidden);
        }

        var stored = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        stored.Status.ShouldBe(HttpStatusCode.Created, stored.ErrorMessage);
        stored.Body.GetRawText().ShouldNotContain(Canary);

        var detail = await world.Client.SendAsync(HttpMethod.Get, $"{world.Scripts}/{script.ScriptId:D}", world.As);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Body.GetRawText().ShouldNotContain(Canary);

        var list = await world.Client.SendAsync(HttpMethod.Get, world.Scripts, world.As);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        list.Body.GetRawText().ShouldNotContain(Canary);

        var testability = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/testability", world.As);
        testability.Status.ShouldBe(HttpStatusCode.OK, testability.ErrorMessage);
        testability.Body.GetRawText().ShouldNotContain(Canary);
        var seen = telemetry.Values;

        var revision = await StoredRevisionAsync(world, script.ScriptId);
        revision.Content.ShouldBe(script.Content, "the revision stores the approved bytes as they are");

        (await CountAsync(
            world, "audit_log",
            $"org_id = '{world.Org:D}' and to_jsonb(audit_log)::text like '%{Canary}%'")).ShouldBe(0);
        seen.ShouldContain("ApproveGeneratedScriptCommand", "the capture is the positive control for the leak assertions");
        seen.ShouldContain(EvidgateTelemetry.ScriptRevisionsMetricName);
        logs.Entries.ShouldNotBeEmpty("the log capture is the positive control for the leak assertions");
        var logged = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        foreach (var forbidden in new[] { Canary, titleCanary, locatorCanary })
        {
            seen.Where(value => value.Contains(forbidden, StringComparison.Ordinal)).ShouldBeEmpty(forbidden);
            logged.Where(text => text.Contains(forbidden, StringComparison.Ordinal)).ShouldBeEmpty(forbidden);
        }
    }

    /// <summary>Keeps every Activity tag/event and every metric tag/name observed while it is alive.</summary>
    private sealed class TelemetryCapture : IDisposable
    {
        private readonly ConcurrentQueue<string> _values = new();
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters;

        internal TelemetryCapture()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);

            _meters = new MeterListener
            {
                InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
            };
            _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<int>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<double>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.Start();
        }

        internal IReadOnlyList<string> Values => [.. _values];

        private void Record(Activity activity)
        {
            _values.Enqueue(activity.DisplayName ?? string.Empty);
            _values.Enqueue(activity.OperationName ?? string.Empty);
            foreach (var tag in activity.Tags)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var tag in activity.TagObjects)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var item in activity.Events)
            {
                _values.Enqueue(item.Name ?? string.Empty);
                foreach (var tag in item.Tags)
                {
                    _values.Enqueue(tag.Key + "=" + tag.Value);
                }
            }

            if (activity.StatusDescription is { } description)
            {
                _values.Enqueue(description);
            }
        }

        private void RecordMetric<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            _values.Enqueue(instrument.Name);
            _values.Enqueue(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            foreach (var tag in tags)
            {
                _values.Enqueue(tag.Key + "=" + tag.Value);
            }
        }

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }
    }
}
