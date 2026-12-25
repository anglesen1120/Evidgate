using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Agents.AgentRotationCalls;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// A rotate is keyed by <c>Idempotency-Key</c>: the first answer carries the new private key exactly once, a retry
/// replays the same new identity without the bundle, and no store, audit row, list, log line or trace holds the key.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentKeyRotationIdempotencyTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task FirstRotate_ReturnsBundleOnce_ReplayDropsBundle_AndStoresLogsAuditsAndListHoldNoKey()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        var logs = new CapturingLoggerProvider();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock, logs);
        using var client = host.CreateClient();
        const string IdempotencyKey = "rotate-idempotent-key-1";

        var spans = new ConcurrentQueue<(string? Path, string Text)>();
        using var listener = CaptureSpans(spans);

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "idem agent", cancellationToken: Token);
        var first = await RotateRawAsync(client, created.Id, 30, IdempotencyKey, bearer: null, Token);
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        first.NoStore.ShouldBeTrue("the first answer carries a private key and is never cached");

        var (newId, pem) = ReadFirstAnswer(first.Body, created.Id);
        var slice = AgentTestHarness.KeySlice(pem);
        first.Body.ShouldContain(slice, Case.Sensitive, "the first answer is the one place the new private key appears");

        var replay = await RotateRawAsync(client, created.Id, 30, IdempotencyKey, bearer: null, Token);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.Body);
        replay.NoStore.ShouldBeTrue();
        using (var document = JsonDocument.Parse(replay.Body))
        {
            document.RootElement.GetProperty("id").GetGuid().ShouldBe(newId, "the replay names the same new identity");
            document.RootElement.GetProperty("rotated_from_id").GetGuid().ShouldBe(created.Id);
            document.RootElement.TryGetProperty("bundle", out _).ShouldBeFalse("the bundle is answered once and never replayed");
        }

        replay.Body.ShouldNotContain(slice);
        replay.Body.ShouldNotContain("PRIVATE KEY", Case.Sensitive);

        var conflict = await RotateRawAsync(client, created.Id, 60, IdempotencyKey, bearer: null, Token);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        CodeOf(conflict.Body).ShouldBe(ApiErrorCode.IdempotencyConflict);

        await AssertStoreAndAuditHoldNoKeyAsync(org, IdempotencyKey, newId, slice);
        await AssertListAndLogsHoldNoKeyAsync(client, org, logs, slice);
        await AssertTracesHoldNoKeyAsync(spans, slice);

        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        var minted = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(key, newId, clock.GetUtcNow()), Token);
        minted.PoolId.ShouldBe(pool);
    }

    private static ActivityListener CaptureSpans(ConcurrentQueue<(string? Path, string Text)> spans)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spans.Enqueue((activity.GetTagItem("url.path") as string, SpanText(activity))),
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static (Guid NewId, string Pem) ReadFirstAnswer(string body, Guid sourceId)
    {
        using var document = JsonDocument.Parse(body);
        var newId = document.RootElement.GetProperty("id").GetGuid();
        newId.ShouldNotBe(sourceId);
        document.RootElement.GetProperty("rotated_from_id").GetGuid().ShouldBe(sourceId);
        document.RootElement.GetProperty("rotation_ends_at").GetDateTimeOffset()
            .ShouldBe(AgentTestHarness.FixedNow.AddMinutes(30));
        return (newId, document.RootElement.GetProperty("bundle").GetProperty("private_key").GetString()!);
    }

    private async Task AssertStoreAndAuditHoldNoKeyAsync(Guid org, string idempotencyKey, Guid newId, string slice)
    {
        var stored = await AgentTestHarness.ScalarAsync<string>(
            Fixture,
            "select response_body::text from public.idempotency_record where org_id = @org and key = @key",
            Token, ("org", org), ("key", idempotencyKey));
        stored.ShouldNotBeNullOrWhiteSpace("the key completed a store record");
        stored.ShouldNotContain(slice, Case.Sensitive);
        stored.ShouldNotContain("PRIVATE KEY", Case.Sensitive);
        stored.Contains("Bundle", StringComparison.OrdinalIgnoreCase).ShouldBeFalse("the stored result has no bundle member");

        var audits = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.audit_log where org_id = @org and action = 'service_identity.rotate'",
            Token, ("org", org));
        audits.ShouldBe(1, "the replay and the conflict wrote no second audit row");
        var auditMeta = await AgentTestHarness.ScalarAsync<string>(
            Fixture,
            """
            select metadata ->> 'rotated_to_id' from public.audit_log
             where org_id = @org and action = 'service_identity.rotate'
            """,
            Token, ("org", org));
        auditMeta.ShouldBe(newId.ToString("D"));
        var auditLeak = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            """
            select count(*) from public.audit_log
             where org_id = @org and (metadata::text like '%' || @slice || '%' or actor_id::text like '%' || @slice || '%')
            """,
            Token, ("org", org), ("slice", slice));
        auditLeak.ShouldBe(0);
    }

    private static async Task AssertListAndLogsHoldNoKeyAsync(
        HttpClient client, Guid org, CapturingLoggerProvider logs, string slice)
    {
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=50", cancellationToken: Token);
        var listBody = await list.Content.ReadAsStringAsync(Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listBody);
        listBody.ShouldNotContain(slice);
        listBody.ShouldNotContain("PRIVATE KEY", Case.Sensitive);
        logs.Entries.SelectMany(entry => entry.Texts)
            .Any(text => text.Contains(slice, StringComparison.Ordinal)
                || text.Contains("BEGIN " + "PRIVATE KEY", StringComparison.Ordinal))
            .ShouldBeFalse("no log line may carry the private key");
    }

    private static async Task AssertTracesHoldNoKeyAsync(
        ConcurrentQueue<(string? Path, string Text)> spans, string slice)
    {
        // A server span stops after its response is flushed, so wait for the rotate spans before reading them.
        for (var deadline = DateTime.UtcNow.AddSeconds(10);
             spans.Count(span => span.Path?.EndsWith("/rotate", StringComparison.Ordinal) == true) < 3
             && DateTime.UtcNow < deadline;)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), Token);
        }

        spans.ShouldContain(span => span.Path != null && span.Path.EndsWith("/rotate", StringComparison.Ordinal));
        spans.ShouldNotContain(
            span => span.Text.Contains(slice, StringComparison.Ordinal)
                || span.Text.Contains("PRIVATE KEY", StringComparison.Ordinal),
            "no trace may carry the private key");
    }

    private static string SpanText(Activity activity) => string.Join(
        '\n',
        activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}")
            .Concat(activity.Events.SelectMany(item => item.Tags.Select(tag => $"{item.Name}:{tag.Key}={tag.Value}")))
            .Concat(activity.Baggage.Select(item => $"{item.Key}={item.Value}"))
            .Append(activity.DisplayName)
            .Append(activity.StatusDescription ?? string.Empty));

    [Fact]
    public async Task RefusedRotate_DoesNotCompleteItsKey_SoTheSameKeyCanRetryOnceTheBodyIsValid()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();
        const string IdempotencyKey = "rotate-retry-after-refusal";

        var identityId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-1),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);

        var refused = await RotateRawAsync(client, identityId, -1, IdempotencyKey, bearer: null, Token);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        CodeOf(refused.Body).ShouldBe(ApiErrorCode.RequestInvalid);

        var (rotated, _) = await RotateOkAsync(client, identityId, 60, IdempotencyKey, Token);
        rotated.RotatedFromId.ShouldBe(identityId);
        (await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.service_identity where org_id = @org",
            Token, ("org", org))).ShouldBe(2);
        (await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.audit_log where org_id = @org and action = 'service_identity.rotate'",
            Token, ("org", org))).ShouldBe(1);
    }
}
