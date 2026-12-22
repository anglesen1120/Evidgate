using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>
/// <c>POST /v1/projects/{p}/authoring/reports/{r}/shares</c>: issue one read-only link for one report. The token is
/// answered once and never stored; a retried create mints a second link, which the owner can revoke alone.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ReportId">The report from the route.</param>
/// <param name="ExpiresInDays">1..90 days, or null for the default 30.</param>
internal sealed record CreateTestReportShareCommand(Guid ProjectId, Guid ReportId, int? ExpiresInDays)
    : ICommand<Result<TestReportShareCreatedDto>>;

/// <summary>Handler of <see cref="CreateTestReportShareCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="store">The share table and report existence read.</param>
/// <param name="shareTokens">The share-token port.</param>
/// <param name="audit">The audit trail.</param>
[Permission(Permissions.Project.Write)]
[AuditedAction("authoring.report.share.create")]
internal sealed class CreateTestReportShareCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportShareStore store,
    IShareTokens shareTokens,
    IAuditTrail audit)
    : ICommandHandler<CreateTestReportShareCommand, Result<TestReportShareCreatedDto>>
{
    /// <summary>Days a link lives when the request names none.</summary>
    internal const int DefaultExpiresInDays = 30;

    /// <summary>Longest lifetime a link may ask for, in days.</summary>
    internal const int MaxExpiresInDays = 90;

    /// <inheritdoc />
    public async ValueTask<Result<TestReportShareCreatedDto>> Handle(
        CreateTestReportShareCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CreateTestReportShareCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (!shareTokens.CanIssue)
        {
            return Result.Failure<TestReportShareCreatedDto>(TestReportShareErrors.NotConfigured);
        }

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<TestReportShareCreatedDto>(refusal);
        }

        var days = command.ExpiresInDays ?? DefaultExpiresInDays;
        if (days is < 1 or > MaxExpiresInDays)
        {
            return Result.Failure<TestReportShareCreatedDto>(AuthoringErrors.Invalid(
                "/expires_in_days",
                "out_of_range",
                string.Create(CultureInfo.InvariantCulture, $"expires_in_days must be between 1 and {MaxExpiresInDays}")));
        }

        var orgId = scopes.Require().OrgId;
        if (!await store.ReportExistsAsync(orgId, command.ProjectId, command.ReportId, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure<TestReportShareCreatedDto>(TestReportShareErrors.ReportNotFound);
        }

        var issued = shareTokens.Issue();
        var shareId = Guid.CreateVersion7();
        var createdBy = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var inserted = await InsertAsync(shareId, orgId, command, issued, days, createdBy, cancellationToken).ConfigureAwait(false);
        if (!inserted.IsSuccess)
        {
            return Result.Failure<TestReportShareCreatedDto>(inserted.Error!);
        }

        var row = inserted.Value;

        audit.Describe(new AuditObject(
            "test_report",
            command.ReportId.ToString("D"),
            ProjectId: command.ProjectId,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["resource_id"] = shareId.ToString("D"),
            }));

        return Result.Success(
            new TestReportShareCreatedDto(
                shareId,
                issued.Token,
                RequirementTime.Utc(row.CreatedAt),
                RequirementTime.Utc(row.ExpiresAt)),
            StatusCodes.Status201Created);
    }

    private async ValueTask<Result<ShareIssuedRow>> InsertAsync(
        Guid shareId,
        Guid orgId,
        CreateTestReportShareCommand command,
        IssuedShareToken issued,
        int days,
        Guid? createdBy,
        CancellationToken cancellationToken)
    {
        try
        {
            var row = await store.InsertAsync(
                shareId,
                orgId,
                command.ProjectId,
                command.ReportId,
                issued.Prefix,
                issued.Hash,
                issued.PepperVersion,
                days,
                createdBy,
                cancellationToken).ConfigureAwait(false);

            return row is null
                ? Result.Failure<ShareIssuedRow>(TestReportShareErrors.ReportNotFound)
                : Result.Success(row);
        }
        catch (PostgresException exception) when (exception.ConstraintName == "test_report_share_report_fk")
        {
            return Result.Failure<ShareIssuedRow>(TestReportShareErrors.ReportNotFound);
        }
        catch (PostgresException exception) when (exception.ConstraintName == "test_report_share_prefix_key")
        {
            // The platform-wide prefix index lost a 62^12 draw; nothing is written and the client retries.
            return Result.Failure<ShareIssuedRow>(TestReportShareErrors.MintingUnavailable);
        }
    }
}

/// <summary>
/// <c>DELETE /v1/projects/{p}/authoring/reports/{r}/shares/{s}</c>: revoke one link immediately. A repeat answers 204
/// and writes no second audit entry.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ReportId">The report from the route.</param>
/// <param name="ShareId">The link from the route.</param>
internal sealed record RevokeTestReportShareCommand(Guid ProjectId, Guid ReportId, Guid ShareId) : ICommand<Result>;

/// <summary>Handler of <see cref="RevokeTestReportShareCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="store">The share table and report existence read.</param>
/// <param name="audit">The audit trail.</param>
[Permission(Permissions.Project.Write)]
[AuditedAction("authoring.report.share.revoke")]
internal sealed class RevokeTestReportShareCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportShareStore store,
    IAuditTrail audit)
    : ICommandHandler<RevokeTestReportShareCommand, Result>
{
    /// <inheritdoc />
    public async ValueTask<Result> Handle(RevokeTestReportShareCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RevokeTestReportShareCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure(refusal);
        }

        var orgId = scopes.Require().OrgId;
        if (!await store.ReportExistsAsync(orgId, command.ProjectId, command.ReportId, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure(TestReportShareErrors.ReportNotFound);
        }

        var outcome = await store.RevokeAsync(
            orgId,
            command.ProjectId,
            command.ReportId,
            command.ShareId,
            cancellationToken).ConfigureAwait(false);

        if (!outcome.Found)
        {
            return Result.Failure(TestReportShareErrors.ShareNotFound);
        }

        if (!outcome.Changed)
        {
            // Nothing changed, so there is nothing to audit; the first revocation already recorded it.
            audit.Suppress();

            return Result.Success(StatusCodes.Status204NoContent);
        }

        audit.Describe(new AuditObject(
            "test_report",
            command.ReportId.ToString("D"),
            ProjectId: command.ProjectId,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["resource_id"] = command.ShareId.ToString("D"),
            }));

        return Result.Success(StatusCodes.Status204NoContent);
    }
}
