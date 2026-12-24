using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task Approve_ScriptRefusals_RetiredUnboundLintFailed_ClosedReasonAndNothingStored()
    {
        await using var world = await StartAsync();
        var firstCase = await SeedApprovedCaseWithEnvironmentAsync(world, "GRS-001");

        var unbound = await RegisterUnboundScriptAsync(world, firstCase, "unbound");
        await AssertClosedRefusalAsync(world, unbound, "unbound_steps", ifMatch: "\"1\"");

        var lintCase = await ExtraApprovedCaseAsync(world, "GRS-002");
        var lint = await RegisterBoundScriptAsync(world, lintCase, "lint-" + Canary);
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.generated_script set lint_state = 'failed' where id = '{lint.ScriptId:D}'");
        await AssertClosedRefusalAsync(world, lint, "lint_failed", ifMatch: Version(await ScriptVersionAsync(world, lint.ScriptId)));

        var retiredCase = await ExtraApprovedCaseAsync(world, "GRS-003");
        var retired = await RegisterBoundScriptAsync(world, retiredCase, "retired-" + Canary);
        await AssertClosedRefusalAsync(world, retired, "script_retired", ifMatch: Version(await RetireScriptAsync(world, retired.ScriptId)));

        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Approve_CaseRefusals_NotApprovedDeletedOrNewerVersion_ClosedReasonAndNothingStored()
    {
        await using var world = await StartAsync();
        _ = await SeedApprovedCaseWithEnvironmentAsync(world, "GRS-001");

        var retiredCase = await ExtraApprovedCaseAsync(world, "GRS-002");
        var retired = await RegisterBoundScriptAsync(world, retiredCase, "case-retired-" + Canary);
        await _fixture.ExecuteAsync(
            world.Database, $"update public.manual_test_case set state = 'retired' where id = '{retiredCase:D}'");
        await AssertClosedRefusalAsync(world, retired, "case_not_approved");

        var deletedCase = await ExtraApprovedCaseAsync(world, "GRS-003");
        var deleted = await RegisterBoundScriptAsync(world, deletedCase, "case-deleted-" + Canary);
        await _fixture.ExecuteAsync(
            world.Database, $"update public.manual_test_case set deleted_at = now() where id = '{deletedCase:D}'");
        await AssertClosedRefusalAsync(world, deleted, "case_not_approved");

        var newerCase = await ExtraApprovedCaseAsync(world, "GRS-004");
        var newer = await RegisterBoundScriptAsync(world, newerCase, "case-newer-" + Canary);
        await _fixture.ExecuteAsync(
            world.Database, $"update public.manual_test_case set title = title where id = '{newerCase:D}'");
        await AssertClosedRefusalAsync(world, newer, "case_not_approved");

        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Approve_HashIfMatchAndBodyErrors_LeaveNothingStored()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "errors-" + Canary);
        var wrongHash = "sha256:" + new string('b', 64);

        var mismatch = await ApproveAsync(world, script.ScriptId, wrongHash);
        await AssertErrorAsync(world, mismatch, HttpStatusCode.UnprocessableEntity, "request_invalid", "/content_hash", "hash_mismatch");

        var malformed = await ApproveAsync(world, script.ScriptId, "sha256:abc");
        await AssertErrorAsync(world, malformed, HttpStatusCode.UnprocessableEntity, "request_invalid", "/content_hash", "value_invalid");

        var stale = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: "\"9\"");
        await AssertErrorAsync(world, stale, HttpStatusCode.PreconditionFailed, "precondition_failed", "/If-Match", "stale");

        var noIfMatch = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: null);
        await AssertErrorAsync(world, noIfMatch, HttpStatusCode.UnprocessableEntity, "request_invalid", "/If-Match", "required");

        var missingMember = await ApproveAsync(world, script.ScriptId, script.ContentHash, body: new { });
        await AssertErrorAsync(world, missingMember, HttpStatusCode.UnprocessableEntity, "request_invalid", "/content_hash", "required");

        var unknownMember = await ApproveAsync(
            world, script.ScriptId, script.ContentHash, body: new { content_hash = script.ContentHash, note = "x" });
        await AssertErrorAsync(world, unknownMember, HttpStatusCode.UnprocessableEntity, "request_invalid", "/note", "unknown_field");

        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));

        // Positive control: the same script and hash approve cleanly once the precondition holds.
        var ok = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        ok.Status.ShouldBe(HttpStatusCode.Created, ok.ErrorMessage);
    }

    private static string Version(int version) => "\"" + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

    private async Task<Guid> ExtraApprovedCaseAsync(World world, string code)
    {
        var item = await SeedChecklistItemAsync(world);
        return await SeedCaseAsync(world, item, code, "approved");
    }

    private static async Task<RegisteredScript> RegisterUnboundScriptAsync(World world, Guid caseId, string suffix)
    {
        var request = RegisterBody(world, caseId, EnvironmentRevision, null, null, body: Body + "// " + suffix + " " + Canary + "\n");
        var created = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, request, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        return new RegisteredScript(created.Id("script_id"), created.Text("content_hash")!, string.Empty);
    }

    private async Task<int> RetireScriptAsync(World world, Guid scriptId)
    {
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            update public.generated_script set state = 'active' where id = '{scriptId:D}';
            update public.generated_script set state = 'flaky' where id = '{scriptId:D}';
            update public.generated_script set state = 'retired' where id = '{scriptId:D}';
            """);

        return await ScriptVersionAsync(world, scriptId);
    }

    private async Task AssertClosedRefusalAsync(World world, RegisteredScript script, string reason, string ifMatch = "\"1\"")
    {
        var answer = await ApproveAsync(world, script.ScriptId, script.ContentHash, ifMatch: ifMatch);
        await AssertErrorAsync(world, answer, HttpStatusCode.Conflict, "invalid_transition", string.Empty, reason);
    }

    private async Task AssertErrorAsync(
        World world,
        ApiAnswer answer,
        HttpStatusCode status,
        string code,
        string path,
        string reason)
    {
        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(code);
        answer.Body.GetRawText().ShouldNotContain(Canary);
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason);

        var (revisions, audits) = await ApprovalCountsAsync(world);
        revisions.ShouldBe(0);
        audits.ShouldBe(0);
    }

    private async Task<(long Revisions, long Audits)> ApprovalCountsAsync(World world) =>
        (await CountAsync(world, "script_revision", $"org_id = '{world.Org:D}'"),
         await _fixture.ScalarAsync<long>(
             world.Database,
             $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.script.revision_approved'"));
}
