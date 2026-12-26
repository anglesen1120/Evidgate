using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Usage.Application;
using Evidgate.Modules.Usage.Application.Billing;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Evidgate.Modules.Usage.Application.MissingUsage;
using Evidgate.Modules.Usage.Application.Plans;
using Evidgate.Modules.Usage.Application.Queries;
using Evidgate.Modules.Usage.Application.Quota;
using Evidgate.Modules.Usage.Application.Rollup;
using Evidgate.Modules.Usage.Contracts;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Evidgate.Modules.Usage;

/// <summary>
/// Composition seam of the Usage module (12.3.1-T1.3, the 01.1.2-T2.1 shape every module follows): internal by design and
/// reached through <c>InternalsVisibleTo</c> (00 §5.5), so the Api and the Worker register the same services through this
/// one extension and no host can compose a different write path.
/// </summary>
internal static class UsageModule
{
    /// <summary>Registers the module's services in the calling host.</summary>
    /// <param name="services">The host's service collection.</param>
    public static IServiceCollection AddUsageModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 12.3.1-T1.4: the ledger's EF write model — the tenant-bound context the one-statement insert runs on
        // (00 §5.5 C4/C5; the Dapper path is read-only), and the store that owns the statement.
        services.AddEvidgateDbContext<UsageDbContext>(typeof(UsageDbContext).Assembly);
        services.TryAddScoped<UsageLedgerStore>();

        // The in-process surface the metering callers resolve, and the audit of the one decision its write path cannot
        // take alone — a late row the insert guard re-dated into an open period.
        services.TryAddScoped<LedgerRedateAudit>();
        services.TryAddScoped<IUsageLedger, UsageContracts>();

        // The rate card's read path and the internal loader that writes one card as one unit of work.
        services.TryAddScoped<UsagePriceStore>();
        services.TryAddScoped<IUsagePriceResolver, UsagePriceResolver>();
        services.TryAddScoped<UsagePriceLoader>();

        // The billing operator's two audited reads: one Dapper store over the tenant scope, and the services that own
        // their bounds, audit row and transaction boundary.
        services.TryAddScoped<UsageReadStore>();
        services.TryAddScoped<UsageLedgerReader>();
        services.TryAddScoped<PeriodReconciliationReader>();

        // The invoice worksheet is the same read path over the ledger's rows, and the statement is the one write that
        // freezes a worksheet: both ride on the scope and the audit unit the reads above open.
        services.TryAddScoped<InvoiceWorksheetReader>();
        services.TryAddScoped<CostPerTenantReader>();
        services.TryAddScoped<StatementIssuer>();
        services.TryAddScoped<BillingStatementStore>();

        // The roll-up job: the aggregate store seam, its platform handler and the two schedules (daily and on period
        // close). The datasource is the sweep role the mechanism's other platform tasks read through; `AddTaskSchedule`
        // is idempotent per host and the schedule row's unique (schedule_name, fire_at) key is what makes one fire
        // happen once.
        services.TryAddSingleton<IWorkerSchedDataSource, WorkerSchedDataSource>();
        services.TryAddSingleton<IUsageRollupRecompute, UsageRollupRecompute>();
        services.AddTaskHandler<UsageRollupPayload, UsageRollupTaskHandler>();
        services.AddTaskSchedule(UsageRollupSweeps.Compute);
        services.AddTaskSchedule(UsageRollupSweeps.ComputeOnPeriodClose);

        // The missing-usage repair runs inside the Orchestrator's consistency sweep, which owns the schedule; it
        // meters through Ingestion's contract, so it resolves where Ingestion is composed.
        services.TryAddScoped<MissingUsageSweepStore>();
        services.TryAddEnumerable(
            ServiceDescriptor.Scoped<IConsistencySweepParticipant, MissingUsageSweepParticipant>());

        // The gate metric snapshot job and the operator read: the org scan and the one-statement write go
        // through the sweep role's definers, the read through the app role's definer, and the per-org readers
        // are scoped so they resolve inside each org's tenant scope.
        services.TryAddSingleton<IGateMetricOrgSource, GateMetricOrgSource>();
        services.TryAddSingleton<IGateMetricSnapshotWriter, GateMetricSnapshotWriter>();
        services.TryAddSingleton<GateMetricSnapshotReader>();
        services.TryAddScoped<IAuditActionReader, AuditActionReader>();
        services.AddTaskHandler<GateMetricSnapshotPayload, GateMetricSnapshotTaskHandler>();
        services.AddTaskSchedule(GateMetricSweeps.Snapshot);

        // The quota gate the metering hot paths resolve, and the raise path behind the operator route. The
        // gate is registered unconditionally: a host either has the real one or fails at resolution.
        // Each host announces its effective switch because Api and Worker bind it independently.
        services.TryAddScoped<QuotaCounterStore>();
        services.TryAddScoped<IQuotaGate, QuotaGate>();
        // The warning mail: one handler per warning task, addressed through Identity's tenant admin list and
        // requested through Notifications, so Usage never reads another module's tables.
        services.AddTaskHandler<QuotaWarningPayload, QuotaWarningNotifyHandler>();
        // The refusal stamp a caller that answers a block by rolling back discards, written in a scope of its own.
        services.TryAddScoped<IQuotaBlockStamp, QuotaBlockStamp>();
        services.TryAddScoped<QuotaLimitWriter>();
        services.TryAddScoped<QuotaLimitRaiser>();
        services.AddOptions<QuotaGateOptions>()
            .BindConfiguration(QuotaGateOptions.Section)
            .ValidateOnStart();
        services.AddHostedService<QuotaGateStartupNotice>();
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddScoped<IFreePlanAssigner, FreePlanAssigner>();
        services.AddOptions<SignUpPlanOptions>()
            .BindConfiguration(SignUpPlanOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        return services;
    }
}
