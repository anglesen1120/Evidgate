using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private const string Canary = "canary-7f3a9c5e-do-not-log";
    private static readonly string[] ContentMembers = ["content", "content_hash", "script_id"];

    private sealed record RegisteredScript(Guid ScriptId, string ContentHash, string Content);

    private sealed record StoredRevision(
        Guid Id,
        Guid ScriptId,
        Guid ManualTestCaseId,
        int ManualCaseVersionNo,
        Guid? TestCaseId,
        string Content,
        string ContentHash,
        string LintState,
        Guid ApprovedBy,
        DateTimeOffset ApprovedAt);

    [Fact]
    public async Task Approve_AfterContentRead_StoresIdenticalBytesHashCaseVersionApproverAndTime()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "café-" + Canary);

        var content = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), world.As);
        content.Status.ShouldBe(HttpStatusCode.OK, content.ErrorMessage);
        content.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        content.ETag.ShouldBe("\"1\"");
        content.Body.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(ContentMembers);
        content.Text("content").ShouldBe(script.Content);
        content.Text("content_hash").ShouldBe(script.ContentHash);
        content.Id("script_id").ShouldBe(script.ScriptId);

        var answer = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var revisionId = answer.Id("revision_id");
        answer.Id("script_id").ShouldBe(script.ScriptId);
        answer.Text("content_hash").ShouldBe(script.ContentHash);
        answer.Text("lint_state").ShouldBe("unavailable");

        var membership = await MembershipIdAsync(world, world.User);
        answer.Id("approved_by").ShouldBe(membership);
        var stored = await StoredRevisionAsync(world, script.ScriptId);
        stored.Id.ShouldBe(revisionId);
        stored.Content.ShouldBe(script.Content);
        Encoding.UTF8.GetBytes(stored.Content).ShouldBe(Encoding.UTF8.GetBytes(script.Content));
        stored.ContentHash.ShouldBe(script.ContentHash);
        stored.ManualTestCaseId.ShouldBe(approved);
        stored.ManualCaseVersionNo.ShouldBe(1);
        stored.ApprovedBy.ShouldBe(membership);
        stored.ApprovedAt.ToUniversalTime().ShouldBe(answer.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime());
        stored.LintState.ShouldBe("unavailable");

        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("draft");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(1, "approval never updates the script row");

        (await AuditCountAsync(world, "authoring.script.revision_approved", script.ScriptId)).ShouldBe(1);
        var auditRow = await AuditRowJsonAsync(world, "authoring.script.revision_approved", script.ScriptId);
        auditRow.ShouldContain(revisionId.ToString("D"));
        auditRow.ShouldContain(approved.ToString("D"));
        auditRow.ShouldContain("bound_count");
        auditRow.ShouldContain("not_applicable_count");
        auditRow.ShouldContain("unavailable");
        foreach (var forbidden in new[] { Canary, script.ContentHash, "Cart case", ActionText, "button", "Save" })
        {
            auditRow.ShouldNotContain(forbidden);
        }
    }

    [Fact]
    public async Task Approve_DetailAndListShowApprovedRevision_WhileScriptStateStaysDraft()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "detail");
        var answer = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var revisionId = answer.Id("revision_id");
        var approvedAt = answer.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime();

        var detail = await world.Client.SendAsync(HttpMethod.Get, $"{world.Scripts}/{script.ScriptId:D}", world.As);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Text("state").ShouldBe("draft");
        detail.ETag.ShouldBe("\"1\"");
        var revision = detail.Body.GetProperty("revision");
        revision.GetProperty("state").GetString().ShouldBe("approved");
        revision.GetProperty("content_hash").GetString().ShouldBe(script.ContentHash);
        revision.GetProperty("lint_state").GetString().ShouldBe("unavailable");
        revision.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime().ShouldBe(approvedAt);
        revision.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["approved_at", "content_hash", "lint_state", "state"]);
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(1);

        var list = await world.Client.SendAsync(HttpMethod.Get, world.Scripts + "?revision_state=approved", world.As);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        var item = list.Body.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("script_id").GetGuid() == script.ScriptId);
        item.GetProperty("revision_state").GetString().ShouldBe("approved");
        item.GetProperty("state").GetString().ShouldBe("draft");

        var none = await world.Client.SendAsync(HttpMethod.Get, world.Scripts + "?revision_state=none", world.As);
        none.Status.ShouldBe(HttpStatusCode.OK, none.ErrorMessage);
        none.Body.GetProperty("items").EnumerateArray()
            .Any(row => row.GetProperty("script_id").GetGuid() == script.ScriptId).ShouldBeFalse();

        var all = await world.Client.SendAsync(HttpMethod.Get, world.Scripts, world.As);
        all.Status.ShouldBe(HttpStatusCode.OK, all.ErrorMessage);
        var listed = all.Body.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("script_id").GetGuid() == script.ScriptId);
        listed.GetProperty("revision_state").GetString().ShouldBe("approved");

        var invalid = await world.Client.SendAsync(HttpMethod.Get, world.Scripts + "?revision_state=pending", world.As);
        invalid.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, invalid.ErrorMessage);
        invalid.ErrorCode.ShouldBe("request_invalid");
        invalid.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/revision_state"
            && detail.GetProperty("reason").GetString() == "value_invalid");
    }

    private static string ContentUrl(World world, Guid scriptId) => $"{world.Scripts}/{scriptId:D}/content";

    private static string ApproveUrl(World world, Guid scriptId) => $"{world.Scripts}/{scriptId:D}/approve";

    private static Task<ApiAnswer> ApproveAsync(
        World world,
        Guid scriptId,
        string contentHash,
        string? ifMatch = "\"1\"",
        string? key = null,
        Action<HttpRequestHeaders>? caller = null,
        object? body = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ApproveUrl(world, scriptId),
            caller ?? world.As,
            body ?? new { content_hash = contentHash },
            key ?? NewKey(),
            ifMatch);

    private static object[] AllBoundSteps(string locatorName = "Save") =>
    [
        new
        {
            no = 1, binding_state = "bound", source = "rules",
            locator = new { strategy = "role", value = "button", name = locatorName },
            pre_action_check = new { exists = true, unique = true, visible = true, enabled = true },
        },
        new
        {
            no = 2, binding_state = "bound", source = "rules",
            locator = new { strategy = "role", value = "button", name = locatorName },
            pre_action_check = new { exists = true, unique = true, visible = true, enabled = true },
        },
    ];

    private static async Task<RegisteredScript> RegisterBoundScriptAsync(
        World world,
        Guid caseId,
        string suffix,
        string locatorName = "Save",
        string environmentRevision = EnvironmentRevision)
    {
        var body = Body + "// " + suffix + "\n";
        var request = RegisterBody(
            world, caseId, environmentRevision, null, null, body: body, stepsOverride: AllBoundSteps(locatorName));
        var created = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, request, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var scriptId = created.Id("script_id");

        var content = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, scriptId), world.As);
        content.Status.ShouldBe(HttpStatusCode.OK, content.ErrorMessage);

        return new RegisteredScript(scriptId, content.Text("content_hash")!, content.Text("content")!);
    }

    private async Task<StoredRevision> StoredRevisionAsync(World world, Guid scriptId)
    {
        var rows = await _fixture.ColumnAsync<string>(
            world.Database,
            $"select row_to_json(r)::text from public.script_revision r where org_id = '{world.Org:D}' and script_id = '{scriptId:D}'");
        rows.Count.ShouldBe(1);
        using var document = JsonDocument.Parse(rows[0]);
        var row = document.RootElement;

        return new StoredRevision(
            row.GetProperty("id").GetGuid(),
            row.GetProperty("script_id").GetGuid(),
            row.GetProperty("manual_test_case_id").GetGuid(),
            row.GetProperty("manual_case_version_no").GetInt32(),
            row.GetProperty("test_case_id").ValueKind == JsonValueKind.Null ? null : row.GetProperty("test_case_id").GetGuid(),
            row.GetProperty("content").GetString()!,
            row.GetProperty("content_hash").GetString()!,
            row.GetProperty("lint_state").GetString()!,
            row.GetProperty("approved_by").GetGuid(),
            row.GetProperty("approved_at").GetDateTimeOffset());
    }

    internal Task<string> ScriptStateAsync(World world, Guid scriptId) =>
        _fixture.ScalarAsync<string>(
            world.Database, $"select state from public.generated_script where id = '{scriptId:D}'");

    internal Task<int> ScriptVersionAsync(World world, Guid scriptId) =>
        _fixture.ScalarAsync<int>(
            world.Database, $"select version from public.generated_script where id = '{scriptId:D}'");

    private Task<string> AuditRowJsonAsync(World world, string action, Guid objectId) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            "select to_jsonb(a)::text from public.audit_log a " +
            $"where org_id = '{world.Org:D}' and action = '{action}' and object_id = '{objectId:D}' limit 1");
}
