using Evidgate.BuildingBlocks.Persistence.Idempotency;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Persistence.Secrets;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Infrastructure;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace Evidgate.Modules.Healing;

/// <summary>
/// Composition seam of the Healing module: internal by design and reached through <c>InternalsVisibleTo</c>.
/// </summary>
internal static class HealingModule
{
    /// <summary>Registers the module's services in the calling host.</summary>
    /// <param name="services">The host's collection.</param>
    /// <param name="configuration">The host configuration the <c>Healing</c> sections are bound from.</param>
    /// <param name="environment">
    /// The host environment: it decides what an unset provider means and whether the mock adapter may be registered at all.
    /// </param>
    public static IServiceCollection AddHealingModule(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        // The V1 clamp: `Healing:Apply` (absent or false in every shipped configuration, because V1 runs shadow
        // healing) is the only thing that lets `enabled` be set. A section of its own, like the Identity module's
        // `Identity:CustomRoles`.
        services.AddOptions<HealingOptions>()
            .Bind(configuration.GetSection(HealingOptions.SectionName))
            .ValidateDataAnnotations();
        services.TryAddSingleton<IHealingApplyPolicy, HealingApplyPolicy>();

        services.AddEvidgateDbContext<HealingDbContext>(typeof(HealingDbContext).Assembly);
        AddIncidentPipeline(services);
        services.TryAddScoped<HealingSwitchStore>();
        services.TryAddScoped<IncidentReadStore>();
        services.TryAddScoped<HealingCandidateReadStore>();
        services.TryAddScoped<HealingOptInStore>();

        // The one writer of an AI credit balance: entry, account and usage ledger row in the caller's transaction.
        services.TryAddScoped<AiCreditWriter>();
        services.TryAddScoped<IAiCreditMeter, AiCreditMeter>();
        services.TryAddScoped<IPlanAiCreditGrant, PlanAiCreditGrant>();

        // The Contracts seam other modules resolve to ask "may healing act for this project?".
        services.TryAddScoped<IHealingAvailabilityResolver, HealingAvailabilityResolver>();

        // The cost read's token seam: what one org's attempts spent in a month, answered from this module's own
        // ledger instead of letting another module read `healing_llm_call`.
        services.TryAddScoped<IHealingTokenUsage, HealingTokenUsageReader>();
        services.TryAddScoped<IAuthoringCallCostReader, AuthoringCallCostReader>();

        // The operator's only writer of the platform row and the read behind the console, both used by the ingress.
        services.TryAddSingleton<HealingSystemSwitchWriter>();
        services.TryAddSingleton<HealingSystemSwitchReader>();

        services.AddEvidgateSecrets(configuration);
        services.TryAddScoped<IAuthoringLlmGateway, AuthoringLlmGateway>();
        AddHealingLlmGateway(services, configuration, environment);
        AddAiSettings(services, configuration);

        return services;
    }

    /// <summary>
    /// An incident's life: recorded from a frozen revision, captured, labelled by rule, its context settled, and read
    /// back as an earlier similar one. Candidate generation reads the retrieval and keeps what it finds beside a candidate.
    /// </summary>
    private static void AddIncidentPipeline(IServiceCollection services)
    {
        services.TryAddScoped<IIncidentRecorder, IncidentRecorder>();
        services.TryAddScoped<RecordIncidentsForEvidenceRevisionHandler>();
        services.TryAddScoped<CaptureIncidentContextHandler>();
        // The page outline: one loader for the capture's masking report and for later readers of the incident.
        services.TryAddSingleton<IncidentSnapshotLoader>();
        services.TryAddSingleton<IIncidentSnapshotReader, IncidentSnapshotReader>();
        services.TryAddScoped<IIncidentContextStore, IncidentContextStore>();
        services.TryAddScoped<EvaluateIncidentRulesHandler>();
        services.TryAddScoped<IIncidentLabelStore, IncidentLabelStore>();
        services.TryAddScoped<IIncidentSettleStore, IncidentSettleStore>();
        services.TryAddScoped<SettleRunIncidentsHandler>();
        services.TryAddScoped<IIncidentContextGate, IncidentContextGate>();
        services.AddIncidentContextSettle();
        services.TryAddScoped<IIncidentRetrievalStore, IncidentRetrievalStore>();
        services.TryAddScoped<IRetrievalQuery, IncidentRetrievalQuery>();

        // The capture enqueues the incident's rule task in its own transaction; the writer needs only the app-role
        // data source, so the Api composes it without the Worker's queue.
        services.TryAddSingleton<ITaskQueueWriter, TaskQueueWriter>();
        services.TryAddSingleton(IncidentFingerprintRegistry.Default);
        services.AddIncidentFingerprintBackfill();

        // Verified failures become incidents off the request path: the dispatcher hands this module its own delivery of
        // the frozen-evidence event, whose consumer enqueues one record_incidents task per revision.
        services.AddEvidgateIdempotency();
        services.AddOutboxSubscription(EvidenceRevisionFrozenContract.OutboxTaskType, IncidentTasks.EvidenceRevisionFrozen);
        services.AddTaskHandler<EvidenceRevisionFrozenPayload, IncidentFreezeTaskHandler>();
        services.AddTaskHandler<RecordIncidentsPayload, RecordIncidentsTaskHandler>();
        // Each new incident's context capture follows its outbox event on a task of its own, so the recorder stays idempotent.
        services.AddTransactionlessTaskHandler<IncidentCreatedPayload, IncidentCreatedTaskHandler>();
        // A capture that stored a context enqueues the incident's first rule label on a task of its own.
        services.AddTaskHandler<EvaluateIncidentRulesPayload, EvaluateIncidentRulesTaskHandler>();
        AddCandidateGeneration(services);
    }

    /// <summary>A label written by any path asks for the incident's locator candidates on a task of its own.</summary>
    private static void AddCandidateGeneration(IServiceCollection services)
    {
        services.TryAddScoped<ICandidateWriteStore, CandidateWriteStore>();
        services.TryAddScoped<CandidatePreparer>();
        services.TryAddScoped<CandidateMinter>();
        // The permit-all default: nothing limits healing per organization yet.
        services.TryAddScoped<IHealingQuota, UnlimitedHealingQuota>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddOutboxSubscription(IncidentTasks.IncidentLabeled, IncidentTasks.GenerateCandidates);
        services.AddTransactionlessTaskHandler<GenerateCandidatesPayload, GenerateCandidatesTaskHandler>();
    }

    /// <summary>
    /// What staff change at run time: the model group with the provider key, the daily ceiling, and the model catalog
    /// this deployment installed. The gateway takes all of them from the published revision at each admission.
    /// </summary>
    private static void AddAiSettings(IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<AiModelCatalogOptions>()
            .Bind(configuration.GetSection(AiModelCatalogOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AiModelCatalogOptions>, AiModelCatalogOptionsValidator>();
        services.TryAddSingleton<AiModelCatalog>();
        services.TryAddSingleton<AiProviderKeyCheck>();
        services.TryAddSingleton<AiSettingsCheck>();
        services.TryAddScoped<IAiCallAdmission, AiCallAdmission>();

        services.AddPlatformSettings();
        services.AddPlatformSettingsGroup(provider => AiSettingsGroups.Models(provider, configuration));
        services.AddPlatformSettingsGroup(AiSettingsGroups.Spend);
    }

    /// <summary>
    /// The provider-adapter seam and its gateway. Which adapter runs is deployment configuration — the mock is registered
    /// only in Development, the HTTP adapter needs a base address and a key, and a host that names neither runs the
    /// disabled adapter so no call can be placed by accident.
    /// </summary>
    private static void AddHealingLlmGateway(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Defaults live in code: there is no configuration key for this slice.
        services.AddOptions<HealingLlmOptions>();
        services.TryAddSingleton(HealingLlmConnector.SystemResolver);

        // The daily budget roll runs as the sweep role through an owner function; `AddTaskSchedule` is idempotent per
        // host and the schedule's unique (schedule_name, fire_at) key makes one fire run once.
        services.TryAddSingleton<IWorkerSchedDataSource, WorkerSchedDataSource>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddTaskHandler<HealingLlmBudgetResetPayload, HealingLlmBudgetResetTaskHandler>();
        services.AddTaskSchedule(HealingLlmBudgetResetSweeps.Reset);

        // The reaper refunds holds whose call outlived its whole gateway budget, as the sweep role through the owner
        // function; the per-row refund runs in its own short tenant transaction on the module's meter.
        services.AddTaskHandler<AiCreditReserveReaperPayload, AiCreditReserveReaperTaskHandler>();
        services.AddTaskSchedule(AiCreditReserveReaperSweeps.Reaper);

        // The selected kind is settled before validation runs, so a host that states a provider it may not run refuses to
        // start naming the key. The group is validated on start as well as by the host's own materialisation.
        services
            .AddOptions<HealingProviderOptions>()
            .Bind(configuration.GetSection(HealingProviderOptions.SectionName))
            .PostConfigure<IHostEnvironment>((options, host) =>
                options.Kind = HealingProviderSelection.Resolve(options.Provider, host))
            .ValidateOnStart();
        // The validator and the post-configuration read the environment from the container; a composition that did not
        // register one (a test) gets the one this module was composed for.
        services.TryAddSingleton(environment);
        services.AddSingleton<IValidateOptions<HealingProviderOptions>, HealingProviderOptionsValidator>();

        // The mock never ships: its registration exists only in Development, so a composed production container cannot
        // resolve it even if a stray configuration value asked for it (the boot validator refuses that value as well).
        if (environment.IsDevelopment())
        {
            services.AddKeyedSingleton<IHealingLlmProvider, MockHealingLlmProvider>(HealingProviderKind.Mock);
        }

        // One seam for every kind. The disabled adapter is the default, so an unselected provider answers with an error
        // result instead of reaching a network.
        services.AddTransient<IHealingLlmProvider>(ProviderFor);

        // Every attempt is recorded through the module's tenant Dapper path, so all three are scoped like the switch
        // store; the gateway reserves the period budget before it places a call, through the same seam.
        services.TryAddSingleton<IRedactionPipeline, RedactionPipeline>();
        services.TryAddScoped<HealingLlmCallRecorder>();
        services.TryAddScoped<AiSpendCap>();
        services.TryAddScoped<AiTransferIntentStore>();
        services.TryAddScoped<AiTransferIntentResolver>();
        services.TryAddSingleton<ITaskAlertSink, LoggingTaskAlertSink>();
        services.TryAddScoped<HealingLlmBudgetLedger>();
        services.TryAddScoped<HealingLlmTransactions>();
        services.TryAddScoped<HealingLlmGateway>();

        // The wrapper every caller puts untrusted content through before it becomes a request payload: stateless, so one instance serves all.
        services.TryAddSingleton<IPromptContextBuilder, PromptContextBuilder>();

        // The time budget lives in the pipeline, so the client timeout is infinite: a finite client timeout would abort
        // the whole pipeline — including a retry — before the per-attempt timeout inside it could ever fire. The
        // handler follows the Identity precedent: no redirect (a redirect would leave the configured endpoint) and a
        // connection lifetime that keeps DNS fresh in a client that lives as long as the host. The adapter reads the body
        // itself under a byte cap, so the client's own buffer limit is not what bounds it.
        // The key check shares the transport rules and has no resilience handler: it is one request, never repeated.
        SecureProviderClient(
            services.AddHttpClient(HealingLlmHttpClients.KeyCheck, ConfigureProviderClient), environment);
        SecureProviderClient(services.AddHttpClient<HttpHealingLlmProvider>(ConfigureProviderClient), environment)
            .AddResilienceHandler(HealingLlmHttpClients.Pipeline, (builder, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<IOptions<HealingLlmOptions>>().Value;

                // Order is outermost first: the total budget wraps the retry, and the per-attempt timeout sits inside
                // it, so a slow attempt is bounded on its own and the whole call is bounded on top.
                builder.AddTimeout(options.TotalTimeout);

                // The call is a POST, and the strategy itself has no method filter, so nothing is retried by default:
                // it is added only when a host opts in with a positive count (Polly's retry strategy requires at least
                // one attempt). Its ShouldHandle covers only the transient failures — HttpRequestException,
                // TimeoutRejectedException, 408/429/5xx — so a permanent status is never sent twice. Jitter has no
                // effect on a constant delay; it is set so a later exponential backoff is jittered without a second edit.
                if (options.MaxTransportRetries > 0)
                {
                    builder.AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = options.MaxTransportRetries,
                        Delay = TimeSpan.FromMilliseconds(200),
                        BackoffType = DelayBackoffType.Constant,
                        UseJitter = true,
                    });
                }

                builder.AddTimeout(options.AttemptTimeout);
            });
    }

    private static void ConfigureProviderClient(IServiceProvider provider, HttpClient client)
    {
        client.Timeout = Timeout.InfiniteTimeSpan;

        // A base address that does not parse leaves the client unconfigured: the request then fails as an error
        // result instead of taking the host down on the first call. A booted host has a validated one.
        var options = provider.GetRequiredService<IOptions<HealingProviderOptions>>().Value;
        if (Uri.TryCreate(options.BaseAddress, UriKind.Absolute, out var baseAddress))
        {
            client.BaseAddress = baseAddress;
        }
    }

    /// <summary>The transport rules every request to the provider passes, whichever client sends it.</summary>
    private static IHttpClientBuilder SecureProviderClient(IHttpClientBuilder client, IHostEnvironment environment) =>
        client
            // Outside Development the connection also judges the address it really uses, not only the configured name.
            .ConfigurePrimaryHttpMessageHandler(provider => HealingLlmConnector.CreateHandler(
                pinPublicAddresses: !environment.IsDevelopment(),
                provider.GetRequiredService<HealingHostResolver>()))

            // Outermost: a request that is not for the configured endpoint is refused before a key is resolved for it.
            .AddHttpMessageHandler(provider => new HealingLlmEgressHandler(
                provider.GetRequiredService<IOptions<HealingProviderOptions>>().Value))

            // Next, so the key is read and presented once per call and a refused key is not retried by the
            // pipeline. The handler keeps no copy of it.
            .AddHttpMessageHandler(provider => new HealingLlmApiKeyHandler(
                provider.GetRequiredService<ISecretProvider>(),
                provider.GetRequiredService<IOptions<HealingProviderOptions>>().Value));

    /// <summary>
    /// The adapter the settled kind names. A mock asked for outside Development has no registration to resolve, so the
    /// composition fails closed rather than running test scaffolding in production.
    /// </summary>
    /// <param name="services">The provider the adapter is resolved from.</param>
    /// <returns>The provider adapter the gateway calls.</returns>
    private static IHealingLlmProvider ProviderFor(IServiceProvider services)
    {
        var kind = services.GetRequiredService<IOptions<HealingProviderOptions>>().Value.Kind;

        return kind switch
        {
            HealingProviderKind.Http => services.GetRequiredService<HttpHealingLlmProvider>(),
            HealingProviderKind.Mock => services.GetRequiredKeyedService<IHealingLlmProvider>(HealingProviderKind.Mock),
            _ => new DisabledHealingLlmProvider(),
        };
    }
}
