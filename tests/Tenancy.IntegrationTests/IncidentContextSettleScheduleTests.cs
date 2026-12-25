using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The scheduling half of the context settle: the production mechanism elects one task per occurrence however many
/// workers fire at the same instant, and the module registers the schedule with the maintenance queue.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IncidentContextSettleScheduleTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>One occurrence of the five-minute cron, off every other sweep's minute.</summary>
    private static readonly DateTimeOffset FiresAt = new(2026, 2, 25, 2, 25, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture;

    public IncidentContextSettleScheduleTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Schedule_FiresOncePerOccurrence_WithTwoRunners()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var provider = StartHost(database);

        var schedules = provider.GetRequiredService<IScheduleRegistry>();
        schedules.Schedules.ShouldContain(
            schedule => schedule.Name == IncidentContextSettle.ScheduleName,
            "the module registers the context settle with the mechanism, not only in its own code");
        IncidentContextSettle.Cron.ShouldBe("*/5 * * * *");
        IncidentContextSettle.Schedule.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);

        var runner = provider.GetRequiredService<TaskScheduleRunner>();
        await Task.WhenAll(runner.RunOnceAsync(FiresAt, Token), runner.RunOnceAsync(FiresAt, Token));
        (await ScheduleRowsAsync(database)).ShouldBe([ExpectedRow]);

        await runner.RunOnceAsync(FiresAt, Token);
        (await ScheduleRowsAsync(database)).ShouldBe([ExpectedRow]);
    }

    private static string ExpectedRow =>
        $"{IncidentContextSettle.ScheduleName}|{IncidentContextSettle.TaskType}|{EvidgateSweeps.MaintenanceQueue}";

    private ServiceProvider StartHost(string database)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "50",
            [$"{TasksOptions.SectionName}:BatchSize"] = "50",
            [$"{TasksOptions.SectionName}:VisibilityTimeoutSeconds"] = "300",
            [$"{TasksOptions.SectionName}:ScheduleLookbackSeconds"] = "300",
            [$"{TasksOptions.SectionName}:WorkerConnectionString"] = _fixture.WorkerConnectionString(database),
        };

        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create(_fixture.AppConnectionString(database)));
        services.AddLogging();
        services.AddEvidgateTenancy();
        services.AddEvidgateTasks(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        services.AddIncidentContextSettle();

        // The fixture mints no login for the sweep role; the double opens a superuser connection and switches to it.
        services.RemoveAll<IWorkerSchedDataSource>();
        services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleSource(_fixture, database));
        return services.BuildServiceProvider();
    }

    private Task<IReadOnlyList<string>> ScheduleRowsAsync(string database) =>
        _fixture.ColumnAsync<string>(
            database,
            "select schedule_name || '|' || task_type || '|' || queue from public.task "
            + $"where schedule_name = '{IncidentContextSettle.ScheduleName}' order by fire_at");
}
