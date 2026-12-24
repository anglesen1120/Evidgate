using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>Asks for a report snapshot (<c>POST …/authoring/reports</c>); the build runs as a queue job.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The strict JSON object the route read; the handler reads it member by member.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateTestReportCommand(Guid ProjectId, JsonElement Body, string IdempotencyKey)
    : ICommand<Result<TestReportJobAcceptedDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateTestReportCommand"/>: it refuses every request the build could not serve (a section no
/// builder serves, an id that is not a live item of the project, a release that is not active) before it queues
/// anything.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="reader">The source read, used here only to count the selected ids.</param>
/// <param name="registry">The registered section builders.</param>
/// <param name="releaseGate">What a release scope asks for on top.</param>
/// <param name="outbox">The outbox the build task is written to, in this request's transaction.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.report.create")]
[Permission(Permissions.Authoring.Write)]
internal sealed class CreateTestReportCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportSourceReader reader,
    ReportSectionRegistry registry,
    ReleaseReportGate releaseGate,
    IOutboxWriter outbox,
    IAuditTrail audit) : ICommandHandler<CreateTestReportCommand, Result<TestReportJobAcceptedDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TestReportJobAcceptedDto>> Handle(CreateTestReportCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CreateTestReportCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<TestReportJobAcceptedDto>(refusal);
        }

        var read = TestReportBody.Read(command.Body);
        if (!read.IsSuccess)
        {
            return Result.Failure<TestReportJobAcceptedDto>(read.Error!);
        }

        var request = read.Value;
        var orgId = scopes.Require().OrgId;
        if (await RefusalOfAsync(orgId, command.ProjectId, request, cancellationToken).ConfigureAwait(false) is { } unserved)
        {
            return Result.Failure<TestReportJobAcceptedDto>(unserved);
        }

        var author = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var jobId = Guid.CreateVersion7();
        var payload = new ReportJobPayload(
            orgId,
            command.ProjectId,
            jobId,
            author,
            request.ScopeKind,
            request.SelectedIds,
            request.Sections,
            request.Language,
            request.Strategy,
            request.Environment);
        var json = TestReportTasks.ToJson(payload);
        if (!TestReportTasks.Fits(json))
        {
            // The queue would reject the row with a bare 500; the author is told which request was too big instead.
            return Result.Failure<TestReportJobAcceptedDto>(AuthoringErrors.Invalid(
                "/", "too_large", "the request is larger than the report queue accepts; select fewer ids or shorten the texts"));
        }

        await TestReportTasks.EnqueueAsync(outbox, payload, json, cancellationToken).ConfigureAwait(false);

        Describe(command.ProjectId, jobId, request);

        return Result.Success(new TestReportJobAcceptedDto(jobId), StatusCodes.Status202Accepted);
    }

    // Ids, counts and enumerated names only: the strategy and the environment are customer text.
    private void Describe(Guid projectId, Guid jobId, ReportRequest request) => audit.Describe(new AuditObject(
        "test_report",
        jobId.ToString("D"),
        Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["mode"] = request.ScopeKind,
            ["count"] = request.SelectedIds.Count.ToString(CultureInfo.InvariantCulture),
            ["fields"] = string.Join(',', request.Sections),
        },
        ProjectId: projectId));

    /// <summary>The refusal for a request the build could not serve, or null when it can be queued.</summary>
    private async Task<Error?> RefusalOfAsync(Guid orgId, Guid projectId, ReportRequest request, CancellationToken cancellationToken)
    {
        if (registry.FirstUnsupported(request.Sections) is { } unsupported)
        {
            return AuthoringErrors.Invalid($"/sections/{unsupported}", "unsupported_section", "no builder serves this section");
        }

        if (request.ScopeKind == ReportScopeKinds.Release)
        {
            return await releaseGate.RefusalAsync(projectId, request, cancellationToken).ConfigureAwait(false);
        }

        // Only a release has components, so only a release report can show what their runs found.
        for (var index = 0; index < request.Sections.Count; index++)
        {
            if (request.Sections[index] == ReportSectionIds.AutomatedResults)
            {
                return AuthoringErrors.Invalid($"/sections/{index}", "unsupported_section", "this section is for a release scope");
            }
        }

        if (request.ScopeKind == ReportScopeKinds.ManualRun)
        {
            return await RunRefusalAsync(orgId, projectId, request, cancellationToken).ConfigureAwait(false);
        }

        var live = await reader.CountLiveAsync(orgId, projectId, request, cancellationToken).ConfigureAwait(false);

        // One answer for a missing, deleted and foreign id: the refusal is no oracle for what other projects hold.
        return live == request.SelectedIds.Count
            ? null
            : AuthoringErrors.Invalid("/selected_ids", "unknown_selection", "a selected id is not a live item of this project");
    }

    /// <summary>A manual_run scope names exactly one closed run of this project; an unknown, foreign and missing run answer alike.</summary>
    private async Task<Error?> RunRefusalAsync(Guid orgId, Guid projectId, ReportRequest request, CancellationToken cancellationToken)
    {
        if (request.SelectedIds.Count != 1)
        {
            return AuthoringErrors.Invalid("/selected_ids", "out_of_range", "a manual_run report names exactly one manual run");
        }

        var state = await reader.RunStateAsync(orgId, projectId, request.SelectedIds[0], cancellationToken).ConfigureAwait(false);

        return state switch
        {
            "closed" => null,
            null => AuthoringErrors.Invalid("/selected_ids", "unknown_selection", "the selected id is not a manual run of this project"),
            _ => AuthoringErrors.Invalid("/selected_ids", "run_not_closed", "the selected manual run is not closed yet"),
        };
    }
}
