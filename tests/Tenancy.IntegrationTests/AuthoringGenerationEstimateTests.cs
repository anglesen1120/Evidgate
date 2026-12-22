using System.Globalization;
using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The estimate route: it quotes what a create would hold and writes nothing.</summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationEstimateTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    [Fact]
    public async Task MatchesReserve()
    {
        await using var world = await SeedWorldAsync(spy => spy.ReserveMicro = 1234);
        try
        {
            using var client = world.Api.CreateClient();

            var miss = await EstimateAsync(world, client);
            miss.Status.ShouldBe(HttpStatusCode.OK);
            miss.Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
            miss.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(1234);
            miss.Text("model_tier").ShouldBe("small");
            miss.Text("output_kind").ShouldBe("checklist");
            miss.Text("output_schema_version").ShouldBe("authoring-generation-checklist.v1");
            miss.Body.GetRawText().ShouldNotContain("small-model");

            var created = await client.SendAsync(HttpMethod.Post, GenerationsUrl(world), As(world), GenerationBody(world), NewKey());
            created.Status.ShouldBe(HttpStatusCode.Accepted);
            created.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(1234);
            await RunAsync(world, created.Id("generation_id"));

            var hit = await EstimateAsync(world, client);
            hit.Body.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
            hit.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(0);

            var again = await client.SendAsync(HttpMethod.Post, GenerationsUrl(world), As(world), GenerationBody(world), NewKey());
            again.Body.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
            again.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task NoWrites()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var created = await client.SendAsync(HttpMethod.Post, GenerationsUrl(world), As(world), GenerationBody(world), NewKey());
            await RunAsync(world, created.Id("generation_id"));
            var before = await SnapshotAsync(world);

            (await EstimateAsync(world, client)).Body.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
            (await SnapshotAsync(world)).ShouldBe(before);

            await SeedSettingsAsync(world, 1, "payment", "cart");
            before = await SnapshotAsync(world);
            (await EstimateAsync(world, client)).Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();

            (await SnapshotAsync(world)).ShouldBe(before);
            world.Spy.InvokeCalls.ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(null, false, "on")]
    [InlineData(AuthoringLlmRefusal.NotOptedIn, false, "off")]
    [InlineData(AuthoringLlmRefusal.NotOptedIn, true, "pending")]
    [InlineData(AuthoringLlmRefusal.KillSwitch, false, "unavailable")]
    [InlineData(AuthoringLlmRefusal.ProviderDisabled, false, "unavailable")]
    public async Task OptInField(AuthoringLlmRefusal? access, bool requested, string expected)
    {
        await using var world = await SeedWorldAsync(spy =>
        {
            spy.Access = access;
            spy.OptInRequested = requested;
        });
        try
        {
            using var client = world.Api.CreateClient();

            var answer = await EstimateAsync(world, client);

            answer.Status.ShouldBe(HttpStatusCode.OK);
            answer.Text("opt_in").ShouldBe(expected);
            answer.Body.GetProperty("cap_blocked").GetBoolean().ShouldBeFalse();
            (await GenerationsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(999L, true)]
    [InlineData(1000L, false)]
    public async Task CreditIsReportedAndNeverRefuses(long? available, bool blocked)
    {
        await using var world = await SeedWorldAsync(spy => spy.AvailableMicro = available);
        try
        {
            using var client = world.Api.CreateClient();

            var answer = await EstimateAsync(world, client);

            answer.Status.ShouldBe(HttpStatusCode.OK);
            answer.Body.GetProperty("cap_blocked").GetBoolean().ShouldBe(blocked);
            var reported = answer.Body.GetProperty("credits_available_micro");
            (reported.ValueKind == System.Text.Json.JsonValueKind.Null ? (long?)null : reported.GetInt64()).ShouldBe(available);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task MissingKey_Is503()
    {
        await using var world = await SeedWorldAsync(routed: false);
        try
        {
            using var client = world.Api.CreateClient();

            var answer = await EstimateAsync(world, client);

            answer.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
            ReasonOf(answer).ShouldBe("routing_unconfigured");
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task RefusesWhatACreateRefuses()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();

            var rebuild = await EstimateAsync(world, client, GenerationBody(world, action: "rebuild"));
            rebuild.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            ReasonOf(rebuild).ShouldBe("action_not_available");

            var missing = GenerationBody(world);
            missing["intake_id"] = Guid.CreateVersion7();
            ReasonOf(await EstimateAsync(world, client, missing)).ShouldBe("input_not_found");

            var profile = GenerationBody(world);
            profile["role_profile_ref"] = new { profile_id = Guid.CreateVersion7(), version_no = 1, source = "seed" };
            ReasonOf(await EstimateAsync(world, client, profile)).ShouldBe("profile_not_found");

            (await GenerationsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static string GenerationsUrl(World world) => $"/v1/projects/{world.Project:D}/authoring/generations";

    private static Task<ApiAnswer> EstimateAsync(World world, HttpClient client, object? body = null) =>
        client.SendAsync(HttpMethod.Post, GenerationsUrl(world) + "/estimate", As(world), body ?? GenerationBody(world));

    // Every row of the organization in every tenant table, as one string.
    private async Task<string> SnapshotAsync(World world)
    {
        var query = await Fixture.ScalarAsync<string>(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                select string_agg(format(
                           'select %L as name, count(*) || %L || coalesce(md5(string_agg(x::text, %L order by x::text)), %L) as rows from public.%I x where x.org_id = %L',
                           c.table_name, ':', '|', '', c.table_name, '{world.Org:D}'), ' union all ')
                  from information_schema.columns c
                  join information_schema.tables t using (table_schema, table_name)
                 where c.table_schema = 'public' and c.column_name = 'org_id' and t.table_type = 'BASE TABLE'
                """));
        return (await Fixture.ScalarAsync<string>(
            world.Database,
            $"select string_agg(name || '=' || rows, ';' order by name) from ({query}) snapshot"))!;
    }
}
