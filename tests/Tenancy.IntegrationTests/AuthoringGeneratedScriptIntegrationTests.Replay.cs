using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task Register_ConcurrentDoublePost_StoresOneRowOneAuditAndAnswers200Or201()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var body = RegisterBody(world, approved, EnvironmentRevision, null, null);
        var scriptId = ScriptId(world, approved, 1, "staging", EnvironmentRevision, Body);

        var first = world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        var second = world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        var answers = await Task.WhenAll(first, second);

        answers.All(answer => answer.Status is HttpStatusCode.OK or HttpStatusCode.Created).ShouldBeTrue();
        answers.Count(answer => answer.Status == HttpStatusCode.Created).ShouldBe(1);
        answers.All(answer => answer.Id("script_id") == scriptId).ShouldBeTrue();
        (await CountAsync(world, "generated_script", $"id = '{scriptId:D}'")).ShouldBe(1);
        (await CountAsync(world, "generated_script_step", $"script_id = '{scriptId:D}'")).ShouldBe(2);
        (await AuditCountAsync(world, "authoring.script.created", scriptId)).ShouldBe(1);
    }

    [Fact]
    public async Task Replay_RetiredRow_Answers200RetiredAndStoresNothing()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        var body = RegisterBody(world, approved, EnvironmentRevision, null, null);
        var created = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var scriptId = created.Id("script_id");
        await _fixture.ExecuteAsync(world.Database, $"""
            update public.generated_script set state = 'active' where id = '{scriptId:D}';
            update public.generated_script set state = 'flaky' where id = '{scriptId:D}';
            update public.generated_script set state = 'retired' where id = '{scriptId:D}';
            """);

        var replay = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());

        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Id("script_id").ShouldBe(scriptId);
        replay.Text("state").ShouldBe("retired");
        (await CountAsync(world, "generated_script", $"id = '{scriptId:D}'")).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.created", scriptId)).ShouldBe(1);
    }

    [Fact]
    public async Task Register_StoresTestCaseIdOnlyForOneLiveLinkedCatalogCase()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        var archivedCase = await SeedCaseAsync(world, item, "GRS-002", "approved");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        var zeroScript = await RegisterVariantAsync(world, approved, "zero");
        (await StoredTestCaseIdAsync(world, zeroScript)).ShouldBe(string.Empty);

        var liveOnly = await SeedCatalogCaseAsync(world);
        await LinkAsync(world, approved, liveOnly);
        var oneScript = await RegisterVariantAsync(world, approved, "one");
        (await StoredTestCaseIdAsync(world, oneScript)).ShouldBe(liveOnly.ToString("D"));

        var secondLive = await SeedCatalogCaseAsync(world);
        await LinkAsync(world, approved, secondLive);
        var twoScript = await RegisterVariantAsync(world, approved, "two");
        (await StoredTestCaseIdAsync(world, twoScript)).ShouldBe(string.Empty);

        var liveWithArchived = await SeedCatalogCaseAsync(world);
        var archived = await SeedCatalogCaseAsync(world);
        await LinkAsync(world, archivedCase, liveWithArchived);
        await LinkAsync(world, archivedCase, archived);
        await ArchiveCatalogCaseAsync(world, archived);
        var archivedScript = await RegisterVariantAsync(world, archivedCase, "archived");
        (await StoredTestCaseIdAsync(world, archivedScript)).ShouldBe(liveWithArchived.ToString("D"));
    }

    private static async Task<Guid> RegisterVariantAsync(World world, Guid caseId, string variant)
    {
        var bodyText = Body + $"// variant {variant}\n";
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, world.As,
            RegisterBody(world, caseId, EnvironmentRevision, null, null, body: bodyText), NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        return answer.Id("script_id");
    }

    private Task<string> StoredTestCaseIdAsync(World world, Guid scriptId) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(test_case_id::text, '') from public.generated_script where id = '{scriptId:D}'");

    private async Task<Guid> SeedCatalogCaseAsync(World world)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{Guid.CreateVersion7():D}',
                    'Catalog case', 'playwright', 'abcdef0')
            """);
        return id;
    }

    private Task LinkAsync(World world, Guid manualCase, Guid catalogCase) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.manual_case_link (id, org_id, project_id, manual_test_case_id, test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{manualCase:D}', '{catalogCase:D}')
            """);

    private Task ArchiveCatalogCaseAsync(World world, Guid catalogCase) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"update public.test_case set status = 'archived' where id = '{catalogCase:D}'");
}
