using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ApiTokenBearerTests
{
    private Task ExpireTokenAsync(Guid tokenId) =>
        _fixture.ExecuteAsync(
            _database,
            $"""
            set session_replication_role = replica;
            update public.api_token
               set created_at = now() - interval '2 minutes', expires_at = now() - interval '1 minute'
             where id = '{tokenId:D}';
            set session_replication_role = origin;
            """);

    private static async Task RevokeTokenAsync(World world, Guid tokenId)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Delete, $"/v1/api-tokens/{tokenId:D}", world.Admin);
        answer.Status.ShouldBe(HttpStatusCode.NoContent, answer.ErrorMessage);
    }

    private Task<IReadOnlyList<string>> DenialRowsAsync(Guid orgId, Guid tokenId = default)
    {
        var filter = tokenId == default
            ? string.Empty
            : $" and actor_id = '{tokenId:D}' and object_id = '{tokenId:D}'";
        return _fixture.ColumnAsync<string>(
            _database,
            $"""
            select actor_type::text || '|' || actor_id::text || '|' || coalesce(object_type, '') || '|'
                   || coalesce(object_id, '') || '|' || coalesce(metadata->>'reason', '')
              from public.audit_log
             where org_id = '{orgId:D}' and action = 'api_token.use_denied'{filter}
             order by seq
            """);
    }

    /// <summary>A proven token's refusals spend the address's refused budget, so the audit chain stops growing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedTokenLoop_Answers429_AndAddsNoMoreRows(bool refusedByRoute)
    {
        const int permits = 3;
        await using var world = await StartAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Api:Ingress:AuthFailurePermits"] = "3",
            ["EVIDGATE:Api:Ingress:AddressWindowSeconds"] = "3600",
        });
        // Another project's route is refused before the handler; a missing permission is refused by the pipeline.
        var token = await CreateTokenAsync(world, [refusedByRoute ? RunRead : DecisionRead]);
        var path = $"/v1/projects/{(refusedByRoute ? world.OtherProject : world.Project):D}/runs";

        for (var attempt = 0; attempt < permits; attempt++)
        {
            (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.TooManyRequests);
        (await DenialRowsAsync(world.Org)).Count.ShouldBe(permits);
    }

    /// <summary>Only proven refusals audit: success, unknown prefix and wrong secret write nothing.</summary>
    [Fact]
    public async Task ProvenRefusals_WriteOneExactRow_SuccessUnknownAndWrongSecretWriteNone()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var token = await CreateTokenAsync(world, [RunRead]);

        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);
        (await DenialRowsAsync(world.Org)).ShouldBeEmpty();

        var unknown = $"evg_{Guid.NewGuid().ToString("N")[..12]}_{new string('Q', 43)}";
        var unknownAnswer = await GetAsTokenAsync(world, path, unknown);
        unknownAnswer.Status.ShouldBe(HttpStatusCode.Unauthorized);
        unknownAnswer.ErrorCode.ShouldBe("token_unknown");
        (await DenialRowsAsync(world.Org)).ShouldBeEmpty();

        var wrongSecret = await GetAsTokenAsync(world, path, $"evg_{token.Prefix}_{new string('v', 43)}");
        wrongSecret.Status.ShouldBe(HttpStatusCode.Unauthorized);
        wrongSecret.ErrorCode.ShouldBe("token_unknown");
        (await DenialRowsAsync(world.Org)).ShouldBeEmpty();

        var scope = await GetAsTokenAsync(world, $"/v1/projects/{world.OtherProject:D}/runs", token.Value);
        scope.Status.ShouldBe(HttpStatusCode.Forbidden);
        scope.ErrorCode.ShouldBe("token_scope_mismatch");
        var rows = await DenialRowsAsync(world.Org);
        rows.ShouldHaveSingleItem().ShouldBe(
            $"api_token|{token.Id:D}|api_token|{token.Id:D}|token_scope_mismatch");
    }

    /// <summary>A route rule refusal audits once with the code as reason; the same token's allowed read adds none.</summary>
    [Fact]
    public async Task RouteRuleRefusal_RecordsOneReasonRow_AndAllowedReadAddsNone()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var deniedToken = await CreateTokenAsync(world, [RunRead]);

        var denied = await GetAsTokenAsync(world, path, deniedToken.Value);
        denied.Status.ShouldBe(HttpStatusCode.OK, denied.ErrorMessage);
        var scope = await GetAsTokenAsync(world, $"/v1/projects/{world.OtherProject:D}/runs", deniedToken.Value);
        scope.Status.ShouldBe(HttpStatusCode.Forbidden);
        var rows = await DenialRowsAsync(world.Org, deniedToken.Id);
        rows.ShouldHaveSingleItem().ShouldBe(
            $"api_token|{deniedToken.Id:D}|api_token|{deniedToken.Id:D}|token_scope_mismatch");

        var positive = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, path, positive.Value)).Status.ShouldBe(HttpStatusCode.OK);
        (await DenialRowsAsync(world.Org, positive.Id)).ShouldBeEmpty();
        (await DenialRowsAsync(world.Org)).Count.ShouldBe(1);
    }

    /// <summary>A handler 403 for a token principal audits one <c>permission_denied</c> row.</summary>
    [Fact]
    public async Task HandlerPermissionDenial_RecordsOnePermissionDeniedRow()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var token = await CreateTokenAsync(world, [DecisionRead]);

        var refused = await GetAsTokenAsync(world, path, token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("permission_denied");

        var rows = await DenialRowsAsync(world.Org, token.Id);
        rows.ShouldHaveSingleItem().ShouldBe(
            $"api_token|{token.Id:D}|api_token|{token.Id:D}|permission_denied");
    }

    /// <summary>Twenty parallel first uses write the usage stamp once; a later request within 60 s writes again none.</summary>
    [Fact]
    public async Task LastUsedAt_ThrottlesToASingleWrite_UnderTwentyParallelCalls()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var token = await CreateTokenAsync(world, [RunRead]);
        (await _fixture.ScalarAsync<int>(_database, $"select version from public.api_token where id = '{token.Id:D}'"))
            .ShouldBe(1);
        (await _fixture.ScalarAsync<DateTime?>(_database, $"select last_used_at from public.api_token where id = '{token.Id:D}'"))
            .ShouldBeNull();

        var parallel = Enumerable.Range(0, 20).Select(_ => GetAsTokenAsync(world, path, token.Value)).ToArray();
        foreach (var answer in await Task.WhenAll(parallel))
        {
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        }

        (await _fixture.ScalarAsync<int>(_database, $"select version from public.api_token where id = '{token.Id:D}'"))
            .ShouldBe(2);
        var firstStamp = await _fixture.ScalarAsync<DateTime?>(
            _database, $"select last_used_at from public.api_token where id = '{token.Id:D}'");
        firstStamp.ShouldNotBeNull();

        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);
        (await _fixture.ScalarAsync<int>(_database, $"select version from public.api_token where id = '{token.Id:D}'"))
            .ShouldBe(2);
        (await _fixture.ScalarAsync<DateTime?>(
                _database, $"select last_used_at from public.api_token where id = '{token.Id:D}'"))
            .ShouldBe(firstStamp);
    }

    /// <summary>Revocation succeeds while a usage stamp has bumped the row version and takes effect on the next request.</summary>
    [Fact]
    public async Task Revocation_AfterUsageStamp_SucceedsAndTakesEffectNextRequest()
    {
        await using var world = await StartAsync();
        var path = $"/v1/projects/{world.Project:D}/runs";
        var token = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, path, token.Value)).Status.ShouldBe(HttpStatusCode.OK);
        (await _fixture.ScalarAsync<int>(_database, $"select version from public.api_token where id = '{token.Id:D}'"))
            .ShouldBe(2);

        await RevokeTokenAsync(world, token.Id);

        (await _fixture.ScalarAsync<DateTime?>(
                _database, $"select revoked_at from public.api_token where id = '{token.Id:D}'"))
            .ShouldNotBeNull();
        var refused = await GetAsTokenAsync(world, path, token.Value);
        refused.Status.ShouldBe(HttpStatusCode.Unauthorized);
        refused.ErrorCode.ShouldBe("token_revoked");
    }

    /// <summary>One accepted token request makes one resolver call and one scoped token read.</summary>
    [Fact]
    public async Task AcceptedRequest_MakesOneResolverCallAndOneScopedRead()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, [RunRead]);
        world.Api.Statements.Clear();

        var answer = await GetAsTokenAsync(world, $"/v1/projects/{world.Project:D}/runs", token.Value);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        var statements = world.Api.Statements.Snapshot();
        statements.Count(s => s.Contains("resolve_api_token", StringComparison.Ordinal)).ShouldBe(1);
        statements.Count(s => s.Contains("api_token_creator_disabled", StringComparison.Ordinal)).ShouldBe(1);
    }

    /// <summary>The counter sees each of the six documented outcome values exactly once.</summary>
    [Fact]
    public async Task Metric_ApiTokenAuthTotal_RecordsAllSixOutcomes()
    {
        await using var world = await StartAsync();
        using var probe = new TokenTelemetryProbe();
        var path = $"/v1/projects/{world.Project:D}/runs";

        var accepted = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, path, accepted.Value)).Status.ShouldBe(HttpStatusCode.OK);

        var unknown = $"evg_{Guid.NewGuid().ToString("N")[..12]}_{new string('Q', 43)}";
        (await GetAsTokenAsync(world, path, unknown)).ErrorCode.ShouldBe("token_unknown");

        var expired = await CreateTokenAsync(world, [RunRead]);
        await ExpireTokenAsync(expired.Id);
        (await GetAsTokenAsync(world, path, expired.Value)).ErrorCode.ShouldBe("token_expired");

        var revoked = await CreateTokenAsync(world, [RunRead]);
        await RevokeTokenAsync(world, revoked.Id);
        (await GetAsTokenAsync(world, path, revoked.Value)).ErrorCode.ShouldBe("token_revoked");

        var inactive = await CreateMemberTokenAsync(world);
        await _fixture.ExecuteAsync(
            _database,
            $"update public.membership set status = 'removed' where id = '{inactive.Membership:D}' and org_id = '{world.Org:D}'");
        (await GetAsTokenAsync(world, path, inactive.Token.Value)).ErrorCode.ShouldBe("token_revoked");

        var denied = await CreateTokenAsync(world, [RunRead]);
        (await GetAsTokenAsync(world, $"/v1/projects/{world.OtherProject:D}/runs", denied.Value))
            .ErrorCode.ShouldBe("token_scope_mismatch");

        foreach (var outcome in new[]
                 {
                     "accepted", "unknown", "expired", "revoked", "creator_inactive", "denied",
                 })
        {
            probe.OutcomeCount(outcome).ShouldBe(1, $"outcome {outcome}");
        }
    }

    /// <summary>The credential and its HMAC never appear in logs, spans, metric tags, problem bodies, list or audit.</summary>
    [Fact]
    public async Task CredentialSecrecy_NoTokenSecretOrHmac_InLogsTracesMetricsBodiesListOrAudit()
    {
        await using var world = await StartAsync();
        using var probe = new TokenTelemetryProbe();
        var logs = new CapturingLoggerProvider();
        await using var host = world.Api.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(logs);
                logging.SetMinimumLevel(LogLevel.Trace);
            }));
        using var client = host.CreateClient();

        var token = await CreateSecrecyTokenAsync(client, world);
        var (listText, bodies) = await DriveSecrecyRequestsAsync(client, world, token);
        var auditText = await DenialAuditTextAsync(world.Org);
        var logTexts = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        logTexts.ShouldNotBeEmpty();
        probe.Texts.ShouldNotBeEmpty();
        probe.SpanCount.ShouldBeGreaterThan(0);

        IReadOnlyList<string> haystacks = [listText, auditText, .. bodies, .. logTexts, .. probe.Texts];
        await AssertCredentialAbsentAsync(token, haystacks);
    }

    private static async Task<CreatedToken> CreateSecrecyTokenAsync(HttpClient client, World world)
    {
        var create = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.Admin,
            new
            {
                name = "secrecy",
                permissions = new[] { RunRead },
                expires_at = DateTimeOffset.UtcNow.AddDays(2),
            });
        create.Status.ShouldBe(HttpStatusCode.OK, create.ErrorMessage);
        return new CreatedToken(create.Id(), create.Text("token")!, create.Text("prefix")!);
    }

    private static async Task<(string ListText, string[] Bodies)> DriveSecrecyRequestsAsync(
        HttpClient client,
        World world,
        CreatedToken token)
    {
        var success = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/runs", Bearer(token.Value));
        success.Status.ShouldBe(HttpStatusCode.OK, success.ErrorMessage);
        var scope = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.OtherProject:D}/runs", Bearer(token.Value));
        scope.Status.ShouldBe(HttpStatusCode.Forbidden);
        var permission = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/api-tokens", Bearer(token.Value));
        permission.Status.ShouldBe(HttpStatusCode.Forbidden);
        var unknown = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.Project:D}/runs",
            Bearer($"evg_{Guid.NewGuid().ToString("N")[..12]}_{new string('Q', 43)}"));
        unknown.Status.ShouldBe(HttpStatusCode.Unauthorized);

        var list = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/api-tokens", world.Admin);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        var listText = list.Body.GetRawText();
        listText.ShouldContain(token.Prefix);

        var bodies = new[]
        {
            success.Body.GetRawText(), scope.Body.GetRawText(), permission.Body.GetRawText(), unknown.Body.GetRawText(),
        };
        bodies.ShouldAllBe(body => body.Length > 0);
        return (listText, bodies);
    }

    private Task<string> DenialAuditTextAsync(Guid orgId) =>
        _fixture.ScalarAsync<string>(
            _database,
            $"""
            select coalesce(string_agg(to_jsonb(a)::text, E'\n'), '')
              from public.audit_log a
             where a.org_id = '{orgId:D}' and a.action = 'api_token.use_denied'
            """);

    private async Task AssertCredentialAbsentAsync(CreatedToken token, IReadOnlyList<string> haystacks)
    {
        var secret = token.Value[(token.Value.LastIndexOf('_') + 1)..];
        secret.Length.ShouldBe(43);
        var hmacHex = await _fixture.ScalarAsync<string>(
            _database, $"select encode(token_hmac, 'hex') from public.api_token where id = '{token.Id:D}'");
        var hmacBase64 = await _fixture.ScalarAsync<string>(
            _database, $"select encode(token_hmac, 'base64') from public.api_token where id = '{token.Id:D}'");
        hmacHex.Length.ShouldBe(64);

        foreach (var sensitive in new[] { token.Value, secret, hmacHex, hmacBase64 })
        {
            foreach (var haystack in haystacks)
            {
                haystack.ShouldNotContain(sensitive);
            }
        }
    }

    private sealed class TokenTelemetryProbe : IDisposable
    {
        private readonly ConcurrentQueue<string> _outcomes = new();
        private readonly ConcurrentQueue<string> _texts = new();
        private readonly MeterListener _meters;
        private readonly ActivityListener _activities;
        private int _spans;

        internal TokenTelemetryProbe()
        {
            _meters = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                        && instrument.Name == EvidgateTelemetry.ApiTokenAuthMetricName)
                    {
                        listener.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                var pairs = tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}").ToArray();
                _texts.Enqueue($"{instrument.Name}|{value}|{string.Join(';', pairs)}");
                foreach (var pair in tags)
                {
                    if (pair.Key == "outcome")
                    {
                        _outcomes.Enqueue(pair.Value?.ToString() ?? string.Empty);
                    }
                }
            });
            _meters.Start();

            _activities = new ActivityListener
            {
                ShouldListenTo = source => source.Name == EvidgateTelemetry.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    _ = Interlocked.Increment(ref _spans);
                    var line = $"{activity.DisplayName} {string.Join(' ', activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))}";
                    _texts.Enqueue(line);
                },
            };
            ActivitySource.AddActivityListener(_activities);
        }

        internal int SpanCount => Volatile.Read(ref _spans);

        internal string[] Texts => [.. _texts];

        internal long OutcomeCount(string outcome) => _outcomes.Count(item => item == outcome);

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }
    }
}
