using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One project admitted for hosted runs: a declared origin, an approved script revision linked to the project's
/// first case, and a one-case one-shard manifest uploaded through the real API host.
/// </summary>
internal sealed class HostedRunWorld
{
    internal const string ImageDigest =
        "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    internal const string Origin = "https://staging.example.com";

    private HostedRunWorld(
        PostgresTenancyFixture fixture,
        RunCreationTests tests,
        RunCreationTests.World world,
        RunCreationTests.SeededScript script,
        Guid revisionId,
        Guid manifestId,
        Guid originId)
    {
        Fixture = fixture;
        Tests = tests;
        World = world;
        Script = script;
        RevisionId = revisionId;
        ManifestId = manifestId;
        OriginId = originId;
    }

    internal PostgresTenancyFixture Fixture { get; }

    internal RunCreationTests Tests { get; }

    internal RunCreationTests.World World { get; }

    internal RunCreationTests.SeededScript Script { get; }

    internal Guid RevisionId { get; }

    internal Guid ManifestId { get; }

    internal Guid OriginId { get; }

    internal string Database => World.Database;

    internal Guid Org => World.Org;

    internal Guid Project => World.Project;

    internal Action<HttpRequestHeaders> Admin => World.Admin;

    internal HttpClient Client => World.Client;

    /// <summary>Configuration that admits hosted runs and names the runner image they pin.</summary>
    internal static Dictionary<string, string?> Admitted(int? queueTimeoutSeconds = null)
    {
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Hosted:AdmissionEnabled"] = "true",
            ["EVIDGATE:Hosted:RunnerImageDigest"] = ImageDigest,
        };
        if (queueTimeoutSeconds is { } timeout)
        {
            configuration["EVIDGATE:Hosted:QueueTimeoutSeconds"] = timeout.ToString(CultureInfo.InvariantCulture);
        }

        return configuration;
    }

    internal static async Task<HostedRunWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        IReadOnlyDictionary<string, string?>? configuration = null,
        string? database = null,
        int cases = 1,
        Action<IServiceCollection>? services = null)
    {
        var world = await RunCreationTests.StartAsync(
            fixture,
            cases: cases,
            configuration: configuration ?? Admitted(),
            database: database,
            services: services);
        await OpenSwitchAsync(fixture, world.Database);
        var tests = new RunCreationTests(fixture, hosts);
        var origin = await AddOriginAsync(world, Origin);
        origin.Status.ShouldBe(HttpStatusCode.Created, origin.ErrorMessage);
        var script = await tests.SeedScriptAsync(world, approved: true);
        var revisionId = await fixture.ScalarAsync<Guid>(
            world.Database,
            $"""
             select id from public.script_revision
              where org_id = '{world.Org:D}' and project_id = '{world.Project:D}' and script_id = '{script.Script:D}'
             """);
        var manifest = RunCreationTests.Manifest(world.SuiteRevision, [world.Cases[0]], variants: 1, shards: 1);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        var manifestId = await RunCreationTests.UploadAsync(world.Client, world.Admin, world.Project, manifest);
        return new HostedRunWorld(fixture, tests, world, script, revisionId, manifestId, origin.Id());
    }

    /// <summary>Opens the platform switch, which a fresh database leaves closed.</summary>
    internal static Task OpenSwitchAsync(PostgresTenancyFixture fixture, string database)
    {
        var operatorId = Guid.CreateVersion7();
        return fixture.ExecuteAsync(
            database,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{operatorId:D}', 'https://idp.example.test', '{operatorId:D}');
             insert into public.hosted_execution_switch (scope, is_open, reason, set_by)
             values ('platform', true, 'test setup', '{operatorId:D}')
             on conflict (scope) do update set is_open = true
             """);
    }

    internal static Task<ApiAnswer> AddOriginAsync(RunCreationTests.World world, string origin) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/hosted-origins",
            world.Admin,
            new { origin },
            NewKey());

    internal static Task<ApiAnswer> RemoveOriginAsync(HostedRunWorld hosted, Guid originId) =>
        hosted.Client.SendAsync(
            HttpMethod.Delete,
            $"/v1/projects/{hosted.Project}/hosted-origins/{originId:D}",
            hosted.Admin);

    /// <summary>The request body of a valid hosted run, with any member replaced or removed by the caller.</summary>
    internal JsonObject Body() => new()
    {
        ["manifest_id"] = ManifestId.ToString(),
        ["components"] = new JsonObject { ["api"] = JobSpecSamples.AppDigest },
        ["script_revision_id"] = RevisionId.ToString(),
        ["content_hash"] = Script.Hash,
        ["origin_id"] = OriginId.ToString(),
    };

    internal static Task<ApiAnswer> PostAsync(
        HostedRunWorld hosted,
        object body,
        string? key = null,
        Action<HttpRequestHeaders>? caller = null) =>
        hosted.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{hosted.Project}/hosted-runs",
            caller ?? hosted.Admin,
            body,
            key ?? NewKey());

    internal Task<ApiAnswer> CreateAsync(string? key = null, Action<HttpRequestHeaders>? caller = null) =>
        PostAsync(this, Body(), key, caller);

    internal static async Task<JsonElement> GetRunAsync(HostedRunWorld hosted, Guid runId, Action<HttpRequestHeaders>? caller = null)
    {
        var answer = await hosted.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/runs/{runId:D}",
            caller ?? hosted.Admin);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        return answer.Body;
    }

    /// <summary>Counts every row a hosted-run request could leave behind under the project's organization.</summary>
    internal async Task<Dictionary<string, long>> RowCountsAsync()
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, sql) in RowQueries())
        {
            counts[name] = await Fixture.ScalarAsync<long>(Database, sql);
        }

        return counts;
    }

    // The database is shared between classes, so every count is held to this world's organization.
    internal IEnumerable<(string Name, string Sql)> RowQueries()
    {
        var own = $"where org_id = '{Org:D}'";
        yield return ("run", $"select count(*) from public.run {own}");
        yield return ("planned_execution", $"select count(*) from public.planned_execution {own}");
        yield return ("producer_slot", $"select count(*) from public.producer_slot {own}");
        yield return ("job", $"select count(*) from public.job {own}");
        yield return ("job_spec", $"select count(*) from public.job_spec {own}");
        yield return ("hosted_run_request", $"select count(*) from public.hosted_run_request {own}");
        yield return ("script_run_pin", $"select count(*) from public.script_run_pin {own}");
        yield return ("script_run_pending", $"select count(*) from public.script_run_pending {own}");
        yield return ("outbox", $"select count(*) from public.outbox {own} and task_type <> 'release.activated'");
        yield return ("audit", $"select count(*) from public.audit_log {own} and action = 'hosted_run.create'");
    }

    /// <summary>Asserts the request wrote no run, job, spec, pin, request, outbox or audit row.</summary>
    internal async Task AssertWroteNothingAsync()
    {
        foreach (var (name, count) in await RowCountsAsync())
        {
            count.ShouldBe(0, name);
        }
    }

    internal async ValueTask DisposeAsync() => await World.DisposeAsync();
}
