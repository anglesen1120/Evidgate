using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private static string RevisionUrl(World world, Guid scriptId) => $"{world.Scripts}/{scriptId:D}/revision";

    [Fact]
    public async Task Revision_ApprovedScript_ReturnsStoredBytesHashAndApprovalTimeNeverCached()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "revision-read");
        var approval = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        approval.Status.ShouldBe(HttpStatusCode.Created, approval.ErrorMessage);
        var approvedAt = approval.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime();

        var sessionRead = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), world.As);
        sessionRead.Status.ShouldBe(HttpStatusCode.OK, sessionRead.ErrorMessage);
        sessionRead.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        sessionRead.Body.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["approved_at", "content", "content_hash"]);
        sessionRead.Text("content").ShouldBe(script.Content);
        sessionRead.Text("content_hash").ShouldBe(script.ContentHash);
        sessionRead.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime().ShouldBe(approvedAt);

        var token = await CreateTokenAsync(world, ["authoring:read"]);
        var tokenRead = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), Bearer(token.Value));
        tokenRead.Status.ShouldBe(HttpStatusCode.OK, tokenRead.ErrorMessage);
        tokenRead.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        tokenRead.Text("content").ShouldBe(script.Content);
        tokenRead.Text("content_hash").ShouldBe(script.ContentHash);
        tokenRead.Body.GetProperty("approved_at").GetDateTimeOffset().ToUniversalTime().ShouldBe(approvedAt);
    }

    [Fact]
    public async Task Revision_DraftRetiredAbsentSiblingAndForeignScripts_AllAnswerTheSame404()
    {
        await using var world = await StartAsync();
        await using var foreign = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var draft = await RegisterBoundScriptAsync(world, approved, "revision-draft");
        var retired = await RegisterBoundScriptAsync(world, approved, "revision-retired");
        var readable = await RegisterBoundScriptAsync(world, approved, "revision-readable");
        var retiredApproval = await ApproveAsync(world, retired.ScriptId, retired.ContentHash);
        retiredApproval.Status.ShouldBe(HttpStatusCode.Created, retiredApproval.ErrorMessage);
        await RetireScriptAsync(world, retired.ScriptId);
        var readableApproval = await ApproveAsync(world, readable.ScriptId, readable.ContentHash);
        readableApproval.Status.ShouldBe(HttpStatusCode.Created, readableApproval.ErrorMessage);

        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("scripts-sibling"));
        var sibling = new World(world.Api, world.Client, world.Database, world.User, world.Org, otherProject);
        var siblingCase = await SeedApprovedCaseWithEnvironmentAsync(sibling);
        var siblingScript = await RegisterBoundScriptAsync(sibling, siblingCase, "revision-sibling");
        var siblingApproval = await ApproveAsync(sibling, siblingScript.ScriptId, siblingScript.ContentHash);
        siblingApproval.Status.ShouldBe(HttpStatusCode.Created, siblingApproval.ErrorMessage);

        var foreignCase = await SeedApprovedCaseWithEnvironmentAsync(foreign);
        var foreignScript = await RegisterBoundScriptAsync(foreign, foreignCase, "revision-foreign");
        var foreignApproval = await ApproveAsync(foreign, foreignScript.ScriptId, foreignScript.ContentHash);
        foreignApproval.Status.ShouldBe(HttpStatusCode.Created, foreignApproval.ErrorMessage);

        var readableAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, readable.ScriptId), world.As);
        readableAnswer.Status.ShouldBe(HttpStatusCode.OK, readableAnswer.ErrorMessage);

        var unknownScript = Guid.CreateVersion7();
        var unknownAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, unknownScript), world.As);
        unknownAnswer.Status.ShouldBe(HttpStatusCode.NotFound);

        var draftAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, draft.ScriptId), world.As);
        draftAnswer.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(draftAnswer, unknownAnswer);
        draftAnswer.Body.GetRawText().ShouldNotContain(draft.ContentHash);
        draftAnswer.Body.GetRawText().ShouldNotContain(draft.Content);

        var retiredAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, retired.ScriptId), world.As);
        retiredAnswer.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(retiredAnswer, unknownAnswer);
        retiredAnswer.Body.GetRawText().ShouldNotContain(retired.ContentHash);
        retiredAnswer.Body.GetRawText().ShouldNotContain(retired.Content);

        // A deleted project keeps its rows; its approved text must go with it.
        var liveSibling = await sibling.Client.SendAsync(HttpMethod.Get, RevisionUrl(sibling, siblingScript.ScriptId), sibling.As);
        liveSibling.Status.ShouldBe(HttpStatusCode.OK, liveSibling.ErrorMessage);
        await _fixture.ExecuteAsync(world.Database, $"update public.project set status = 'deleted' where id = '{otherProject:D}'");
        var deletedProject = await sibling.Client.SendAsync(HttpMethod.Get, RevisionUrl(sibling, siblingScript.ScriptId), sibling.As);
        deletedProject.Status.ShouldBe(HttpStatusCode.NotFound);
        deletedProject.Body.GetRawText().ShouldNotContain(siblingScript.ContentHash);

        var siblingAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, siblingScript.ScriptId), world.As);
        siblingAnswer.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(siblingAnswer, unknownAnswer);

        var foreignAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, foreignScript.ScriptId), world.As);
        foreignAnswer.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignAnswer, unknownAnswer);
    }

    [Fact]
    public async Task Revision_ReadOnlyCiIngestTokens_AreRefusedWhileAuthoringReadTokenReads()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "revision-access");
        var approval = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        approval.Status.ShouldBe(HttpStatusCode.Created, approval.ErrorMessage);

        var authoringToken = await CreateTokenAsync(world, ["authoring:read"]);
        var allowed = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), Bearer(authoringToken.Value));
        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.ErrorMessage);

        var limited = await CreateTokenAsync(world, ["run:read"]);
        var limitedAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), Bearer(limited.Value));
        limitedAnswer.Status.ShouldBe(HttpStatusCode.Forbidden);
        limitedAnswer.ErrorCode.ShouldBe("permission_denied");

        var producer = await ProducerBearerAsync(world);
        var producerAnswer = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), producer);
        producerAnswer.Status.ShouldBe(HttpStatusCode.Forbidden);
        producerAnswer.ErrorCode.ShouldBe("forbidden");

        var ingest = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/ingest-tokens", world.As, new { name = "revision-ingest" });
        ingest.Status.ShouldBe(HttpStatusCode.Created, ingest.ErrorMessage);
        var ingestSecret = ingest.Text("secret").ShouldNotBeNull();
        var ingestAnswer = await world.Client.SendAsync(
            HttpMethod.Get, RevisionUrl(world, script.ScriptId), Bearer(ingestSecret));
        ingestAnswer.Status.ShouldBe(HttpStatusCode.Unauthorized);
        ingestAnswer.ErrorCode.ShouldBe("unauthenticated");
    }

    [Fact]
    public async Task Revision_TokenBoundToOwnProjectOnSiblingPath_AnswersTokenScopeMismatch()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "revision-scope");
        var approval = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        approval.Status.ShouldBe(HttpStatusCode.Created, approval.ErrorMessage);
        var token = await CreateTokenAsync(world, ["authoring:read"]);

        var own = await world.Client.SendAsync(HttpMethod.Get, RevisionUrl(world, script.ScriptId), Bearer(token.Value));
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);

        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("scripts-revision-scope"));
        var siblingPath = $"/v1/projects/{otherProject:D}/generated-scripts/{script.ScriptId:D}/revision";
        var mismatch = await world.Client.SendAsync(HttpMethod.Get, siblingPath, Bearer(token.Value));
        mismatch.Status.ShouldBe(HttpStatusCode.Forbidden);
        mismatch.ErrorCode.ShouldBe("token_scope_mismatch");
    }
}
