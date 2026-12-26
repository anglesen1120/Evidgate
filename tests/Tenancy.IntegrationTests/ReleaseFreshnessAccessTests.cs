// Who gets the freshness facts: a release or run of another project or organisation answers as an unknown id, and a
// caller without `decision:read` is refused before any of them is read.
using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.CancelRunTestData;
using static Tenancy.IntegrationTests.FreshnessSeed;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReleaseFreshnessAccessTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseFreshnessAccessTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task AnotherProjectsReleaseAndRun_AnswerTheUnknownId404()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var (release, run) = await JudgedReleaseAsync(world);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "sibling");
        var outsider = Service(world, sibling, "decision:read");
        var insider = Service(world, world.Project, "decision:read");

        Served(await ReadReleaseAsync(world, release, insider), "web").State.ShouldBe("current", "control: own project");
        (await ReadRunAsync(world, run, insider)).Status.ShouldBe(HttpStatusCode.OK, "control: own project");

        AssertUnknown(
            await ReadReleaseAsync(world, release, outsider),
            await ReadReleaseAsync(world, Guid.CreateVersion7(), outsider));
        AssertUnknown(
            await ReadRunAsync(world, run, outsider),
            await ReadRunAsync(world, Guid.CreateVersion7(), outsider));
    }

    [Fact]
    public async Task AnotherOrganisationsReleaseAndRun_AnswerTheUnknownId404()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        await using var rival = await RunCreationTests.StartAsync(_fixture, slug: "rival", database: world.Database, hosts: _hosts);
        var (release, run) = await JudgedReleaseAsync(rival);

        Served(await ReadReleaseAsync(rival, release), "web").State.ShouldBe("current", "control: its own organisation");
        (await ReadRunAsync(rival, run)).Status.ShouldBe(HttpStatusCode.OK, "control: its own organisation");

        AssertUnknown(
            await ReadReleaseAsync(world, release),
            await ReadReleaseAsync(world, Guid.CreateVersion7()));
        AssertUnknown(
            await ReadRunAsync(world, run),
            await ReadRunAsync(world, Guid.CreateVersion7()));
    }

    [Fact]
    public async Task CallerWithoutDecisionRead_IsRefused_WithNoneOfTheFacts()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var (release, run) = await JudgedReleaseAsync(world);
        // Both claims are a CI producer's: a claim outside that role empties the whole token and would refuse either way.
        var without = Service(world, world.Project, "run:create");
        var with = Service(world, world.Project, "run:create", "decision:read");

        Served(await ReadReleaseAsync(world, release, with), "web").State.ShouldBe("current", "control");
        (await ReadRunAsync(world, run, with)).Status.ShouldBe(HttpStatusCode.OK, "control");

        AssertRefused(
            await ReadReleaseAsync(world, release, without),
            await ReadReleaseAsync(world, Guid.CreateVersion7(), without));
        AssertRefused(
            await ReadRunAsync(world, run, without),
            await ReadRunAsync(world, Guid.CreateVersion7(), without));
    }

    private static Action<HttpRequestHeaders> Service(RunCreationTests.World world, Guid project, params string[] permissions) =>
        TenancyApiFactory.Resolved(serviceOrg: world.Org, serviceProject: project, servicePermissions: permissions);

    private static void AssertUnknown(ApiAnswer foreign, ApiAnswer unknown)
    {
        unknown.Status.ShouldBe(HttpStatusCode.NotFound, unknown.ErrorMessage);
        foreign.Status.ShouldBe(HttpStatusCode.NotFound, foreign.ErrorMessage);
        Envelope(foreign).ShouldBe(Envelope(unknown));
    }

    /// <summary>The permission refusal an unknown id gets: an error envelope and no other member.</summary>
    private static void AssertRefused(ApiAnswer known, ApiAnswer unknown)
    {
        known.Status.ShouldBe(HttpStatusCode.Forbidden, known.ErrorMessage);
        known.Body.EnumerateObject().Select(member => member.Name).ShouldBe(["error"]);
        Envelope(known).ShouldBe(Envelope(unknown));
    }

    /// <summary>A release with one judged component, and that component's run.</summary>
    private async Task<(Guid Release, Guid Run)> JudgedReleaseAsync(RunCreationTests.World world)
    {
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "access", "active", ("web", 'a'));
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var run = await BoundRunAsync(world, release, "web", 'a');
        var recorded = await DigestRecordedAtAsync(_fixture, world, release, "web");
        await FreezeAsync(_fixture, world.Database, world.Org, run, 1, recorded.AddHours(1));
        await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
        await ReleaseAggregationTests.AggregateAsync(world, release);

        return (release, run);
    }
}
