using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Application.Retention;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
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
/// The options group refuses a non-boolean value instead of binding it to false, and the Worker's
/// composition registers both schedules and their four handlers while the Api host composes none of them.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionCompositionTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public void NonBooleanDryRun_FailsOptionsBinding_NotSilentlyFalse()
    {
        var retention = Should.Throw<Exception>(() =>
        {
            using var provider = BuildSweepsProvider(("EVIDGATE:Retention:DryRun", "not-a-bool"));
            _ = provider.GetRequiredService<IOptions<RetentionJobOptions>>().Value;
        });
        retention.Message.ShouldContain("DryRun", Case.Insensitive);

        var sweep = Should.Throw<Exception>(() =>
        {
            using var provider = BuildSweepsProvider(("EVIDGATE:Sweep:DryRun", "not-a-bool"));
            _ = provider.GetRequiredService<IOptions<OrphanSweepOptions>>().Value;
        });
        sweep.Message.ShouldContain("DryRun", Case.Insensitive);
    }

    [Theory]
    [InlineData("Retention")]
    [InlineData("Sweep")]
    public void NonBooleanEnabled_FailsOptionsBinding_NotSilentlyFalse(string section)
    {
        var failure = Should.Throw<Exception>(() =>
        {
            using var provider = BuildSweepsProvider(($"EVIDGATE:{section}:Enabled", "not-a-bool"));
            if (section == "Retention")
            {
                _ = provider.GetRequiredService<IOptions<RetentionJobOptions>>().Value;
            }
            else
            {
                _ = provider.GetRequiredService<IOptions<OrphanSweepOptions>>().Value;
            }
        });
        failure.Message.ShouldContain("Enabled", Case.Insensitive);
    }

    [Fact]
    public void UnsetSwitches_DefaultToEnabledAndDryRun()
    {
        using var provider = BuildSweepsProvider();
        var retention = provider.GetRequiredService<IOptions<RetentionJobOptions>>().Value;
        var sweep = provider.GetRequiredService<IOptions<OrphanSweepOptions>>().Value;

        retention.Enabled.ShouldBeTrue();
        retention.DryRun.ShouldBeTrue();
        sweep.Enabled.ShouldBeTrue();
        sweep.DryRun.ShouldBeTrue();
    }

    [Fact]
    public async Task WorkerComposition_RegistersBothSchedulesAndFourHandlers()
    {
        await using var provider = await BuildWorkerProviderAsync();
        var schedules = provider.GetRequiredService<IScheduleRegistry>().Schedules;

        schedules.ShouldContain(schedule =>
            schedule.Name == "evidence-retention-scan"
            && schedule.Cron == "0 3 * * *"
            && schedule.TaskType == "evidence.retention_scan"
            && schedule.Queue == EvidgateSweeps.MaintenanceQueue);
        schedules.ShouldContain(schedule =>
            schedule.Name == "evidence-orphan-sweep"
            && schedule.Cron == "17 * * * *"
            && schedule.TaskType == "evidence.orphan_sweep_scan"
            && schedule.Queue == EvidgateSweeps.MaintenanceQueue);

        var registry = provider.GetRequiredService<ITaskHandlerRegistry>();
        foreach (var scanType in new[] { "evidence.retention_scan", "evidence.orphan_sweep_scan" })
        {
            registry.TryGet(scanType, out var invoker).ShouldBeTrue($"the scan {scanType} is registered");
            invoker!.RequiresTenant.ShouldBeFalse("the scan spans tenants and runs without one");
            invoker.OpensOwnTransactions.ShouldBeFalse();
        }

        foreach (var tenantType in new[] { "evidence.retention", "evidence.orphan_sweep" })
        {
            registry.TryGet(tenantType, out var invoker).ShouldBeTrue($"the tenant task {tenantType} is registered");
            invoker!.RequiresTenant.ShouldBeTrue();
            invoker.OpensOwnTransactions.ShouldBeTrue("it opens its own short scopes around the storage calls");
        }
    }

    [Fact]
    public async Task ApiHost_DoesNotComposeTheRetentionJob()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);

        var schedules = api.Services.GetService<IScheduleRegistry>()?.Schedules;
        if (schedules is not null)
        {
            schedules.Any(schedule => schedule.Name is "evidence-retention-scan" or "evidence-orphan-sweep")
                .ShouldBeFalse();
        }

        api.Services.GetService(typeof(ArtifactSweepStore)).ShouldBeNull(
            "the sweeps hold the sweep role's connection, which only the Worker composes");
        api.Services.GetService(typeof(ArtifactStoreCanary)).ShouldBeNull();
        api.Services.GetService(typeof(ArtifactDeletion)).ShouldBeNull();
        api.Services.GetService(typeof(ArtifactTenantScan)).ShouldBeNull();
        api.Services.GetService(typeof(OrphanSweepPage)).ShouldBeNull();
    }

    /// <summary>The options group alone, for the binding refusal tests.</summary>
    private static ServiceProvider BuildSweepsProvider(params (string Key, string? Value)[] values)
    {
        var config = BuildConfig(values);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddEvidenceArtifactSweeps();
        return services.BuildServiceProvider();
    }

    /// <summary>The Worker's composition of the retention job over real production registrations.</summary>
    private async Task<ServiceProvider> BuildWorkerProviderAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var values = new Dictionary<string, string?>(_store.Configuration(), StringComparer.Ordinal)
        {
            [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "50",
            [$"{TasksOptions.SectionName}:BatchSize"] = "50",
            [$"{TasksOptions.SectionName}:VisibilityTimeoutSeconds"] = "300",
            [$"{TasksOptions.SectionName}:ScheduleLookbackSeconds"] = "300",
            [$"{TasksOptions.SectionName}:WorkerConnectionString"] =
                _fixture.WorkerConnectionString(database),
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(NpgsqlDataSource.Create(_fixture.AppConnectionString(database)));
        services.AddLogging();
        services.AddEvidgateTenancy();
        services.AddEvidgateTasks(config);
        services.AddEvidgateOutbox();
        services.RemoveAll<IWorkerSchedDataSource>();
        services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleDataSource(_fixture, database));
        services.AddEvidgateObjectStorage();
        services.AddOptions<RetentionLimits>().BindConfiguration(RetentionLimits.SectionName);
        services.AddEvidenceArtifactSweeps();
        return services.BuildServiceProvider();
    }

    private static IConfiguration BuildConfig((string Key, string? Value)[] values)
    {
        var dictionary = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            dictionary[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(dictionary).Build();
    }
}
