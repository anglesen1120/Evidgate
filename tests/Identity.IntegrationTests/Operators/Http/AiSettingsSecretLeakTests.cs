using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A published provider key and its SHA-256 hex reach no database column, response, audit, outbox, log or telemetry.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsSecretLeakTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Synthetic_key_marker_and_sha256_hex_never_appear_in_responses_logs_or_telemetry()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        using var telemetry = new TelemetryCapture();
        var logs = new CapturingLoggerProvider();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler(), logs: logs));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var marker = AiSettingsDefaults.Marker("leak");
        var sha = AiSettingsDefaults.Sha256Hex(marker);
        var responses = new List<SettingsAnswer> { baseline };

        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            marker);
        published.Status.ShouldBe(HttpStatusCode.OK);
        responses.Add(published);
        var current = await AiSettingsHttp.ViewAiAsync(actor);
        responses.Add(current);
        responses.Add(await AiSettingsHttp.PutCapAsync(
            actor, AiSettingsHttp.CapEtag(current), AiSettingsDefaults.BaselineCapMicro - 1));
        responses.Add(await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "shadow", "leak scan", "leak-request-id"));
        (await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        responses.Add(await AiSettingsHttp.ViewAiAsync(actor));

        foreach (var response in responses)
        {
            response.Body.Contains(marker, StringComparison.Ordinal).ShouldBeFalse();
            response.Body.Contains(sha, StringComparison.OrdinalIgnoreCase).ShouldBeFalse();
        }

        var texts = logs.Entries.SelectMany(entry => entry.Texts).Concat(telemetry.Texts);
        texts.ShouldAllBe(text =>
            !text.Contains(marker, StringComparison.OrdinalIgnoreCase)
            && !text.Contains(sha, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Synthetic_key_marker_and_sha256_hex_are_absent_from_every_column_audit_and_outbox()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var marker = AiSettingsDefaults.Marker("leak");
        var sha = AiSettingsDefaults.Sha256Hex(marker);
        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            marker);
        published.Status.ShouldBe(HttpStatusCode.OK);

        (await SettingsScan.ScanForMarkerAsync(world.Database, marker)).ShouldBe(0);
        (await SettingsScan.ScanForMarkerAsync(world.Database, sha)).ShouldBe(0);
        (await SettingsScan.ScanForMarkerAsync(world.Database, sha.ToUpperInvariant())).ShouldBe(0);
        await AssertRawHashAbsentAsync(world.Database, sha);
        foreach (var value in new[] { marker, sha })
        {
            var counts = await SettingsScan.SuperuserCountsAsync(
                world.Database,
                """
                select
                  (select count(*) from public.platform_operator_audit a where to_jsonb(a)::text ilike @pattern),
                  (select count(*) from public.outbox o where to_jsonb(o)::text ilike @pattern)
                """,
                ("@pattern", "%" + value + "%"));
            counts.ShouldBe([0L, 0L]);
        }
    }

    [Fact]
    public async Task Refused_stale_and_rolled_back_candidate_keys_appear_nowhere()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        using var telemetry = new TelemetryCapture();
        var logs = new CapturingLoggerProvider();
        var wrong = AiSettingsDefaults.Marker("wrong");
        var slow = AiSettingsDefaults.Marker("slow");
        var stale = AiSettingsDefaults.Marker("stale");
        var rolledBack = AiSettingsDefaults.Marker("rolled-back");
        var handler = new FakeProviderHandler
        {
            // The provider echoes the key in its refusal, as a careless one might.
            Responder = async (call, _, cancellationToken) =>
            {
                if (call.Key == slow)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
                }

                return call.Key == wrong
                    ? FakeProviderHandler.Json(HttpStatusCode.Unauthorized, $$"""{"error":"{{call.Key}}"}""")
                    : FakeProviderHandler.DefaultResponse(call);
            },
        };
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler, logs: logs));
        var actor = await world.SignInOperatorAsync(host);
        var tag = AiSettingsHttp.SettingsEtag(await AiSettingsHttp.ViewAiAsync(actor));
        Task<SettingsAnswer> PublishAsync(string etag, string key) => AiSettingsHttp.PublishAiAsync(
            actor, etag, AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, key);
        var responses = new List<SettingsAnswer>();

        var refused = await PublishAsync(tag, wrong);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var timedOut = await PublishAsync(tag, slow);
        timedOut.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var outdated = await PublishAsync($"\"{Guid.CreateVersion7():D}\"", stale);
        outdated.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        await AiSettingsDb.InjectAiAuditFailureAsync(host);
        var failed = await PublishAsync(tag, rolledBack);
        ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
        await AiSettingsDb.RemoveAiAuditFailureAsync(host);
        var history = await SettingsApi.SendOperatorAsync(
            actor, HttpMethod.Get, AiSettingsDefaults.AiSettingsPath + "/history");
        history.Status.ShouldBe(HttpStatusCode.OK);
        responses.AddRange([refused, timedOut, outdated, failed, history, await AiSettingsHttp.ViewAiAsync(actor)]);

        var texts = logs.Entries.SelectMany(entry => entry.Texts).Concat(telemetry.Texts).ToArray();
        foreach (var key in new[] { wrong, slow, stale, rolledBack })
        {
            foreach (var value in new[] { key, AiSettingsDefaults.Sha256Hex(key) })
            {
                responses.ShouldAllBe(response => !response.Body.Contains(value, StringComparison.OrdinalIgnoreCase));
                texts.ShouldAllBe(text => !text.Contains(value, StringComparison.OrdinalIgnoreCase));
                (await SettingsScan.ScanForMarkerAsync(world.Database, value)).ShouldBe(0);
            }

            await AssertRawHashAbsentAsync(world.Database, AiSettingsDefaults.Sha256Hex(key));
        }
    }

    internal static async Task AssertRawHashAbsentAsync(DatabaseFixture database, string sha)
    {
        var rawHash = await SettingsScan.SuperuserCountsAsync(
            database,
            """
            select coalesce(sum(s.hits), 0)::bigint
              from (
                select (xpath('/row/c/text()', query_to_xml(
                    format('select count(*) as c from %I.%I where position(decode(%L, ''hex'') in %I) > 0',
                           c.table_schema, c.table_name, @hex, c.column_name),
                    false, false, '')))[1]::text::bigint as hits
                  from information_schema.columns c
                  join information_schema.tables t
                    on t.table_schema = c.table_schema and t.table_name = c.table_name
                 where c.table_schema = 'public'
                   and t.table_type = 'BASE TABLE'
                   and c.data_type = 'bytea'
              ) s
            """,
            ("@hex", sha));
        rawHash.ShouldBe([0L]);
    }
}
