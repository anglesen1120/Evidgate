using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Checklist and test-case generation against a TLS stub shaped like the Messages API: the request arrives over the
/// API, the Worker's task consumer runs it, and the drafts are stored. The workspace has one person, who gives the AI
/// consent alone through the API.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AnthropicGenerationEndToEndTests(PostgresTenancyFixture database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("checklist")]
    [InlineData("test_case")]
    public async Task A_Generation_Is_Sent_To_The_Provider_And_Its_Drafts_Are_Stored(string kind)
    {
        var answer = "";
        var openTransactions = new List<long>();
        Func<Task<long>> countOpen = () => Task.FromResult(-1L);
        await using var stub = await TlsProviderStub.StartAsync(async (context, _) =>
        {
            openTransactions.Add(await countOpen());
            await TlsProviderStub.SseAsync(context, MessagesApiFixtures.Events(answer, 1000, 500));
        });
        var key = "synthetic-" + Guid.NewGuid().ToString("N");
        var live = new GenerationEvalLive(
            "https://provider.stub.test/inference/", key, ["claude-haiku-5-5"], MaxCostUsd: 1)
        {
            Transport = stub.RedirectingHandler,
        };
        await using var world = await GenerationEvalWorld.StartAsync(
            database,
            live,
            extra: services =>
            {
                services.AddEvidgateTasks(new ConfigurationBuilder().Build());
                // Its own queue, so the test drives the generation task alone.
                services.PostConfigure<TasksOptions>(options => options.QueueRoutes.Add(new QueueRouteOptions
                {
                    TaskType = GenerationRunTask.TaskType,
                    Queue = GenerationRunTask.TaskType,
                }));
            },
            seedConsent: false);
        await ConsentAloneAsync(world, live.Provider);
        var fixture = GenerationEvalFiles.Requirements().First(candidate => candidate.OutputKind == kind);
        var scenario = await world.SeedAsync(fixture);
        answer = GenerationEvalWorld.AnswerOf(scenario);
        // Every session of this private database but the one asking: none may sit in a transaction while the
        // provider is called.
        countOpen = () => world.ScalarAsync<long>(
            """
            select count(*) from pg_stat_activity
             where datname = current_database() and pid <> pg_backend_pid()
               and backend_type = 'client backend' and xact_start is not null
            """);

        var generation = await CreateAsync(world, scenario, kind);
        await world.Api.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token);
        (await world.Api.Services.GetRequiredService<TaskConsumer>().PollOnceAsync(GenerationRunTask.TaskType, Token))
            .ShouldBe(1);

        (await world.ScalarAsync<string>(
            $"select concat_ws(' ', state, outcome_code) from public.authoring_generation where id = '{generation:D}'"))
            .ShouldStartWith("succeeded");
        var drafts = kind == "test_case"
            ? $"select count(*) from public.manual_test_case where project_id = '{scenario.Project:D}'"
            : $"select count(*) from public.checklist_item where project_id = '{scenario.Project:D}' and source = 'ai'";
        (await world.ScalarAsync<long>(drafts)).ShouldBeGreaterThan(0);
        openTransactions.ShouldBe([0L]);
        AssertRequest(stub.Requests.ShouldHaveSingleItem(), key);
        // The first paid call opened the project's budget with the platform's caps, and that is on the audit chain.
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' "
            + $"and action = 'healing_llm.budget_opened' and project_id = '{scenario.Project:D}'"))
            .ShouldBe(1);
    }

    private static void AssertRequest(TlsProviderStub.Received sent, string key)
    {
        sent.Method.ShouldBe("POST");
        sent.Path.ShouldBe("/inference/v1/messages");
        sent.Headers.Keys.Select(name => name.ToUpperInvariant()).ShouldBe(
            ["HOST", "CONTENT-TYPE", "CONTENT-LENGTH", "ACCEPT", "ANTHROPIC-VERSION", "USER-AGENT", "X-API-KEY"],
            ignoreOrder: true);
        sent.Headers["Host"].ShouldBe("provider.stub.test");
        sent.Headers["x-api-key"].ShouldBe(key);
        sent.Headers["anthropic-version"].ShouldBe("2023-06-01");
        using var body = JsonDocument.Parse(sent.Body);
        body.RootElement.EnumerateObject().Select(property => property.Name)
            .ShouldBe(["model", "max_tokens", "stream", "system", "messages", "output_config"]);
        body.RootElement.GetProperty("model").GetString().ShouldBe("claude-haiku-5-5");
        body.RootElement.GetProperty("output_config").EnumerateObject().Select(property => property.Name)
            .ShouldBe(["format"]);
    }

    private static async Task ConsentAloneAsync(GenerationEvalWorld world, string provider)
    {
        using var client = world.Api.CreateClient();
        var caller = TenancyApiFactory.Caller(org: world.Org, user: world.User);
        var requests = $"/v1/orgs/{world.Org:D}/healing/optin-requests";

        var requested = await client.SendAsync(
            HttpMethod.Post, requests, caller, new { provider, scope = new { all = true } }, Guid.NewGuid().ToString("N"));
        requested.Status.ShouldBe(HttpStatusCode.Created, requested.Body.ToString());
        var approved = await client.SendAsync(
            HttpMethod.Post,
            $"{requests}/{requested.Id():D}/approve",
            caller,
            new { test_data_only_acknowledged = true, sole_member_acknowledged = true },
            Guid.NewGuid().ToString("N"));

        approved.Status.ShouldBe(HttpStatusCode.OK, approved.Body.ToString());
        approved.Text("mode").ShouldBe("sole_member");
    }

    private static async Task<Guid> CreateAsync(GenerationEvalWorld world, EvalScenario scenario, string kind)
    {
        var profile = new
        {
            profile_id = scenario.Profile,
            version_no = scenario.ProfileVersion,
            source = scenario.ProfileSource,
        };
        object body = kind == "test_case"
            ? new { action = kind, checklist_item_ids = scenario.Items, role_profile_ref = profile }
            : new { action = kind, intake_id = scenario.Intake, feature_node_id = scenario.Node, role_profile_ref = profile };
        using var client = world.Api.CreateClient();

        var created = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{scenario.Project:D}/authoring/generations",
            TenancyApiFactory.Caller(org: world.Org, user: world.User),
            body,
            Guid.NewGuid().ToString("N"));

        created.Status.ShouldBe(HttpStatusCode.Accepted, created.Body.ToString());
        return created.Id("generation_id");
    }
}
