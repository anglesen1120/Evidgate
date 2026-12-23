using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;

namespace Evidgate.Modules.Notifications.Application;

/// <summary>The organisation's setting for one optional mail category. Version 0 means no row was saved yet.</summary>
/// <param name="Category">The category, one of <see cref="NotificationPreferenceCategories"/>.</param>
/// <param name="Enabled">False stops that category's mail; the default is true.</param>
/// <param name="Version">The stored version, the <c>ETag</c> source; 0 before the first save.</param>
internal sealed record NotificationPreferenceView(string Category, bool Enabled, int Version);

/// <summary><c>GET /v1/orgs/{o}/notification-preferences</c>: the organisation's optional mail preferences.</summary>
/// <param name="OrgId">The org from the route; it must be the caller's own.</param>
internal sealed record GetNotificationPreferencesQuery(Guid OrgId) : IQuery<Result<NotificationPreferenceView>>;

/// <summary>
/// Handler of <see cref="GetNotificationPreferencesQuery"/>: one read of the preference row; an organisation with
/// no row has the default (enabled, version 0) and the same effective state a send would use.
/// </summary>
[Permission(Permissions.Organization.Read)]
internal sealed class GetNotificationPreferencesQueryHandler(ITenantDb db, ITenantScopeAccessor scopes)
    : IQueryHandler<GetNotificationPreferencesQuery, Result<NotificationPreferenceView>>
{
    private const string SelectSql = """
        select enabled, version
          from public.notification_preference
         where org_id = @org_id
           and category = @category
        """;

    /// <inheritdoc />
    public async ValueTask<Result<NotificationPreferenceView>> Handle(
        GetNotificationPreferencesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Notifications, nameof(GetNotificationPreferencesQuery));

        if (query.OrgId != scopes.Require().OrgId)
        {
            return Result.Failure<NotificationPreferenceView>(NotificationPreferenceRules.NotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<PreferenceRow>(
            SelectSql,
            new { org_id = query.OrgId, category = NotificationPreferenceCategories.QuotaWarning },
            cancellationToken).ConfigureAwait(false);

        return Result.Success(row is null
            ? new NotificationPreferenceView(NotificationPreferenceCategories.QuotaWarning, true, 0)
            : new NotificationPreferenceView(NotificationPreferenceCategories.QuotaWarning, row.Enabled, row.Version));
    }

    private sealed record PreferenceRow(bool Enabled, int Version);
}
