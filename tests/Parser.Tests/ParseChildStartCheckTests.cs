using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Parser.Tests;

/// <summary>
/// Reading reports is on unless a deployment switches it off, and a Worker that has it on starts only with a parse
/// child that can run.
/// </summary>
public sealed class ParseChildStartCheckTests
{
    [Fact]
    public void Default_Settings_Register_The_Queue_Route_The_Handlers_And_The_Start_Check()
    {
        var services = Compose(new Dictionary<string, string?>());

        services.ShouldContain(descriptor => descriptor.ImplementationType == typeof(ParseChildStartCheck));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(ParseArtifactTaskHandler));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(ParseRawReportHandler));
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(ReprocessReportHandler));

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<ParseRunnerOptions>>().Value.OutOfProcess.ShouldBeTrue();

        var tasks = provider.GetRequiredService<IOptions<TasksOptions>>().Value;

        TaskQueueRouting.QueueFor(tasks, EvidenceTaskTypes.ReportParse).ShouldBe(ParseQueueSettings.QueueName);
        tasks.Queues.ShouldContain(queue => queue.Name == ParseQueueSettings.QueueName);
    }

    [Fact]
    public async Task Switched_Off_Registers_No_Runner_And_Logs_That_Reports_Are_Not_Read()
    {
        var services = Compose(new Dictionary<string, string?>
        {
            [$"{ParseRunnerOptions.SectionName}:{nameof(ParseRunnerOptions.OutOfProcess)}"] = "false",
        });
        using var capture = new CapturingLoggerProvider();
        services.AddLogging(logging => logging.AddProvider(capture));

        services.ShouldNotContain(descriptor => descriptor.ImplementationType == typeof(ParseChildStartCheck));
        services.ShouldNotContain(descriptor => descriptor.ServiceType == typeof(ParseArtifactTaskHandler));

        using var provider = services.BuildServiceProvider();

        provider.GetService<IParseRunner>().ShouldBeNull();

        var notice = provider.GetServices<IHostedService>().ShouldHaveSingleItem();
        await notice.StartAsync(TestContext.Current.CancellationToken);

        var line = capture.Entries.ShouldHaveSingleItem();
        line.EventId.Id.ShouldBe(2455);
        line.Level.ShouldBe(LogLevel.Warning);
        line.Message.ShouldContain("will not be read");
    }

    [Fact]
    public async Task Missing_Child_Assembly_Refuses_Without_Starting_A_Run()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Evidgate.Parser.dll");
        var runner = new ScriptedRunner(failures: 0);

        var refusal = await Should.ThrowAsync<ParseChildUnavailableException>(
            () => Check(runner, missing).StartAsync(TestContext.Current.CancellationToken));

        refusal.ChildPath.ShouldBe(missing);
        refusal.Reason.ShouldContain("missing");
        runner.Runs.ShouldBe(0);
    }

    [Fact]
    public async Task Two_Failed_Runs_Then_A_Good_One_Starts_The_Worker()
    {
        var runner = new ScriptedRunner(failures: 2);

        await Check(runner, ChildRunner.ChildAssemblyPath()).StartAsync(TestContext.Current.CancellationToken);

        runner.Runs.ShouldBe(3);
    }

    [Fact]
    public async Task Three_Failed_Runs_Refuse_And_Name_The_Failure()
    {
        var child = ChildRunner.ChildAssemblyPath();
        var runner = new ScriptedRunner(failures: int.MaxValue);

        var refusal = await Should.ThrowAsync<ParseChildUnavailableException>(
            () => Check(runner, child).StartAsync(TestContext.Current.CancellationToken));

        runner.Runs.ShouldBe(3);
        refusal.Reason.ShouldContain(nameof(ParseRunFailureKind.WallClockExceeded));
        refusal.Message.ShouldContain(child);
    }

    [Fact]
    public async Task The_Built_Child_Passes_The_Check()
    {
        using var harness = new ParseRunnerHarness();
        using var runner = harness.RealChild();

        await Should.NotThrowAsync(
            () => Check(runner, ChildRunner.ChildAssemblyPath()).StartAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_Child_File_That_Cannot_Start_Refuses()
    {
        var notAnAssembly = Path.GetTempFileName();

        try
        {
            using var runner = new ChildProcessParseRunner(
                Options.Create(new ParseRunnerOptions { ChildPath = notAnAssembly }));

            var refusal = await Should.ThrowAsync<ParseChildUnavailableException>(
                () => Check(runner, notAnAssembly).StartAsync(TestContext.Current.CancellationToken));

            refusal.ChildPath.ShouldBe(notAnAssembly);
        }
        finally
        {
            File.Delete(notAnAssembly);
        }
    }

    private static ParseChildStartCheck Check(IParseRunner runner, string childPath) =>
        new(
            runner,
            Options.Create(new ParseRunnerOptions { ChildPath = childPath }),
            NullLogger<ParseChildStartCheck>.Instance,
            TimeProvider.System)
        {
            RetryDelay = TimeSpan.Zero,
        };

    /// <summary>The Worker's parse-runner seam plus the task-options binding the router reads.</summary>
    private static ServiceCollection Compose(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<TasksOptions>().Bind(configuration.GetSection(TasksOptions.SectionName));
        services.AddParseRunner(configuration);

        return services;
    }

    /// <summary>A runner that fails its first <c>failures</c> runs and succeeds afterwards.</summary>
    private sealed class ScriptedRunner(int failures) : IParseRunner
    {
        public int Runs { get; private set; }

        public Task<ParseRunResult> RunAsync(ParseRunRequest request, CancellationToken cancellationToken)
        {
            Runs++;

            return Task.FromResult<ParseRunResult>(Runs <= failures
                ? new ParseRunFailed(ParseRunFailureKind.WallClockExceeded, null, 0, 0)
                : new ParseRunSucceeded([], 0, 0, 0));
        }
    }
}
