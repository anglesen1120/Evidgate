using System.Net;
using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task StabilityRoutes_ForeignOrgProjectAndOtherProject_AnswerSame404AsAbsentIds()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        await using var foreign = await StartStabilityWorldAsync(reader);
        var own = await SeedStabilityScriptAsync(world, "own-route");
        var foreignScript = await SeedStabilityScriptAsync(foreign, "foreign-route");
        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("stab-other"));
        var unknownProject = Guid.CreateVersion7();
        var unknownScript = Guid.CreateVersion7();
        var routes = new (string Route, object Body, string? IfMatch)[]
        {
            ("stability-check", new { }, null),
            ("activate", new { }, "\"1\""),
            ("retire", new { reason = "superseded" }, null),
        };

        foreach (var (route, body, ifMatch) in routes)
        {
            var foreignScriptAnswer = await PostStabilityAsync(
                world, foreignScript.ScriptId, route, body, NewKey(), ifMatch);
            var unknownAnswer = await PostStabilityAsync(world, unknownScript, route, body, NewKey(), ifMatch);
            foreignScriptAnswer.Status.ShouldBe(HttpStatusCode.NotFound, route);
            ShouldBeSameRefusal(foreignScriptAnswer, unknownAnswer);

            var foreignProjectAnswer = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{foreign.Project:D}/generated-scripts/{foreignScript.ScriptId:D}/{route}",
                world.As, body, NewKey(), ifMatch);
            var unknownProjectAnswer = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{unknownProject:D}/generated-scripts/{own.ScriptId:D}/{route}",
                world.As, body, NewKey(), ifMatch);
            foreignProjectAnswer.Status.ShouldBe(HttpStatusCode.NotFound, route);
            ShouldBeSameRefusal(foreignProjectAnswer, unknownProjectAnswer);

            var otherProjectAnswer = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{otherProject:D}/generated-scripts/{own.ScriptId:D}/{route}",
                world.As, body, NewKey(), ifMatch);
            var absentInOtherAnswer = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{otherProject:D}/generated-scripts/{unknownScript:D}/{route}",
                world.As, body, NewKey(), ifMatch);
            otherProjectAnswer.Status.ShouldBe(HttpStatusCode.NotFound, route);
            ShouldBeSameRefusal(otherProjectAnswer, absentInOtherAnswer);
        }

        (await ScriptStateAsync(world, own.ScriptId)).ShouldBe("draft");
        (await ScriptStateAsync(foreign, foreignScript.ScriptId)).ShouldBe("draft");
        (await StabilityPendingCountAsync(world, own.ScriptId)).ShouldBe(0);
        (await StabilityEvidenceCountAsync(world, own.ScriptId)).ShouldBe(0);
        (await AuditRowsTextAsync(world, "authoring.script.stability", "authoring.script.activate", "authoring.script.retire"))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task StabilityRoutes_ReadOnlyMemberProjectApiTokenAndProducer_AreForbiddenBeforeAnyWrite()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "access");
        await SetScriptStateAsync(world, script.ScriptId, "active");
        await SetScriptStateAsync(world, script.ScriptId, "flaky");

        var viewerUser = await AddMemberAsync(world, "viewer");
        var viewer = TenancyApiFactory.Resolved(user: viewerUser, orgHeader: world.Org);
        var token = await CreateTokenAsync(world, ["script:generate", "authoring:read"]);
        var producer = await ProducerBearerAsync(world);
        var callers = new (Action<HttpRequestHeaders> Headers, string Code)[]
        {
            (viewer, "forbidden"),
            (Bearer(token.Value), "permission_denied"),
            (producer, "forbidden"),
        };

        foreach (var (headers, code) in callers)
        {
            var check = await StabilityCheckAsync(world, script.ScriptId, caller: headers);
            check.Status.ShouldBe(HttpStatusCode.Forbidden);
            check.ErrorCode.ShouldBe(code);
            var activate = await ActivateScriptAsync(world, script.ScriptId, ifMatch: "\"3\"", caller: headers);
            activate.Status.ShouldBe(HttpStatusCode.Forbidden);
            activate.ErrorCode.ShouldBe(code);
            var retire = await RetireScriptRequestAsync(world, script.ScriptId, caller: headers);
            retire.Status.ShouldBe(HttpStatusCode.Forbidden);
            retire.ErrorCode.ShouldBe(code);
        }

        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await AuditRowsTextAsync(world, "authoring.script.stability", "authoring.script.activate", "authoring.script.retire"))
            .ShouldBeEmpty();
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(0);

        var control = await StabilityCheckAsync(world, script.ScriptId);
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);
        (await AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(1);
    }

    [Fact]
    public async Task StabilityRoutes_AuditAndErrorBodies_ContainNoTitleStepLocatorOrFileName()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var env = await SeedStabilityEnvAsync(world, LeakTitle, LeakStepsJson, LeakFile);
        var script = await ApproveStabilityScriptAsync(world, env, "leak", LeakLocator);
        await AssertCanariesStoredAsync(world, env);

        var responses = await LeakRefusalsAsync(world, script);
        responses.AddRange(await LeakSuccessesAsync(world, script, reader));
        var audit = await AuditRowsTextAsync(
            world, "authoring.script.stability", "authoring.script.activate", "authoring.script.retire");
        audit.ShouldContain("authoring.script.activate");
        (await AuditCountAsync(world, "authoring.script.retire", script.ScriptId)).ShouldBe(1);

        foreach (var text in responses.Select(ErrorBodyText).Append(audit))
        {
            foreach (var canary in new[] { LeakTitle, LeakStep, LeakLocator, LeakFile })
            {
                text.ShouldNotContain(canary);
            }
        }
    }

    [Fact]
    public async Task StabilityRoutes_LogsAndTelemetry_ContainNoTitleStepLocatorOrFileName()
    {
        var logs = new CapturingLoggerProvider();
        var reader = new StabilityFactsReader();
        await using var world = await StartAsync(services =>
        {
            services.RemoveAll<IScriptRunFactsReader>();
            services.AddSingleton<IScriptRunFactsReader>(reader);
            services.AddLogging(logging => logging.AddProvider(logs));
        });
        var env = await SeedStabilityEnvAsync(world, LeakTitle, LeakStepsJson, LeakFile);
        var script = await ApproveStabilityScriptAsync(world, env, "leak-observability", LeakLocator);

        using var telemetry = new TelemetryCapture();
        var responses = await LeakRefusalsAsync(world, script);
        responses.AddRange(await LeakSuccessesAsync(world, script, reader));

        var seen = telemetry.Values;
        var logged = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        seen.ShouldContain("CheckScriptStabilityCommand", "the telemetry capture is the positive control");
        seen.ShouldContain(EvidgateTelemetry.ScriptStabilityMetricName);
        logs.Entries.ShouldNotBeEmpty("the log capture is the positive control for the leak assertions");
        foreach (var text in seen.Concat(logged))
        {
            foreach (var canary in new[] { LeakTitle, LeakStep, LeakLocator, LeakFile })
            {
                text.ShouldNotContain(canary);
            }
        }
    }

    private async Task AssertCanariesStoredAsync(World world, StabilityEnv env)
    {
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select title from public.manual_test_case where id = '{env.ManualCaseId:D}'"))
            .ShouldBe(LeakTitle);
        (await _fixture.ScalarAsync<string>(
            world.Database,
            $"select file_path from public.test_revision where id = '{env.CaseRevisionId:D}'")).ShouldBe(LeakFile);
    }

    private static async Task<List<ApiAnswer>> LeakRefusalsAsync(World world, StabilityScript script)
    {
        var responses = new List<ApiAnswer>();
        var insufficient = await ActivateScriptAsync(world, script.ScriptId);
        AssertInsufficient(insufficient, "green_runs_missing", 0);
        responses.Add(insufficient);
        var draftRetire = await RetireScriptRequestAsync(world, script.ScriptId);
        draftRetire.Status.ShouldBe(HttpStatusCode.Conflict);
        responses.Add(draftRetire);
        var stale = await ActivateScriptAsync(world, script.ScriptId, ifMatch: "\"9\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        responses.Add(stale);
        var badReason = await RetireScriptRequestAsync(world, script.ScriptId, new { reason = LeakTitle });
        badReason.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        responses.Add(badReason);
        var unknownField = await StabilityCheckAsync(world, script.ScriptId, body: new { note = LeakStep });
        unknownField.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        responses.Add(unknownField);
        var notObject = await StabilityCheckAsync(world, script.ScriptId, body: "text");
        notObject.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        responses.Add(notObject);
        var absent = await StabilityCheckAsync(world, Guid.CreateVersion7());
        absent.Status.ShouldBe(HttpStatusCode.NotFound);
        responses.Add(absent);
        return responses;
    }

    private async Task<List<ApiAnswer>> LeakSuccessesAsync(
        World world, StabilityScript script, StabilityFactsReader reader)
    {
        var responses = new List<ApiAnswer>();
        _ = await QueueRunsAsync(world, script, reader, 3, componentsJson: """{"web":"1.0"}""");
        var activated = await ActivateScriptAsync(world, script.ScriptId);
        activated.Status.ShouldBe(HttpStatusCode.OK, activated.ErrorMessage);
        responses.Add(activated);
        _ = await QueueRunsAsync(world, script, reader, 1, green: false, startMinute: 9);
        var checkedAnswer = await StabilityCheckAsync(world, script.ScriptId);
        checkedAnswer.Status.ShouldBe(HttpStatusCode.OK, checkedAnswer.ErrorMessage);
        checkedAnswer.Text("state").ShouldBe("flaky");
        responses.Add(checkedAnswer);
        var retired = await RetireScriptRequestAsync(world, script.ScriptId);
        retired.Status.ShouldBe(HttpStatusCode.OK, retired.ErrorMessage);
        responses.Add(retired);
        var retiredActivate = await ActivateScriptAsync(world, script.ScriptId, ifMatch: "\"4\"");
        retiredActivate.Status.ShouldBe(HttpStatusCode.Conflict);
        responses.Add(retiredActivate);
        return responses;
    }
}
