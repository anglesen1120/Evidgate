using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Parser.Tests;

/// <summary>
/// The parse queue's composition: the runner's settings are checked at start, and with the flag on the parse task
/// types are routed to the queue whose claim holds the per-org cap.
/// </summary>
public sealed class ParseQueueRoutingTests
{
    /// <summary>
    /// The queue settings on the parse options are validated on start: a zero or above-64 value for the per-org cap
    /// or the slots refuses the Worker's boot, while 1 and 64 are accepted.
    /// </summary>
    [Theory]
    [InlineData(nameof(ParseRunnerOptions.PerOrgConcurrency), 0, false)]
    [InlineData(nameof(ParseRunnerOptions.PerOrgConcurrency), 65, false)]
    [InlineData(nameof(ParseRunnerOptions.PerOrgConcurrency), 1, true)]
    [InlineData(nameof(ParseRunnerOptions.PerOrgConcurrency), 64, true)]
    [InlineData(nameof(ParseRunnerOptions.Slots), 0, false)]
    [InlineData(nameof(ParseRunnerOptions.Slots), 65, false)]
    [InlineData(nameof(ParseRunnerOptions.Slots), 1, true)]
    [InlineData(nameof(ParseRunnerOptions.Slots), 64, true)]
    public void QueueSettings_AtOrOutsideTheRange_DecideStartupValidation(string setting, int value, bool accepts)
    {
        using var provider = BuildParseRunnerProvider(new Dictionary<string, string?>
        {
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.OutOfProcess)}"] = "true",
            [$"{ParseRunnerOptions.SectionName}:{setting}"] =
                value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        if (!accepts)
        {
            var failure = Should.Throw<OptionsValidationException>(
                () => provider.GetRequiredService<IStartupValidator>().Validate());
            failure.Message.ShouldContain($"EVIDGATE__PARSE__{setting.ToUpperInvariant()}");
            return;
        }

        Should.NotThrow(() => provider.GetRequiredService<IStartupValidator>().Validate());
        var resolved = provider.GetRequiredService<IOptions<ParseRunnerOptions>>().Value;
        var actual = setting == nameof(ParseRunnerOptions.PerOrgConcurrency)
            ? resolved.PerOrgConcurrency
            : resolved.Slots;
        actual.ShouldBe(value);
    }

    /// <summary>
    /// Flag on, the three child-parser task types are routed to the parse queue, and that queue takes the runner's
    /// slot count; flag off, nothing is routed and no parse-queue settings exist, so the in-process path is untouched.
    /// </summary>
    [Fact]
    public void QueueRouting_FlagOn_RoutesTheParseTypesToTheParseQueue()
    {
        var parseTaskTypes = new[]
        {
            EvidenceTaskTypes.Parse,
            EvidenceTaskTypes.ReportParse,
            ReprocessReportPayload.TaskType,
        };

        using var on = BuildQueueProvider(new Dictionary<string, string?>
        {
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.OutOfProcess)}"] = "true",
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.Slots)}"] = "3",
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.PerOrgConcurrency)}"] = "4",
        });

        var tasks = on.GetRequiredService<IOptions<TasksOptions>>().Value;

        foreach (var taskType in parseTaskTypes)
        {
            TaskQueueRouting.QueueFor(tasks, taskType).ShouldBe(ParseQueueSettings.QueueName);
        }

        tasks.Queues.Single(queue => queue.Name == ParseQueueSettings.QueueName).Concurrency.ShouldBe(3);
        on.GetRequiredService<ParseQueueSettings>().PerOrgConcurrency.ShouldBe(4);

        using var off = BuildQueueProvider(new Dictionary<string, string?>
        {
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.OutOfProcess)}"] = "false",
        });

        var offTasks = off.GetRequiredService<IOptions<TasksOptions>>().Value;
        offTasks.QueueRoutes.ShouldBeEmpty();
        offTasks.Queues.ShouldNotContain(queue => queue.Name == ParseQueueSettings.QueueName);
        off.GetService<ParseQueueSettings>().ShouldBeNull();
    }

    /// <summary>
    /// A deployment route that sends one of the child-parser task types anywhere but the parse queue would drop the
    /// per-org cap silently, so the composition refuses it rather than letting the row run uncapped.
    /// </summary>
    [Theory]
    [InlineData(EvidenceTaskTypes.Parse)]
    [InlineData(EvidenceTaskTypes.ReportParse)]
    [InlineData(ReprocessReportPayload.TaskType)]
    public void QueueRouting_RouteToAnotherQueue_IsRefused(string taskType)
    {
        using var provider = BuildQueueProvider(new Dictionary<string, string?>
        {
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.OutOfProcess)}"] = "true",
            [$"{TasksOptions.SectionName}:QueueRoutes:0:TaskType"] = taskType,
            [$"{TasksOptions.SectionName}:QueueRoutes:0:Queue"] = "elsewhere",
        });

        var failure = Should.Throw<OptionsValidationException>(
            () =>
            {
                _ = provider.GetRequiredService<IOptions<TasksOptions>>().Value;
            });
        failure.Message.ShouldContain("parse queue");
    }

    /// <summary>
    /// The Worker's parse-runner seam plus the task-options binding the router reads, so the tests can resolve the
    /// post-configured routes and their validation without booting a database host.
    /// </summary>
    /// <param name="settings">The in-memory configuration.</param>
    /// <returns>The provider over that composition.</returns>
    private static ServiceProvider BuildParseRunnerProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>(configuration);
        services.AddParseRunner(configuration);

        return services.BuildServiceProvider();
    }

    /// <summary>The queue routing seam: the task-options binding the router reads plus the runner composition.</summary>
    /// <param name="settings">The in-memory configuration.</param>
    /// <returns>The provider over that composition.</returns>
    private static ServiceProvider BuildQueueProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<TasksOptions>().Bind(configuration.GetSection(TasksOptions.SectionName));
        services.AddParseRunner(configuration);

        return services.BuildServiceProvider();
    }
}
