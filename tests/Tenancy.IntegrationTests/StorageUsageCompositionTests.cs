using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.StorageUsage;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Usage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.UsageRollupScheduleTests;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The storage roll-up's composition: the option defaults on and refuses a non-boolean value, the Worker registers
/// the daily schedule and its three handlers, and the Api composes none of the roll-up's services or tasks.
/// </summary>
[Trait("Category", "Docker")]
public sealed class StorageUsageCompositionTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public void Enabled_DefaultsToTrue_AndRefusesNonBoolean()
    {
        using (var provider = BuildOptionsProvider())
        {
            provider.GetRequiredService<IOptions<StorageUsageOptions>>().Value.Enabled.ShouldBeTrue();
        }

        var failure = Should.Throw<Exception>(() =>
        {
            using var provider = BuildOptionsProvider(("EVIDGATE:StorageUsage:Enabled", "not-a-bool"));
            _ = provider.GetRequiredService<IOptions<StorageUsageOptions>>().Value;
        });
        failure.Message.ShouldContain("Enabled", Case.Insensitive);
    }

    [Fact]
    public async Task WorkerComposition_RegistersScheduleAndThreeHandlers()
    {
        await using var provider = await BuildWorkerProviderAsync();

        var schedules = provider.GetRequiredService<IScheduleRegistry>().Schedules;
        schedules.ShouldContain(schedule =>
            schedule.Name == "evidence-storage-usage-scan"
            && schedule.Cron == "0 2 * * *"
            && schedule.TaskType == "evidence.storage_usage_scan"
            && schedule.Queue == EvidgateSweeps.MaintenanceQueue);

        var registry = provider.GetRequiredService<ITaskHandlerRegistry>();
        registry.TryGet("evidence.storage_usage_scan", out var scan).ShouldBeTrue();
        scan!.RequiresTenant.ShouldBeFalse("the scan spans tenants and runs without one");
        scan.OpensOwnTransactions.ShouldBeFalse();

        foreach (var taskType in new[] { "evidence.storage_usage_org", "evidence.storage_usage" })
        {
            registry.TryGet(taskType, out var invoker).ShouldBeTrue($"the handler {taskType} is composed");
            invoker!.RequiresTenant.ShouldBeTrue();
            invoker.OpensOwnTransactions.ShouldBeTrue("it opens and commits its own short tenant scopes");
        }
    }

    [Fact]
    public async Task ApiHost_DoesNotComposeStorageUsage()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);

        var schedules = api.Services.GetService<IScheduleRegistry>()?.Schedules;
        if (schedules is not null)
        {
            schedules.Any(schedule => schedule.Name == "evidence-storage-usage-scan").ShouldBeFalse();
        }

        var registry = api.Services.GetService<ITaskHandlerRegistry>();
        if (registry is not null)
        {
            foreach (var taskType in new[]
            {
                "evidence.storage_usage_scan",
                "evidence.storage_usage_org",
                "evidence.storage_usage",
            })
            {
                registry.TryGet(taskType, out _).ShouldBeFalse();
            }
        }

        api.Services.GetService(typeof(StorageUsageRollup)).ShouldBeNull();
        api.Services.GetService(typeof(StorageUsageStore)).ShouldBeNull();
        api.Services.GetService(typeof(StorageUsageScanTaskHandler)).ShouldBeNull();
        api.Services.GetService(typeof(StorageUsageOrgTaskHandler)).ShouldBeNull();
        api.Services.GetService(typeof(StorageUsageProjectTaskHandler)).ShouldBeNull();
    }

    private static ServiceProvider BuildOptionsProvider(params (string Key, string? Value)[] values)
    {
        var dictionary = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            dictionary[key] = value;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(dictionary).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddEvidenceStorageUsage();
        return services.BuildServiceProvider();
    }

    private async Task<ServiceProvider> BuildWorkerProviderAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "50",
            [$"{TasksOptions.SectionName}:BatchSize"] = "50",
            [$"{TasksOptions.SectionName}:VisibilityTimeoutSeconds"] = "300",
            [$"{TasksOptions.SectionName}:ScheduleLookbackSeconds"] = "300",
            [$"{TasksOptions.SectionName}:WorkerConnectionString"] = _fixture.WorkerConnectionString(database),
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(NpgsqlDataSource.Create(_fixture.AppConnectionString(database)));
        services.AddLogging();
        services.AddEvidgateTenancy();
        services.AddEvidgateTasks(config);
        services.RemoveAll<IWorkerSchedDataSource>();
        services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleDataSource(_fixture, database));
        services.AddUsageModule();
        services.AddEvidenceStorageUsage();
        return services.BuildServiceProvider();
    }
}
