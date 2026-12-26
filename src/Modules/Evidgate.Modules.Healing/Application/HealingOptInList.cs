using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Contracts;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary><c>GET /v1/orgs/{o}/healing/optin-requests</c>: one cursor page of the org's consents, newest first.</summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Cursor">Opaque cursor of a previous page, or null for the first.</param>
/// <param name="Limit">Page size, already bounded by the route.</param>
internal sealed record ListHealingOptInsQuery(Guid OrgId, string? Cursor, int Limit)
    : IQuery<Result<HealingOptInPage>>;

/// <summary>
/// Handler of <see cref="ListHealingOptInsQuery"/>: <c>healing:triage</c> reads, and so does a member with
/// <c>healing:configure</c>, who decides on these rows. Keyset-ordered on <c>(requested_at, id)</c> descending. A
/// requested row past its window is shown as expired by this read without ever being written; RLS leaves another
/// tenant's rows invisible, and an org mismatch is 404.
/// </summary>
[Permission(Permissions.Healing.Triage, MemberAlternative = Permissions.Healing.Configure)]
internal sealed class ListHealingOptInsQueryHandler(
    HealingOptInStore store,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IMembership memberships,
    IOptions<HealingProviderOptions> options,
    TimeProvider clock)
    : IQueryHandler<ListHealingOptInsQuery, Result<HealingOptInPage>>
{
    private static readonly Error CursorMalformed =
        Error.Invalid("the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]);

    /// <inheritdoc />
    public async ValueTask<Result<HealingOptInPage>> Handle(
        ListHealingOptInsQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Healing, nameof(ListHealingOptInsQuery));

        if (HealingOptInGuard.OrgMismatch(query.OrgId, scopes) is { } mismatch)
        {
            return Result.Failure<HealingOptInPage>(mismatch);
        }

        (DateTimeOffset At, Guid Id)? after = null;
        if (query.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeDescending(query.Cursor, out var at, out var id))
            {
                return Result.Failure<HealingOptInPage>(CursorMalformed);
            }

            after = (at, id);
        }

        var rows = await store.ListAsync(after, query.Limit + 1, cancellationToken).ConfigureAwait(false);
        var hasMore = rows.Count > query.Limit;
        var page = hasMore ? rows.Take(query.Limit).ToList() : [.. rows];
        var now = clock.GetUtcNow();

        // A service identity reads this list too and can never consent, so it is never offered the sole path.
        var (actor, notMember) = HealingOptInGuard.Member(principals);
        var sole = notMember is null
            && await memberships.IsSoleActiveMemberAsync(query.OrgId, actor, holdJoins: false, cancellationToken)
                .ConfigureAwait(false);

        return Result.Success(new HealingOptInPage(
            [.. page.Select(row => HealingOptInView.Of(row, now))],
            hasMore ? KeysetCursor.EncodeDescending(page[^1].RequestedAt, page[^1].Id) : null,
            sole,
            options.Value.ProviderName));
    }
}
