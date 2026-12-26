using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Application.Import;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Application.ManualRuns;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring;

/// <summary>
/// Composition seam of the Authoring module (13.1.1-T1.3/T1.4, 00 §5.5): internal by design and reached through
/// <c>InternalsVisibleTo</c>, exactly like <c>CatalogModule</c>. Both hosts register it (<c>ApiHost.CreateBuilder</c>,
/// <c>WorkerHost.CreateBuilder</c>) because Mediator registers the handlers in each; only the Api maps the routes
/// (<c>Endpoints.AuthoringEndpoints.MapAuthoringEndpoints</c> in <c>ApiHost.BuildApp</c>), so a test constructs the
/// module through this method exactly as the hosts do.
/// </summary>
internal static class AuthoringModule
{
    /// <summary>Registers the module's write model, its one writer and the code allocator.</summary>
    /// <param name="services">The calling host's collection.</param>
    public static IServiceCollection AddAuthoringModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // A host running with InvariantGlobalization=true has string.Normalize(FormC) as a silent no-op — every
        // authoring text column would then store whatever spelling the caller sent, and the composed-equals-decomposed
        // rule would silently stop holding. Fail at composition, not at the first write.
        AuthoringText.EnsureNfcSupported();

        // 13.1.1-T1.3: the EF Core 10 write model of the five tables of migration 0039 (00 §5.5 C4).
        services.AddEvidgateDbContext<AuthoringDbContext>(typeof(AuthoringDbContext).Assembly);

        // 13.1.1-T1.4: the only code path that mutates an entity or appends an authoring_version row, exposed to the
        // other modules through the contracts interface (13.1.2's apply, 13.3.1's generation).
        services.TryAddScoped<AuthoringVersionWriter>();
        services.TryAddScoped<IAuthoringVersionWriter, AuthoringVersionWriterContract>();

        // The requirement head writer and its scoped reads (migration 0132); routes consume it with later tasks.
        services.TryAddScoped<RequirementWriter>();

        // 13.1.1-T1.3: the per-project manual case code allocator (§4, AC4).
        services.TryAddScoped<AuthoringCodeAllocator>();

        // 13.1.1-T1.2: contracts/schemas/authoring-steps.v1.json is validated through Corvus; the compiled schema set is
        // built on first use, so a host that never writes a case pays nothing at start-up.
        services.TryAddEvidgateContractValidation();
        services.TryAddSingleton(provider =>
            new Lazy<ContractSchemaSet>(() => provider.GetRequiredService<ContractSchemaSet>()));
        services.TryAddScoped<ManualCaseStepsValidator>();

        // 13.1.1-T2.2: the C2 pipeline's validation stage resolves IEnumerable<IValidator<TMessage>>.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidator<CreateNodeCommand>, CreateNodeCommandValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidator<UpdateNodeCommand>, UpdateNodeCommandValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidator<ReorderNodesCommand>, ReorderNodesCommandValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidator<DeleteNodeCommand>, DeleteNodeCommandValidator>());

        // 13.1.1-T5.4: route 25's two application services — the importer (whole file or nothing, one batch id) and the
        // exporter (one read-only walk of the tree). Both are stateless over the caller's open tenant scope, so they take
        // the same lifetime as the writer and the allocator above.
        services.TryAddScoped<AuthoringImporter>();
        services.TryAddScoped<AuthoringExporter>();

        // 13.1.1-T5.2: reading an XLSX workbook means reading a zip under caps, which is the 06.3.1 parser profile's job
        // (IParsing, the sanctioned module-to-module route: .Contracts only, 00 §5.5 C7). It is resolved LAZILY, exactly
        // like the contract schema set above, so a host that composes Authoring without Evidence starts and serves CSV and
        // JSON imports; in such a host — and in one whose parser refuses the archive — an XLSX upload answers the 422
        // `unsupported_format` the route already has for an unknown token, never a 500 and never a silent CSV reading.
        services.TryAddSingleton(provider => new Lazy<IParsing?>(() => provider.GetService<IParsing>()));

        // The requirement intake: the planner judges a request before any write, the resolver reads the caps section
        // (absent members keep the decided defaults, an out-of-range member stops the host at start).
        services.AddOptions<IntakeCapsOptions>().BindConfiguration(IntakeCapsOptions.SectionName).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<IntakeCapsOptions>, IntakeCapsOptionsValidator>());
        services.TryAddSingleton<IntakeCapsResolver>();
        services.TryAddScoped<IntakePlanner>();

        // The script generation caps: absent members keep the decided defaults, an out-of-range member stops the host
        // at start; the context route reports them and the register route enforces the step cap.
        services.AddOptions<ScriptGenerationCapsOptions>().BindConfiguration(ScriptGenerationCapsOptions.SectionName).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ScriptGenerationCapsOptions>, ScriptGenerationCapsOptionsValidator>());
        services.TryAddSingleton<ScriptGenerationCapsResolver>();

        // The report snapshot: the registry of section builders (a section is a registration, not a code path in the
        // job), the source read and the table. The build job itself is registered by the Worker only.
        services.TryAddSingleton<ReportSectionRegistry>();
        services.AddReportSectionBuilders();
        services.TryAddScoped<TestReportSourceReader>();
        services.TryAddScoped<ReleaseReportGate>();
        services.TryAddScoped<ReleaseReportSourceReader>();
        services.TryAddScoped<TestReportStore>();
        services.TryAddScoped<TestReportShareStore>();
        services.TryAddSingleton<ReportShareResolver>();

        // The read-only tracker connections (Jira Cloud, Linear): OAuth clients, the allowlisted provider HTTP client,
        // the callback and the store. An absent client leaves its provider unavailable rather than failing the host.
        services.AddTrackerConnections();
        services.AddTrackerSyncRequests();

        // Generation routing is bound to its single config key; a missing or half-set value fails closed in the resolver.
        services.AddOptions<GenerationRoutingOptions>().BindConfiguration(GenerationRoutingOptions.SectionName);
        services.TryAddSingleton<GenerationRouting>();
        services.TryAddScoped<GenerationInputReader>();
        services.TryAddScoped<GenerationUseRecorder>();
        services.TryAddScoped<GenerationSourceReader>();
        services.TryAddScoped<ResultFactsReader>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<GenerationCache>();
        services.TryAddScoped<GenerationPlanner>();
        services.TryAddScoped<ResultTextReader>();

        // The manual evidence upload owner: an upload to a run case asks this module whether the run is open, under the
        // run lock the close also takes, so an upload and a close serialize.
        services.TryAddScoped<IManualRunUploadSlots, ManualRunUploadSlots>();

        // The page files of a generated script: an upload asks this module whose the script is and which steps it has.
        services.TryAddScoped<IGeneratedScriptEvidenceTargets, Application.GeneratedScripts.GeneratedScriptEvidenceTargets>();

        // The gate metrics' authoring reads and the AI credit's per-action usage: scoped reads over the callers' open
        // tenant scope, answered on demand by the operator snapshot job and the credit read.
        services.TryAddScoped<IAuthoringGateFactsReader, AuthoringGateFactsReader>();
        services.TryAddScoped<IAuthoringScriptStabilityReader, AuthoringScriptStabilityReader>();
        services.TryAddScoped<IAiActionUsageReader, AiActionUsageReader>();

        // The release decision's manual evidence read: the revisions bound to a release and a selector's live cases.
        services.TryAddScoped<IManualEvidenceReader, ManualEvidenceReader>();
        services.TryAddScoped<IRunScriptPins, RunScriptPins>();
        // The base a locator repair starts from: the approved revision a run pinned for one case.
        services.TryAddScoped<IAuthoringRepairBaseReader, AuthoringRepairBaseReader>();
        services.TryAddScoped<ScriptStabilityEvaluator>();

        return services;
    }
}
