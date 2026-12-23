using System.Globalization;
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Result append boundaries, invoker identity, idempotency conflicts, service credentials and roles.</summary>
[Trait("Category", "Docker")]
public sealed partial class ManualResultTests
{
    /// <summary>Composed 4000 is accepted and 4001 refused; missing/bad status, bad case id and empty note are 422 with no row.</summary>
    [Fact]
    public async Task Append_ComposedNoteBoundary_AndBodyShapeRefusals()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);

        var composed = string.Concat(Enumerable.Repeat("\u00e9", 4000));
        var accepted = await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = composed });
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        accepted.Body.GetProperty("note").GetString().ShouldBe(composed);

        static void Invalid(ApiAnswer answer, string path, string reason)
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("request_invalid");
            answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
                detail.GetProperty("path").GetString() == path
                && detail.GetProperty("reason").GetString() == reason);
        }

        var over = string.Concat(Enumerable.Repeat("\u00e9", 4001));
        Invalid(await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = over }), "/note", "too_long");
        Invalid(await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = "" }), "/note", "length_invalid");
        Invalid(await AppendAsync(world, runId, new { run_case_id = runCase, status = "bogus" }), "/status", "value_invalid");
        Invalid(await AppendAsync(world, runId, new { run_case_id = runCase }), "/status", "required");
        Invalid(await AppendAsync(world, runId, new { run_case_id = "not-a-uuid", status = "passed" }), "/run_case_id", "value_invalid");

        (await ResultCountAsync(world, runCase)).ShouldBe(1, "only the composed 4000 result is stored");
        TestContext.Current.SendDiagnosticMessage(
            "append shape: composed 4000=201; composed 4001=422 too_long; empty note=422 length_invalid; bad status=422 value_invalid; missing status=422 required; bad case id=422 value_invalid; rows=1");
    }

    /// <summary>executed_by is the caller's own membership id and the detail latest result follows the latest caller.</summary>
    [Fact]
    public async Task Append_ExecutedBy_ComesFromEachCallersMembership()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);
        var adminMembership = await world.ScalarAsync<Guid>(
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{world.Admin:D}'");

        var adminAppend = await AppendAsync(world, runId, new { run_case_id = runCase, status = "passed" });
        adminAppend.Status.ShouldBe(HttpStatusCode.Created, adminAppend.ErrorMessage);
        adminAppend.Body.GetProperty("executed_by").GetGuid().ShouldBe(adminMembership);

        var memberUser = await world.AddMemberAsync("qa_engineer");
        var memberMembership = await world.ScalarAsync<Guid>(
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{memberUser:D}'");
        var memberAppend = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(memberUser),
            new { run_case_id = runCase, status = "failed", note = "tester" },
            NewKey());
        memberAppend.Status.ShouldBe(HttpStatusCode.Created, memberAppend.ErrorMessage);
        memberAppend.Body.GetProperty("executed_by").GetGuid().ShouldBe(memberMembership);
        memberMembership.ShouldNotBe(adminMembership);

        var detail = await world.GetRunAsync(runId);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        var latest = detail.Body.GetProperty("cases")[0].GetProperty("latest_result");
        latest.GetProperty("executed_by").GetGuid().ShouldBe(memberMembership);
        latest.GetProperty("sequence").GetInt32().ShouldBe(2);
        TestContext.Current.SendDiagnosticMessage(
            string.Create(CultureInfo.InvariantCulture, $"executed_by admin={adminMembership:D} member={memberMembership:D} latest=member seq=2"));
    }

    /// <summary>Same key with another payload conflicts; parallel different payloads with one key yield one 201 and one 409.</summary>
    [Fact]
    public async Task Append_Idempotency_SameKeyDifferentPayload_Conflicts()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);
        var key = NewKey();
        var firstBody = new { run_case_id = runCase, status = "passed", note = "first" };

        var first = await AppendAsync(world, runId, firstBody, key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var firstResult = first.Body.GetProperty("result_id").GetGuid();
        var replay = await AppendAsync(world, runId, firstBody, key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Body.GetProperty("result_id").GetGuid().ShouldBe(firstResult);

        var conflict = await AppendAsync(world, runId, new { run_case_id = runCase, status = "failed", note = "other" }, key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await ResultCountAsync(world, runCase)).ShouldBe(1);

        var parallelKey = NewKey();
        var parallel = await Task.WhenAll(
            AppendAsync(world, runId, new { run_case_id = runCase, status = "passed", note = "a" }, parallelKey),
            AppendAsync(world, runId, new { run_case_id = runCase, status = "failed", note = "b" }, parallelKey));
        parallel.Select(answer => answer.Status).Order().ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        (await ResultCountAsync(world, runCase)).ShouldBe(2, "one more row for the parallel key");
        TestContext.Current.SendDiagnosticMessage(
            $"idempotency: replay same result={firstResult:D}; different payload=409 idempotency_conflict; parallel different payloads=201+409; rows=2");
    }

    /// <summary>A service credential with manual_run:write is not a member and cannot record a result.</summary>
    [Fact]
    public async Task Append_ServiceCredential_IsForbidden_WhileWriteRolesSucceed()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var (runId, runCase) = await CreateRunAsync(world, 1);

        var serviceHeaders = TenancyApiFactory.Resolved(
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: ["manual_run:write", "authoring:read"]);
        var service = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            serviceHeaders,
            new { run_case_id = runCase, status = "passed" },
            NewKey());
        service.Status.ShouldBe(HttpStatusCode.Forbidden, "API tokens and service credentials cannot record results");
        (await ResultCountAsync(world, runCase)).ShouldBe(0);

        foreach (var role in new[] { "qa_engineer", "test_maintainer", "tenant_admin" })
        {
            var user = await world.AddMemberAsync(role);
            var allowed = await world.Client.SendAsync(
                HttpMethod.Post,
                ManualRunWorld.RunPath(runId) + "/results",
                world.As(user),
                new { run_case_id = runCase, status = "passed", note = role },
                NewKey());
            allowed.Status.ShouldBe(HttpStatusCode.Created, $"{role} holds manual_run:write: {allowed.ErrorMessage}");
        }

        var viewer = await world.AddMemberAsync("viewer");
        var viewerAnswer = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(viewer),
            new { run_case_id = runCase, status = "passed" },
            NewKey());
        viewerAnswer.Status.ShouldBe(HttpStatusCode.Forbidden, "viewer does not hold manual_run:write");

        var noRole = await world.AddMemberAsync(null);
        var noRoleAnswer = await world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(noRole),
            new { run_case_id = runCase, status = "passed" },
            NewKey());
        noRoleAnswer.Status.ShouldBe(HttpStatusCode.Forbidden, "a member with no role holds manual_run:write in no role");

        (await ResultCountAsync(world, runCase)).ShouldBe(3, "only the three write roles appended results");
        TestContext.Current.SendDiagnosticMessage(
            "append permissions: service_credential=403, qa_engineer/test_maintainer/tenant_admin=201, viewer=403, no_role=403; rows=3");
    }
}
