using System.Net;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The one world every canary test class reads. Building it plants every class through its real route (a
/// minute or two), so it is built once per run and shared. It is never mutated after planting.
/// </summary>
internal static class CanaryWorldHolder
{
    private static readonly object Gate = new();
    private static Task<CanaryWorld>? _world;

    internal static Task<CanaryWorld> GetAsync(PostgresFixture postgres)
    {
        lock (Gate)
        {
            return _world ??= BuildAsync(postgres);
        }
    }

    /// <summary>The planters, in the order they run: the operator first, because its session pins the world's peppers.</summary>
    private static CanaryPlanter[] Planters() =>
        [new OperatorSettingsPlanter(), new ProjectTokensPlanter(), new IdentityPlanter(), new TrackerPlanter()];

    private static async Task<CanaryWorld> BuildAsync(PostgresFixture postgres)
    {
        var planters = Planters();
        var world = await CanaryWorld.CreateAsync(postgres, planters);
        foreach (var planter in planters)
        {
            try
            {
                await planter.PlantAsync(world);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                world.Ledger.Failures.Enqueue($"{planter.Name}: {failure}");
            }
        }

        foreach (var planter in planters)
        {
            try
            {
                await planter.ProveAsync(world);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                world.Ledger.Failures.Enqueue($"{planter.Name} proof: {failure}");
            }
        }

        // The organisation audit feed is a surface a customer admin can read, so it is read once, after every plant.
        var admin = await world.TenantAdminAsync();
        await world.SendAsync("org audit feed", admin, HttpMethod.Get, $"/v1/orgs/{admin.OrgId}/audit");
        await world.SendAsync("org audit export", admin, HttpMethod.Get, $"/v1/orgs/{admin.OrgId}/audit/export");

        // Planting is over: no listener or host may outlive it, and every test reads only what was captured.
        world.StopHost();
        foreach (var entry in world.Logs.Entries.Where(entry => entry.Level >= Microsoft.Extensions.Logging.LogLevel.Error))
        {
            world.Ledger.HostErrors.Enqueue($"{entry.Category}: {entry.Message} {entry.Exception}");
        }

        return world;
    }

    /// <summary>The replies of the answers with a status code of 400 or more (error answers).</summary>
    internal static IEnumerable<Reply> Errors(CanaryWorld world) => world.Ledger.Replies.Where(reply => (int)reply.Status >= (int)HttpStatusCode.BadRequest);
}
