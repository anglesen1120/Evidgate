using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;

/// <summary>
/// Composition seam of the out-of-process parse runner (06.3.6-T1.3/T1.4, 06.3.6 §7), kept out of
/// <see cref="Evidgate.Modules.Evidence.EvidenceModule"/> because the capability it registers is <em>spawning processes</em>: only the
/// Worker may hold it, and the Api must never be able to resolve <see cref="IParseRunner"/> at all
/// (06.3.6 review, security finding: the Api process must not carry a process-spawn capability). Its one consumer,
/// the <c>artifact_parse</c> task handler, is registered here for the same reason: a handler is resolvable where its
/// runner is, so the Api can neither resolve the runner nor claim the task.
/// <para>
/// <c>EVIDGATE__PARSE__OUTOFPROCESS</c> (on by default) decides registration, not a runtime branch: with the flag off
/// neither the runner nor the handler is registered, a start line says reports will not be read, and the in-process
/// <c>IParsing</c> path is the only one — the rollback. The options are bound in both hosts (<c>EvidenceModule</c>, because <c>complete</c> reads the
/// switch to schedule the task) so the flag-off composition still exposes the documented defaults (<c>ChildPath</c>,
/// <c>CpuSeconds</c>, …) and the flag-on runner resolves them from configuration. Their data annotations are
/// validated on start by <c>AddParseRunner</c> itself, so a zero or out-of-range queue setting refuses the boot.
/// </para>
/// </summary>
internal static class ParseRunnerServiceCollectionExtensions
{
    /// <summary>The task types this runner's handlers consume; they route to the fair parse queue when the flag is on.</summary>
    private static readonly string[] ParseTaskTypes =
    [
        EvidenceTaskTypes.Parse,
        EvidenceTaskTypes.ReportParse,
        ReprocessReportPayload.TaskType,
    ];
    /// <summary>
    /// Registers the runner options and, with the flag on, the one out-of-process implementation, its start check and
    /// its consumers; with the flag off, only the start line that says reports will not be read. Call it before the
    /// task queue's hosted services and the health probe are registered, so the check runs first.
    /// </summary>
    /// <param name="services">The Worker's service collection.</param>
    /// <param name="configuration">
    /// The Worker's configuration, read only for the switch that decides <em>what</em> is registered
    /// (<c>EVIDGATE__PARSE__OUTOFPROCESS</c>); every other runner setting is bound lazily through
    /// <c>BindConfiguration</c>.
    /// </param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddParseRunner(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<ParseRunnerOptions>()
            .BindConfiguration(ParseRunnerOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (configuration.GetValue(ParseRunnerOptions.OutOfProcessKey, defaultValue: true))
        {
            services.TryAddSingleton<IParseRunner, ChildProcessParseRunner>();
            services.TryAddSingleton(TimeProvider.System);
            services.AddHostedService<ParseChildStartCheck>();

            // 06.3.6-T1.4: the handler travels with the runner, not with the module. A task handler is registered by
            // its own type and the consumer claims exactly the types it holds, so the Api — which composes the module
            // but never this extension — can neither resolve the runner nor claim or run an `artifact_parse` row. With
            // the flag off neither is registered and such rows stay `queued` for the in-process rollback (06.3.6 §11).
            services.AddTaskHandler<ParseArtifactPayload, ParseArtifactTaskHandler>();

            // The raw-report mapping parses the same untrusted XML, so it travels with the runner for the same reason:
            // the Api can neither parse a report nor claim a `raw_report_parse` row.
            services.AddTransactionlessTaskHandler<ParseRawReportPayload, ParseRawReportHandler>();

            // A reprocess re-parses the same bytes with the same child, so it is composed here too: neither the Api nor
            // a host without a process-spawn capability can claim or run an `ingest.reprocess_report` row.
            services.AddTransactionlessTaskHandler<ReprocessReportPayload, ReprocessReportHandler>();

            AddParseQueue(services);
        }
        else
        {
            services.AddHostedService<ParseReadingDisabledNotice>();
        }

        return services;
    }

    private static void AddParseQueue(IServiceCollection services)
    {
        services.TryAddSingleton(provider => new ParseQueueSettings(
            provider.GetRequiredService<IOptions<ParseRunnerOptions>>().Value.PerOrgConcurrency));

        // The three parse types get a route of their own, and only of their own: a deployment route that sends one
        // elsewhere stays, and is refused by the validator below rather than silently dropping the per-org cap.
        // The parse queue takes this worker's slot count instead of the default queue's concurrency.
        services
            .AddOptions<TasksOptions>()
            .PostConfigure<IOptions<ParseRunnerOptions>>((options, parse) =>
            {
                foreach (var taskType in ParseTaskTypes)
                {
                    if (options.QueueRoutes.All(route =>
                        !string.Equals(route.TaskType, taskType, StringComparison.Ordinal)))
                    {
                        options.QueueRoutes.Add(new QueueRouteOptions { TaskType = taskType, Queue = ParseQueueSettings.QueueName });
                    }
                }

                options.Queues.RemoveAll(queue =>
                    string.Equals(queue.Name, ParseQueueSettings.QueueName, StringComparison.Ordinal));
                options.Queues.Add(new QueueOptions { Name = ParseQueueSettings.QueueName, Concurrency = parse.Value.Slots });
            })
            .Validate(
                options => ParseTaskTypes.All(taskType => string.Equals(
                    TaskQueueRouting.QueueFor(options, taskType),
                    ParseQueueSettings.QueueName,
                    StringComparison.Ordinal)),
                "EVIDGATE__TASKS__QUEUEROUTES must route artifact_parse, raw_report_parse and ingest.reprocess_report to the parse queue");
    }
}
