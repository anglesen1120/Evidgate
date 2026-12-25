using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The finished heartbeat's optional reason: one closed code, stored once with the state, answered again on a
/// repeat and named in the audit entry; any other shape is 422 and writes nothing.
/// </summary>
public sealed partial class JobHeartbeatTests
{
    private const string Probe = "probe-not-a-code-7f3a";

    [Theory]
    [InlineData("completed")]
    [InlineData("tests_failed")]
    [InlineData("jobspec_invalid")]
    [InlineData("secret_unavailable")]
    [InlineData("setup_failed")]
    [InlineData("limit_reached")]
    [InlineData("artifact_policy")]
    [InlineData("runner_error")]
    public async Task Heartbeat_FinishedWithReason_StoresOneCodeAndAnswersIt(string reason)
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        var answer = await world.BeatRawAsync(
            held.Agent, held.JobId, ReasonBody(held, "finished", reason));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("state").GetString().ShouldBe("finished");
        answer.Body.GetProperty("reason").GetString().ShouldBe(reason);
        (await world.FinishReasonAsync(held.JobId)).ShouldBe(reason);
        (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
        (await world.LeasesAsync(held.JobId)).ShouldHaveSingleItem().Outcome.ShouldBe("completed");
        (await world.AuditAsync("job.finish", held.JobId)).ShouldBe(1);
        var metadata = await world.ScalarAsync<string>(
            $"select metadata::text from public.audit_log where action = 'job.finish' and object_id = '{held.JobId:D}'");
        using var document = JsonDocument.Parse(metadata);
        document.RootElement.GetProperty("reason").GetString().ShouldBe(reason);
    }

    [Fact]
    public async Task Heartbeat_ReasonWithoutFinishedOrUnknownOrMisshapen_Is422OnReasonAndChangesNothing()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var before = await world.SnapshotAsync(held.JobId);
        var invalid = new (string Label, string Json)[]
        {
            ("running with a reason", ReasonBody(held, "running", "completed")),
            ("no status with a reason",
                $$"""{"lease_id":"{{held.LeaseId:D}}","epoch":{{held.Epoch}},"reason":"tests_failed"}"""),
            ("unknown code", ReasonBody(held, "finished", Probe)),
            ("empty code", ReasonBody(held, "finished", string.Empty)),
            ("reason null",
                $$"""{"lease_id":"{{held.LeaseId:D}}","epoch":{{held.Epoch}},"status":"finished","reason":null}"""),
            ("reason not a string",
                $$"""{"lease_id":"{{held.LeaseId:D}}","epoch":{{held.Epoch}},"status":"finished","reason":7}"""),
        };
        foreach (var (label, json) in invalid)
        {
            var answer = await world.BeatRawAsync(held.Agent, held.JobId, json);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, label);
            answer.ErrorCode.ShouldBe("request_invalid", label);
            var detail = ReasonDetails(answer).ShouldHaveSingleItem(label);
            detail.GetProperty("path").GetString().ShouldBe("/reason", label);
            detail.GetProperty("reason").GetString().ShouldBe("invalid_value", label);
            (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
        }

        (await world.CountAsync(
            $"select count(*) from public.audit_log where metadata::text like '%{Probe}%'")).ShouldBe(0,
            "agent text that was refused never reaches an audit row");
        (await world.CountAsync(
            $"select count(*) from public.job where finish_reason = '{Probe}'")).ShouldBe(0);

        var control = await world.BeatRawAsync(held.Agent, held.JobId, ReasonBody(held, "finished", "completed"));
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);
        control.Body.GetProperty("reason").GetString().ShouldBe("completed");
        (await world.FinishReasonAsync(held.JobId)).ShouldBe("completed");
    }

    [Fact]
    public async Task Heartbeat_FinishedRepeatedWithAnotherReason_KeepsFirstAndAnswersStored()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var first = await world.BeatRawAsync(held.Agent, held.JobId, ReasonBody(held, "finished", "completed"));
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var afterFirst = await world.SnapshotAsync(held.JobId);

        var other = await world.BeatRawAsync(held.Agent, held.JobId, ReasonBody(held, "finished", "tests_failed"));
        var bare = await world.BeatRawAsync(
            held.Agent, held.JobId, $$"""{"lease_id":"{{held.LeaseId:D}}","epoch":{{held.Epoch}},"status":"finished"}""");

        other.Status.ShouldBe(HttpStatusCode.OK, other.ErrorMessage);
        other.Body.GetProperty("reason").GetString().ShouldBe("completed", "a repeat answers the stored reason");
        bare.Status.ShouldBe(HttpStatusCode.OK, bare.ErrorMessage);
        bare.Body.GetProperty("reason").GetString().ShouldBe("completed");
        (await world.FinishReasonAsync(held.JobId)).ShouldBe("completed");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(afterFirst);
    }

    [Fact]
    public async Task Heartbeat_FinishedWithoutReason_StoresNoneAndOmitsTheMember()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        var answer = await world.BeatAsync(held, "finished");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.TryGetProperty("reason", out _).ShouldBeFalse("no reason was given, so the member is omitted");
        (await world.FinishReasonAsync(held.JobId)).ShouldBe(string.Empty);
        (await world.CountAsync(
            $"""
             select count(*) from public.audit_log
              where action = 'job.finish' and object_id = '{held.JobId:D}' and metadata ? 'reason'
             """)).ShouldBe(0);
    }

    [Fact]
    public async Task Heartbeat_FinishedWithReason_AuditHoldsTheClosedCodeOnly()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();

        var answer = await world.BeatRawAsync(held.Agent, held.JobId, ReasonBody(held, "finished", "secret_unavailable"));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        (await world.AuditAsync("job.finish", held.JobId)).ShouldBe(1);
        var keys = await world.ScalarAsync<string>(
            $"""
             select (select string_agg(k, ',' order by k) from jsonb_object_keys(metadata) k)
               from public.audit_log where action = 'job.finish' and object_id = '{held.JobId:D}'
             """);
        keys.ShouldBe("epoch,reason,run_id,state", "the entry names the code and no free text");
        var reason = await world.ScalarAsync<string>(
            $"select metadata->>'reason' from public.audit_log where action = 'job.finish' and object_id = '{held.JobId:D}'");
        reason.ShouldBe("secret_unavailable");
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public async Task Heartbeat_FinishedReasonBodyAtByteCap_AcceptedAt1024AndRefusedAt1025(int bytes, bool accepted)
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var before = await world.SnapshotAsync(held.JobId);
        var json = ReasonBody(held, "finished", "completed");
        json += new string(' ', bytes - json.Length);
        System.Text.Encoding.UTF8.GetByteCount(json).ShouldBe(bytes);

        var answer = await world.BeatRawAsync(held.Agent, held.JobId, json);

        if (accepted)
        {
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            answer.Body.GetProperty("reason").GetString().ShouldBe("completed");
            (await world.FinishReasonAsync(held.JobId)).ShouldBe("completed");
            (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
        }
        else
        {
            answer.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("payload_too_large");
            (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
        }
    }

    private static string ReasonBody(HeldJob held, string status, string reason) =>
        $$"""{"lease_id":"{{held.LeaseId:D}}","epoch":{{held.Epoch}},"status":"{{status}}","reason":"{{reason}}"}""";

    private static List<JsonElement> ReasonDetails(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()];
}
