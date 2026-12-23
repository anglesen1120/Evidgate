using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Notifications.Application;

/// <summary>
/// <c>PUT /v1/orgs/{o}/notification-preferences</c>: change one optional mail category under <c>If-Match</c>.
/// </summary>
/// <param name="OrgId">The org from the route; it must be the caller's own.</param>
/// <param name="Category">The category to change; only <c>quota_warning</c> is accepted.</param>
/// <param name="Enabled">False switches the category's mail off.</param>
/// <param name="IfMatchVersion">The version the caller read; 0 before the first save.</param>
internal sealed record SaveNotificationPreferenceCommand(
    Guid OrgId,
    string Category,
    bool Enabled,
    int IfMatchVersion) : ICommand<Result<NotificationPreferenceView>>;

/// <summary>
/// Handler of <see cref="SaveNotificationPreferenceCommand"/>: check the category and tenant scope, compare the
/// precondition under the row lock, then insert, update or leave the row unchanged and audit in the same
/// transaction. A stale <c>If-Match</c> is 412 with the current version, never a silent overwrite.
/// </summary>
/// <param name="db">The tenant-scoped data access of the open command transaction.</param>
/// <param name="scopes">The request's tenant scope.</param>
/// <param name="audit">The audit buffer the pipeline appends just before commit.</param>
[AuditedAction("notification.preference.update")]
[Permission(Permissions.Organization.Write)]
internal sealed class SaveNotificationPreferenceCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IAuditTrail audit) : ICommandHandler<SaveNotificationPreferenceCommand, Result<NotificationPreferenceView>>
{
    private const string SelectForUpdateSql = """
        select id, enabled, version
          from public.notification_preference
         where org_id = @org_id
           and category = @category
           for update
        """;

    private const string InsertSql = """
        insert into public.notification_preference (id, org_id, category, enabled)
        values (@id, @org_id, @category, @enabled)
        on conflict (org_id, category) do nothing
        returning id, enabled, version
        """;

    private const string UpdateSql = """
        update public.notification_preference
           set enabled = @enabled
         where id = @id
           and version = @version
        returning version
        """;

    private const string CurrentVersionSql = """
        select version
          from public.notification_preference
         where org_id = @org_id
           and category = @category
        """;

    /// <inheritdoc />
    public async ValueTask<Result<NotificationPreferenceView>> Handle(
        SaveNotificationPreferenceCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Notifications, nameof(SaveNotificationPreferenceCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (command.OrgId != scopes.Require().OrgId)
        {
            return Result.Failure<NotificationPreferenceView>(NotificationPreferenceRules.NotFound);
        }

        if (!string.Equals(command.Category, NotificationPreferenceCategories.QuotaWarning, StringComparison.Ordinal))
        {
            return Result.Failure<NotificationPreferenceView>(NotificationPreferenceRules.UnknownCategory);
        }

        var row = await db.QuerySingleOrDefaultAsync<LockedRow>(
            SelectForUpdateSql,
            new { org_id = command.OrgId, category = command.Category },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            if (command.IfMatchVersion != 0)
            {
                return Stale(0);
            }

            var inserted = await db.QuerySingleOrDefaultAsync<InsertedRow>(
                InsertSql,
                new
                {
                    id = Guid.CreateVersion7(),
                    org_id = command.OrgId,
                    category = command.Category,
                    enabled = command.Enabled,
                },
                cancellationToken).ConfigureAwait(false);

            if (inserted is null)
            {
                // A concurrent first save won the unique key; the caller's tag no longer names the head.
                return Stale(await CurrentVersionAsync(command, cancellationToken).ConfigureAwait(false));
            }

            return Commit(command, inserted.Id, inserted.Enabled, inserted.Version);
        }

        if (row.Version != command.IfMatchVersion)
        {
            return Stale(row.Version);
        }

        if (row.Enabled == command.Enabled)
        {
            return Commit(command, row.Id, row.Enabled, row.Version);
        }

        var updated = await db.ScalarAsync<int?>(
            UpdateSql,
            new { id = row.Id, enabled = command.Enabled, version = command.IfMatchVersion },
            cancellationToken).ConfigureAwait(false);

        if (updated is null)
        {
            return Stale(await CurrentVersionAsync(command, cancellationToken).ConfigureAwait(false));
        }

        return Commit(command, row.Id, command.Enabled, updated.Value);
    }

    private Result<NotificationPreferenceView> Commit(
        SaveNotificationPreferenceCommand command,
        Guid id,
        bool enabled,
        int version)
    {
        audit.Describe(new AuditObject(
            "notification_preference",
            id.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fields"] = "enabled",
                ["status"] = enabled ? "enabled" : "disabled",
                ["version_no"] = version.ToString(CultureInfo.InvariantCulture),
            }));

        return Result.Success(new NotificationPreferenceView(command.Category, enabled, version));
    }

    private async Task<int> CurrentVersionAsync(
        SaveNotificationPreferenceCommand command,
        CancellationToken cancellationToken)
    {
        var current = await db.ScalarAsync<int?>(
            CurrentVersionSql,
            new { org_id = command.OrgId, category = command.Category },
            cancellationToken).ConfigureAwait(false);

        return current ?? 0;
    }

    private static Result<NotificationPreferenceView> Stale(int currentVersion) =>
        Result.Failure<NotificationPreferenceView>(new Error(
            ApiErrorCode.PreconditionFailed,
            string.Create(
                CultureInfo.InvariantCulture,
                $"the notification preference changed since it was read (current version {currentVersion})"),
            StatusCodes.Status412PreconditionFailed,
            Details:
            [
                new ErrorDetail("If-Match", "stale"),
                new ErrorDetail("version", currentVersion.ToString(CultureInfo.InvariantCulture)),
            ]));

    private sealed record LockedRow(Guid Id, bool Enabled, int Version);

    private sealed record InsertedRow(Guid Id, bool Enabled, int Version);
}
