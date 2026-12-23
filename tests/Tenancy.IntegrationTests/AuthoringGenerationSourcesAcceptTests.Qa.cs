using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Boundaries of generation from sources that the main classes do not reach.</summary>
public sealed partial class AuthoringGenerationSourcesAcceptTests
{
    private static string[] Labels(JsonElement outputRef) =>
        [.. outputRef.GetProperty("requirement_refs").EnumerateArray().Select(entry => entry.GetString()!)];

    private static (string Path, string Reason) RefusalOf(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
        return (detail.GetProperty("path").GetString()!, detail.GetProperty("reason").GetString()!);
    }

    [Fact]
    public async Task IntakeAndRequirementsTogether_LabelsFollowRecordTextOrder()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1", "R2"]));
        try
        {
            using var client = world.Api.CreateClient();
            var (zulu, _) = await SeedRequirementAsync(world, "Zulu", "Z body");
            var (alpha, _) = await SeedRequirementAsync(world, "Alpha", "A body");
            var calls = new List<AuthoringLlmCall>();
            world.Spy.OnInvoke = call =>
            {
                calls.Add(call);
                return Task.CompletedTask;
            };

            var (id, _) = await CreateAsync(world, client, new
            {
                action = "checklist",
                intake_id = world.Intake,
                requirement_ids = new[] { zulu, alpha },
                feature_node_id = world.Node,
                role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
            });
            await RunAsync(world, id);

            var inputs = calls.ShouldHaveSingleItem().Inputs;
            inputs.ShouldContain(input => input.SourceId == "intake:" + world.Intake.ToString("D"));
            inputs.Where(input => input.SourceId.StartsWith("requirement:", StringComparison.Ordinal))
                .Select(input => input.SourceId + " " + input.Text)
                .ShouldBe(["requirement:R1 title: Alpha\n\nA body", "requirement:R2 title: Zulu\n\nZ body"]);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task TwentyRequirements_TheLimit_PinsAll_AndAnEmptyBodyLeavesOnlyTheTitle()
    {
        await using var world = await SeedWorldAsync(
            spy => spy.Content = ChecklistAnswer(["R21", "R1", "R20", "R1"]));
        try
        {
            using var client = world.Api.CreateClient();
            var requirements = new List<Guid>();
            for (var index = 1; index <= 20; index++)
            {
                var (requirement, _) = await SeedRequirementAsync(
                    world,
                    string.Create(CultureInfo.InvariantCulture, $"Req {index:00}"),
                    index == 20 ? string.Empty : "Body");
                requirements.Add(requirement);
            }

            var calls = new List<AuthoringLlmCall>();
            world.Spy.OnInvoke = call =>
            {
                calls.Add(call);
                return Task.CompletedTask;
            };
            var (id, _) = await CreateAsync(world, client, RequirementBody(world, [.. requirements.AsEnumerable().Reverse()]));
            await RunAsync(world, id);

            calls.ShouldHaveSingleItem().Inputs.Single(input => input.SourceId == "requirement:R20")
                .Text.ShouldBe("title: Req 20");
            var detail = await DetailAsync(world, client, id);
            detail.GetProperty("requirements").GetArrayLength().ShouldBe(20);
            var item = detail.GetProperty("output_refs")[0];
            Labels(item).ShouldBe(["R1", "R20"]);
            item.GetProperty("dropped_requirement_refs").GetInt32().ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Estimate_OfSources_QuotesWithoutStoringARun_AndRefusesMixedSources()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            var url = $"/v1/projects/{world.Project:D}/authoring/generations/estimate";

            foreach (var body in new[] { RequirementBody(world, requirement), BugBody(world, bug, parent) })
            {
                var quote = await client.SendAsync(HttpMethod.Post, url, As(world), body);
                quote.Status.ShouldBe(HttpStatusCode.OK, quote.ErrorMessage);
                quote.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(world.Spy.ReserveMicro);
            }

            var mixed = await client.SendAsync(HttpMethod.Post, url, As(world), new
            {
                action = "checklist",
                requirement_ids = new[] { requirement },
                bug_id = bug,
                feature_node_id = world.Node,
                role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
            });
            RefusalOf(mixed).ShouldBe(("/bug_id", "mixed_sources"));
            (await GenerationsAsync(world)).ShouldBe(0);
            (await LedgerAsync(world)).ShouldBe(0);
            world.Spy.InvokeCalls.ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Replay_AfterTheSourceIsDeleted_AnswersTheFirstRun_AndANewKeyIsRefused()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var url = $"/v1/projects/{world.Project:D}/authoring/generations";
            var body = RequirementBody(world, requirement);
            var key = NewKey();

            var first = await client.SendAsync(HttpMethod.Post, url, As(world), body, key);
            first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.requirement set deleted_at = now() where id = '{requirement:D}'");

            var replay = await client.SendAsync(HttpMethod.Post, url, As(world), body, key);
            replay.Id("generation_id").ShouldBe(first.Id("generation_id"));
            var fresh = await client.SendAsync(HttpMethod.Post, url, As(world), body, NewKey());
            RefusalOf(fresh).ShouldBe(("/requirement_ids/0", "requirement_not_found"));
            (await GenerationsAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_BugAnswerWithNoCaseOrAnotherParent_IsRefusedWhole(bool noCase)
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            var other = await SeedItemAsync(world, "Badge item", state: "active");
            world.Spy.Content = noCase ? CasesAnswer(parent, 0) : CasesAnswer(other, 1);

            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);

            var detail = await DetailAsync(world, client, id);
            detail.GetProperty("state").GetString().ShouldBe("failed");
            detail.GetProperty("outcome_code").GetString().ShouldBe("llm_schema_violation");
            (await CasesAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
