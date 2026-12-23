using System.Net;
using System.Text;
using System.Text.Json;
using Npgsql;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The operator switch route: versions, audit rows, refusals and gateway/admission effects.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsSwitchTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task First_write_uses_zero_etag_and_writes_system_and_console_audits()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        AiSettingsHttp.SystemSwitch(baseline).GetProperty("etag").GetString().ShouldBe("\"0\"");
        var operatorId = await host.OperatorIdAsync(actor.Subject);
        var requestId = "ai-switch-" + Guid.CreateVersion7().ToString("N");

        var written = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "shadow", "first write", requestId);

        written.Status.ShouldBe(HttpStatusCode.OK);
        written.ETag.ShouldBe("\"1\"");
        written.Json.GetProperty("scope").GetString().ShouldBe("system");
        written.Json.GetProperty("mode").GetString().ShouldBe("shadow");
        written.Json.GetProperty("reason").GetString().ShouldBe("first write");
        written.Json.GetProperty("set_by").GetGuid().ShouldBe(operatorId);
        written.Json.GetProperty("version").GetInt32().ShouldBe(1);
        written.Json.GetProperty("project_id").ValueKind.ShouldBe(JsonValueKind.Null);
        var view = await AiSettingsHttp.ViewAiAsync(actor);
        var current = AiSettingsHttp.SystemSwitch(view);
        current.GetProperty("mode").GetString().ShouldBe("shadow");
        current.GetProperty("reason").GetString().ShouldBe("first write");
        current.GetProperty("version").GetInt32().ShouldBe(1);
        current.GetProperty("etag").GetString().ShouldBe("\"1\"");
        var rows = await AiSettingsDb.SwitchAuditRowsAsync(world.Database, operatorId);
        rows.Length.ShouldBe(2);
        var systemRow = rows.Single(row => row.Action == "healing.switch.system_set");
        systemRow.NewMode.ShouldBe("shadow");
        systemRow.Version.ShouldBe(1);
        var consoleRow = rows.Single(row => row.Action == "healing.switch.console_set");
        consoleRow.RequestId.ShouldBe(requestId);
        consoleRow.OldMode.ShouldBeNull();
        consoleRow.NewMode.ShouldBe("shadow");
        consoleRow.Version.ShouldBe(1);

        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var stale = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "disabled", "stale", "stale-zero");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
    }

    [Fact]
    public async Task Psql_switch_change_advances_version_and_stale_http_version_is_refused()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var first = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "shadow", "initial");
        first.Status.ShouldBe(HttpStatusCode.OK);
        var operatorId = await host.OperatorIdAsync(actor.Subject);
        await host.ExecuteSuperuserSqlAsync(
            """
            set role evidgate_platform_operator;
            select evidgate.healing_switch_set_system('disabled', 'psql change', @set_by);
            reset role;
            """,
            ("set_by", operatorId));

        var afterPsql = await AiSettingsHttp.ViewAiAsync(actor);
        var current = AiSettingsHttp.SystemSwitch(afterPsql);
        current.GetProperty("mode").GetString().ShouldBe("disabled");
        current.GetProperty("reason").GetString().ShouldBe("psql change");
        current.GetProperty("version").GetInt32().ShouldBe(2);
        current.GetProperty("etag").GetString().ShouldBe("\"2\"");
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var stale = await AiSettingsHttp.SwitchAsync(actor, "\"1\"", "shadow", "stale-after-psql");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);

        var restored = await AiSettingsHttp.SwitchAsync(actor, "\"2\"", "shadow", "restored", "restore");

        restored.Status.ShouldBe(HttpStatusCode.OK);
        restored.ETag.ShouldBe("\"3\"");
        restored.Json.GetProperty("mode").GetString().ShouldBe("shadow");
        restored.Json.GetProperty("version").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task Switch_write_while_the_system_row_is_locked_answers_503_audit_busy_and_changes_nothing()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        var first = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "shadow", "initial");
        first.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);

        var token = TestContext.Current.CancellationToken;
        await using var holder = new NpgsqlConnection(world.Database.OwnerConnectionString);
        await holder.OpenAsync(token);
        await using var tx = await holder.BeginTransactionAsync(token);
        await using (var lockRow = new NpgsqlCommand(
            "select id from public.healing_switch where scope = 'system' for update", holder, tx))
        {
            (await lockRow.ExecuteScalarAsync(token)).ShouldNotBeNull();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, AiSettingsDefaults.SwitchPath);
        request.Headers.TryAddWithoutValidation("Cookie", actor.Signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", actor.Signed.XsrfToken);
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        request.Content = new StringContent(
            """{"mode":"disabled","reason":"busy"}""", Encoding.UTF8, "application/json");
        using var response = await actor.Client.SendAsync(request, token);

        ((int)response.StatusCode).ShouldBe(503);
        response.Headers.RetryAfter.ShouldNotBeNull().Delta.ShouldBe(TimeSpan.FromSeconds(1));
        await tx.RollbackAsync(token);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        var current = AiSettingsHttp.SystemSwitch(await AiSettingsHttp.ViewAiAsync(actor));
        current.GetProperty("mode").GetString().ShouldBe("shadow");
        current.GetProperty("version").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Switch_rejects_missing_etag_bad_mode_missing_session_and_missing_antiforgery()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var keyChecks = handler.KeyChecks.Count;

        var missing = await AiSettingsHttp.SwitchAsync(actor, null, "shadow", "missing");
        ((int)missing.Status).ShouldBe(428);
        var badMode = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "unavailable", "bad-mode");
        badMode.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badMode.ErrorCode.ShouldBe("invalid_switch_mode");
        using var anonymous = host.CreateOperatorClient();
        var noSession = await SettingsApi.SendRawAsync(
            anonymous,
            HttpMethod.Post,
            AiSettingsDefaults.SwitchPath,
            request => request.Headers.Add("Origin", OperatorHttpTestHost.Origin),
            """{"mode":"shadow","reason":"no session"}""",
            "\"0\"");
        noSession.Status.ShouldBe(HttpStatusCode.Unauthorized);
        var noProof = await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "shadow", "no proof", proof: false);
        noProof.Status.ShouldBe(HttpStatusCode.Forbidden);

        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        handler.KeyChecks.Count.ShouldBe(keyChecks);
    }

    [Fact]
    public async Task Disabled_switch_refuses_gateway_calls_and_key_validation_on_both_hosts()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handlerA = new FakeProviderHandler();
        var handlerB = new FakeProviderHandler();
        var envKey = AiSettingsDefaults.Marker("env");
        var hostA = world.NewHost(AiSettingsDefaults.HostConfig(handlerA, AiSettingsDefaults.Config(envKey)));
        var hostB = world.NewHost(AiSettingsDefaults.HostConfig(
            handlerB, AiSettingsDefaults.Config(envKey), listen: false, poll: TimeSpan.FromHours(1)));
        var actorA = await world.SignInOperatorAsync(hostA);
        var actorB = await world.SignInOperatorAsync(hostB);
        var tenant = await AiSettingsGateway.SeedTenantAsync(hostA);
        var baseline = await AiSettingsHttp.ViewAiAsync(actorA);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var firstKey = AiSettingsDefaults.Marker("first");
        var published = await AiSettingsHttp.PublishAiAsync(
            actorA,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            firstKey);
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await AiSettingsGateway.InvokeAdmittedAsync(hostA, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        (await AiSettingsGateway.InvokeAdmittedAsync(hostB, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        var current = await AiSettingsHttp.ViewAiAsync(actorA);
        var disabled = await AiSettingsHttp.SwitchAsync(actorA, "\"0\"", "disabled", "maintenance");
        disabled.Status.ShouldBe(HttpStatusCode.OK);

        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var callsA = handlerA.GatewayCalls.Count;
        var callsB = handlerB.GatewayCalls.Count;
        (await AiSettingsGateway.CheckAccessAsync(hostA, tenant)).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        (await AiSettingsGateway.InvokeAsync(hostA, tenant, AiSettingsDefaults.NewSmall))
            .Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        (await AiSettingsGateway.CheckAccessAsync(hostB, tenant)).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        (await AiSettingsGateway.InvokeAsync(hostB, tenant, AiSettingsDefaults.NewSmall))
            .Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        handlerA.GatewayCalls.Count.ShouldBe(callsA);
        handlerB.GatewayCalls.Count.ShouldBe(callsB);

        var candidate = AiSettingsDefaults.Marker("disabled");
        var keyChecksA = handlerA.KeyChecks.Count;
        var keyChecksB = handlerB.KeyChecks.Count;
        var refusedA = await AiSettingsHttp.PublishAiAsync(
            actorA, AiSettingsHttp.SettingsEtag(current), AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, candidate);
        var refusedB = await AiSettingsHttp.PublishAiAsync(
            actorB, AiSettingsHttp.SettingsEtag(current), AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, candidate);
        foreach (var refused in new[] { refusedA, refusedB })
        {
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            refused.ErrorCode.ShouldBe("settings_check_failed");
            AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/provider_key");
            AiSettingsHttp.ProblemReason(refused).ShouldBe("healing_disabled");
        }
        handlerA.KeyChecks.Count.ShouldBe(keyChecksA);
        handlerB.KeyChecks.Count.ShouldBe(keyChecksB);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("project")]
    public async Task Restored_system_switch_still_refuses_a_narrower_switch_restriction(string scope)
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var key = AiSettingsDefaults.Marker("project");
        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            key);
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await AiSettingsHttp.SwitchAsync(actor, "\"0\"", "disabled", "maintenance"))
            .Status.ShouldBe(HttpStatusCode.OK);
        (await AiSettingsHttp.SwitchAsync(actor, "\"1\"", "shadow", "restored"))
            .Status.ShouldBe(HttpStatusCode.OK);
        var operatorId = await host.OperatorIdAsync(actor.Subject);
        await host.ExecuteOwnerSqlAsync(
            """
            begin;
            select set_config('evidgate.org_id', @org_text, true);
            select set_config('evidgate.project_id', @project_text, true);
            insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
            values (@id, @scope, @org, case when @scope = 'project' then @project end, 'disabled',
                    'narrower restriction', @set_by, now());
            commit;
            """,
            ("id", Guid.CreateVersion7()),
            ("scope", scope),
            ("org", tenant.OrgId),
            ("project", tenant.ProjectId),
            ("org_text", tenant.OrgId.ToString("D")),
            ("project_text", tenant.ProjectId.ToString("D")),
            ("set_by", operatorId));

        (await AiSettingsGateway.CheckAccessAsync(host, tenant)).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        var calls = handler.GatewayCalls.Count;
        var reply = await AiSettingsGateway.InvokeAsync(host, tenant, AiSettingsDefaults.NewSmall);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        handler.GatewayCalls.Count.ShouldBe(calls);
        AiSettingsHttp.SystemSwitch(await AiSettingsHttp.ViewAiAsync(actor))
            .GetProperty("mode").GetString().ShouldBe("shadow");
    }
}
