using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task Approve_RefusesMissingPermissionReadOnlyTokensAndProducer_WhileSessionMemberApproves()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "access");

        var writerUser = await AddMemberAsync(world, "qa_engineer");
        var writer = TenancyApiFactory.Resolved(user: writerUser, orgHeader: world.Org);
        var writerRefused = await ApproveAsync(world, script.ScriptId, script.ContentHash, caller: writer);
        writerRefused.Status.ShouldBe(HttpStatusCode.Forbidden);
        writerRefused.ErrorCode.ShouldBe("forbidden");
        (await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), writer)).Status.ShouldBe(HttpStatusCode.OK);

        var readerUser = await AddMemberAsync(world, "viewer");
        var reader = TenancyApiFactory.Resolved(user: readerUser, orgHeader: world.Org);
        var readerRefused = await ApproveAsync(world, script.ScriptId, script.ContentHash, caller: reader);
        readerRefused.Status.ShouldBe(HttpStatusCode.Forbidden);
        readerRefused.ErrorCode.ShouldBe("forbidden");
        (await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), reader)).Status.ShouldBe(HttpStatusCode.OK);

        var token = await CreateTokenAsync(world, ["script:generate", "authoring:read"]);
        var tokenContent = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, script.ScriptId), Bearer(token.Value));
        tokenContent.Status.ShouldBe(HttpStatusCode.Forbidden);
        tokenContent.ErrorCode.ShouldBe("permission_denied");
        var tokenApprove = await ApproveAsync(world, script.ScriptId, script.ContentHash, caller: Bearer(token.Value));
        tokenApprove.Status.ShouldBe(HttpStatusCode.Forbidden);
        tokenApprove.ErrorCode.ShouldBe("permission_denied");
        (await world.Client.SendAsync(HttpMethod.Get, world.Scripts, Bearer(token.Value))).Status.ShouldBe(HttpStatusCode.OK);

        var producer = await ProducerBearerAsync(world);
        var producerRefused = await ApproveAsync(world, script.ScriptId, script.ContentHash, caller: producer);
        producerRefused.Status.ShouldBe(HttpStatusCode.Forbidden);
        producerRefused.ErrorCode.ShouldBe("forbidden");
        foreach (var path in new[] { ContentUrl(world, script.ScriptId), $"/v1/projects/{world.Project:D}/testability" })
        {
            var producerRead = await world.Client.SendAsync(HttpMethod.Get, path, producer);
            producerRead.Status.ShouldBe(HttpStatusCode.Forbidden, path);
            producerRead.ErrorCode.ShouldBe("forbidden");
        }

        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));

        var accepted = await ApproveAsync(world, script.ScriptId, script.ContentHash);
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        (await ApprovalCountsAsync(world)).ShouldBe((1, 1));
    }

    [Fact]
    public async Task ApproveAndContent_ForeignOrgOrProject_AnswerSame404AsAbsentIds()
    {
        await using var world = await StartAsync();
        await using var foreign = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var script = await RegisterBoundScriptAsync(world, approved, "own");
        var foreignCase = await SeedApprovedCaseWithEnvironmentAsync(foreign);
        var foreignScript = await RegisterBoundScriptAsync(foreign, foreignCase, "foreign");
        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("scripts-other"));
        var unknownProject = Guid.CreateVersion7();
        var unknownScript = Guid.CreateVersion7();

        var foreignScriptContent = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, foreignScript.ScriptId), world.As);
        var unknownScriptContent = await world.Client.SendAsync(HttpMethod.Get, ContentUrl(world, unknownScript), world.As);
        foreignScriptContent.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignScriptContent, unknownScriptContent);

        var foreignProjectContent = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{foreign.Project:D}/generated-scripts/{script.ScriptId:D}/content", world.As);
        var unknownProjectContent = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{unknownProject:D}/generated-scripts/{script.ScriptId:D}/content", world.As);
        foreignProjectContent.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignProjectContent, unknownProjectContent);

        var otherProjectContent = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{otherProject:D}/generated-scripts/{script.ScriptId:D}/content", world.As);
        var absentInOtherProjectContent = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{otherProject:D}/generated-scripts/{unknownScript:D}/content", world.As);
        otherProjectContent.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(otherProjectContent, absentInOtherProjectContent);

        var foreignScriptApprove = await ApproveAsync(world, foreignScript.ScriptId, foreignScript.ContentHash);
        var unknownScriptApprove = await ApproveAsync(world, unknownScript, foreignScript.ContentHash);
        foreignScriptApprove.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignScriptApprove, unknownScriptApprove);

        var foreignProjectApprove = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{foreign.Project:D}/generated-scripts/{foreignScript.ScriptId:D}/approve",
            world.As,
            new { content_hash = foreignScript.ContentHash },
            NewKey(),
            "\"1\"");
        var unknownProjectApprove = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{unknownProject:D}/generated-scripts/{foreignScript.ScriptId:D}/approve",
            world.As,
            new { content_hash = foreignScript.ContentHash },
            NewKey(),
            "\"1\"");
        foreignProjectApprove.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignProjectApprove, unknownProjectApprove);

        var otherProjectApprove = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{otherProject:D}/generated-scripts/{script.ScriptId:D}/approve",
            world.As,
            new { content_hash = script.ContentHash },
            NewKey(),
            "\"1\"");
        var absentInOtherProjectApprove = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{otherProject:D}/generated-scripts/{unknownScript:D}/approve",
            world.As,
            new { content_hash = script.ContentHash },
            NewKey(),
            "\"1\"");
        otherProjectApprove.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(otherProjectApprove, absentInOtherProjectApprove);

        (await ApprovalCountsAsync(world)).ShouldBe((0, 0));
        (await ApprovalCountsAsync(foreign)).ShouldBe((0, 0));
    }

    private static async Task<Action<HttpRequestHeaders>> ProducerBearerAsync(World world)
    {
        var ingest = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/ingest-tokens", world.As, new { name = "gitlab" });
        ingest.Status.ShouldBe(HttpStatusCode.Created, ingest.ErrorMessage);

        var exchange = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = ingest.Text("secret") });
        exchange.Status.ShouldBe(HttpStatusCode.OK, exchange.ErrorMessage);

        var token = exchange.Text("token")!;

        return headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
