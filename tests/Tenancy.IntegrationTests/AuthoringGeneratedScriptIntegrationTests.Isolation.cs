using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task OtherOrganizationProjectAndCase_AreRefusedWithoutRevealingIt()
    {
        await using var world = await StartAsync();
        await using var foreign = await StartAsync();
        var foreignCase = await SeedApprovedCaseWithEnvironmentAsync(foreign, "GRS-901");
        var unknownCase = Guid.CreateVersion7();
        var unknownProject = Guid.CreateVersion7();

        var contextBody = new { manual_test_case_id = foreignCase, environment_key = "staging" };
        var foreignProjectContext = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{foreign.Project:D}/generated-scripts/context", world.As, contextBody, NewKey());
        var unknownProjectContext = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{unknownProject:D}/generated-scripts/context", world.As, contextBody, NewKey());
        foreignProjectContext.Status.ShouldBe(HttpStatusCode.NotFound);
        ShouldBeSameRefusal(foreignProjectContext, unknownProjectContext);

        var foreignProjectRegister = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{foreign.Project:D}/generated-scripts",
            world.As,
            RegisterBody(world, foreignCase, EnvironmentRevision, null, null),
            NewKey());
        foreignProjectRegister.Status.ShouldBe(HttpStatusCode.NotFound);

        var foreignCaseContext = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As, contextBody, NewKey());
        var unknownCaseContext = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As,
            new { manual_test_case_id = unknownCase, environment_key = "staging" }, NewKey());
        foreignCaseContext.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ShouldBeSameRefusal(foreignCaseContext, unknownCaseContext);

        var foreignCaseRegister = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, world.As,
            RegisterBody(world, foreignCase, EnvironmentRevision, null, null), NewKey());
        var unknownCaseRegister = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, world.As,
            RegisterBody(world, unknownCase, EnvironmentRevision, null, null), NewKey());
        foreignCaseRegister.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ShouldBeSameRefusal(foreignCaseRegister, unknownCaseRegister);
        (await CountAsync(world, "generated_script", $"project_id = '{world.Project:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Register_SecretShapedLocatorValueOrName_IsRefusedWithoutEcho()
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        // Assembled at run time so the repository scan does not read it as a committed token.
        var shaped = string.Concat("ghp", "_", "abcdefghijklmnopqrstuvwxyz0123456789");

        var valueSteps = BoundSteps(new { strategy = "testid", value = shaped });
        var valueAnswer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, world.As,
            RegisterBody(world, approved, EnvironmentRevision, null, null, stepsOverride: valueSteps), NewKey());
        valueAnswer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, valueAnswer.ErrorMessage);
        valueAnswer.ErrorCode.ShouldBe("locator_policy_violation");
        valueAnswer.Body.GetRawText().ShouldNotContain(shaped);

        var nameSteps = BoundSteps(new { strategy = "role", value = "button", name = shaped });
        var nameAnswer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts, world.As,
            RegisterBody(world, approved, EnvironmentRevision, null, null, stepsOverride: nameSteps), NewKey());
        nameAnswer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, nameAnswer.ErrorMessage);
        nameAnswer.ErrorCode.ShouldBe("locator_policy_violation");
        nameAnswer.Body.GetRawText().ShouldNotContain(shaped);

        (await CountAsync(world, "generated_script", $"project_id = '{world.Project:D}'")).ShouldBe(0);
        (await CountAsync(world, "generated_script_step", $"project_id = '{world.Project:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Register_SameContentInTwoOrganizations_StoresDifferentScriptIdsBothCreated()
    {
        await using var first = await StartAsync();
        await using var second = await StartAsync();
        var firstCase = await SeedApprovedCaseWithEnvironmentAsync(first, "GRS-001");
        var secondCase = await SeedApprovedCaseWithEnvironmentAsync(second, "GRS-001");

        var firstCreated = await first.Client.SendAsync(
            HttpMethod.Post, first.Scripts, first.As,
            RegisterBody(first, firstCase, EnvironmentRevision, null, null), NewKey());
        var secondCreated = await second.Client.SendAsync(
            HttpMethod.Post, second.Scripts, second.As,
            RegisterBody(second, secondCase, EnvironmentRevision, null, null), NewKey());

        firstCreated.Status.ShouldBe(HttpStatusCode.Created, firstCreated.ErrorMessage);
        secondCreated.Status.ShouldBe(HttpStatusCode.Created, secondCreated.ErrorMessage);
        firstCreated.Id("script_id").ShouldNotBe(secondCreated.Id("script_id"));
        (await CountAsync(first, "generated_script", $"id = '{firstCreated.Id("script_id"):D}'")).ShouldBe(1);
        (await CountAsync(second, "generated_script", $"id = '{secondCreated.Id("script_id"):D}'")).ShouldBe(1);
    }

    private static object[] BoundSteps(object locator) =>
    [
        new
        {
            no = 1, binding_state = "bound", source = "rules", locator,
            pre_action_check = new { exists = true, unique = true, visible = true, enabled = true },
        },
        new { no = 2, binding_state = "unbound", reason = "ambiguous_match", source = "none" },
    ];

    private static string ErrorShape(ApiAnswer answer)
    {
        answer.Body.TryGetProperty("error", out var error).ShouldBeTrue();
        return string.Join(
            "|",
            error.EnumerateObject()
                .Where(property => property.Name != "request_id")
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => $"{property.Name}={property.Value.GetRawText()}"));
    }

    private static void ShouldBeSameRefusal(ApiAnswer actual, ApiAnswer expected)
    {
        actual.Status.ShouldBe(expected.Status);
        ErrorShape(actual).ShouldBe(ErrorShape(expected));
    }
}
