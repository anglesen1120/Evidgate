using System.Globalization;
using System.Text;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Catalog.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Queries;

/// <summary>
/// One keyset page of a project's manual test cases (route 12).
/// </summary>
/// <param name="ProjectId">The project from the route; a project of another tenant is a 404.</param>
/// <param name="NodeId">Optional filter: the cases whose item sits under this node (an exact node, not its subtree).</param>
/// <param name="ItemId">Optional filter: the cases of this checklist item.</param>
/// <param name="State">Optional filter: <c>draft</c>, <c>approved</c> or <c>retired</c>.</param>
/// <param name="Priority">Optional filter: <c>critical</c>, <c>high</c>, <c>medium</c> or <c>low</c>.</param>
/// <param name="Covered">
/// Optional filter: <c>true</c> keeps the cases linked to at least one live catalog case, <c>false</c> the cases with no
/// such link. This is authoring coverage, not the execution coverage of another module's report.
/// </param>
/// <param name="Q">Optional case-insensitive title substring, at most 200 code points.</param>
/// <param name="Source">Optional filter: <c>manual</c>, <c>ai</c> or <c>import</c>.</param>
/// <param name="Owner">Optional filter: a membership id, or <c>me</c> for the caller's own membership; it matches the author of the case's first version.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListManualCasesQuery(
    Guid ProjectId,
    Guid? NodeId,
    Guid? ItemId,
    string? State,
    string? Priority,
    bool? Covered,
    string? Q,
    string? Source,
    string? Owner,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<ManualCaseListResponse>>;

/// <summary>
/// Handler of <see cref="ListManualCasesQuery"/>: four statements (the project probe, the project's linked catalog
/// ids, the catalog's archived subset among them and one page) in the read-only tenant transaction, the plan's
/// <c>(code, id)</c> order, and a 422 per unsupported filter value.
/// </summary>
/// <remarks>
/// The <c>q</c> filter is <c>position(lower(@q) in lower(title)) &gt; 0</c> rather than <c>ilike '%…%'</c>: a substring
/// match has no metacharacters, so there is nothing to escape and no wildcard injection to defend against — the
/// feature plan asks for exactly that outcome. Both sides are lowered by the database's <c>C.UTF-8</c> ctype, which folds
/// ASCII and keeps Vietnamese diacritics distinct — the same rule the catalog's title search uses. The filter is not
/// index-served (a substring cannot be), which the feature plan accepts for the title search on a project-bounded table.
/// </remarks>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="catalog">The catalog surface, for which of the project's linked cases are archived.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListManualCasesQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog) : IQueryHandler<ListManualCasesQuery, Result<ManualCaseListResponse>>
{
    /// <summary>The longest accepted <c>q</c>, the plan's bound.</summary>
    internal const int MaximumQueryLength = 200;

    /// <inheritdoc />
    public async ValueTask<Result<ManualCaseListResponse>> Handle(
        ListManualCasesQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListManualCasesQuery));

        ArgumentNullException.ThrowIfNull(query);

        // The project-scope gate first (AuthoringRules): RLS scopes rows per org, so a project-scoped credential
        // addressing a sibling project of the same tenant must be refused here, before any read.
        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualCaseListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<ManualCaseListResponse>(requestError);
        }

        var orgId = scopes.Require().OrgId;

        if (ParseFilters(query, out var text, out var source, out var owner, out var ownerIsMe, out var cursor) is { } filterError)
        {
            return Result.Failure<ManualCaseListResponse>(filterError);
        }

        // `owner=me` names the caller's membership; a caller with none cannot be the author of any case (and a service
        // principal has no membership at all), so the filter is refused instead of narrowing to an empty or full page.
        if (ownerIsMe)
        {
            owner = await ManualCaseActor.MembershipIdAsync(db, principals, orgId, cancellationToken).ConfigureAwait(false);
            if (owner is null)
            {
                return Result.Failure<ManualCaseListResponse>(NotAllowed("/owner", "owner=me needs an active membership of this organization"));
            }
        }

        return await ReadPageAsync(db, catalog, query, orgId, text, source, owner, cursor, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The 422 of a query value outside this route's vocabulary: <c>not_allowed_value</c> at the member's path.</summary>
    private static Error NotAllowed(string path, string message) =>
        Error.Invalid(message, [new ErrorDetail(path, "not_allowed_value")]);

    /// <summary>Refuses a filter value or cursor outside this route's vocabulary, answering the first offender.</summary>
    /// <returns>The refusal, or <c>null</c> with the normalised q and the decoded cursor set.</returns>
    private static Error? ParseFilters(
        ListManualCasesQuery query,
        out string? text,
        out string? source,
        out Guid? owner,
        out bool ownerIsMe,
        out (string Code, Guid Id)? cursor)
    {
        text = null;
        source = null;
        owner = null;
        ownerIsMe = false;
        cursor = null;
        if (query.State is { } state && !ManualTestCaseStateMachine.States.Contains(state, StringComparer.Ordinal))
        {
            return Error.Invalid(
                "state is one of draft, approved or retired",
                [new ErrorDetail("/state", "value_invalid")]);
        }

        if (query.Priority is { } priority && !AuthoringPriorities.IsValid(priority))
        {
            return Error.Invalid(
                "priority is one of critical, high, medium or low",
                [new ErrorDetail("/priority", "value_invalid")]);
        }

        if (ParseSourceAndOwner(query, out source, out owner, out ownerIsMe) is { } whoError)
        {
            return whoError;
        }

        if (ParseText(query, out text) is { } textError)
        {
            return textError;
        }

        if (AuthoringEndpointText.Blank(query.Cursor) is { } rawCursor)
        {
            if (!ManualCaseCursor.TryDecode(rawCursor, out var decoded))
            {
                return Error.Invalid(
                    "cursor is the opaque next_cursor of the previous page",
                    [new ErrorDetail("/cursor", "malformed")]);
            }

            cursor = decoded;
        }

        return null;
    }

    /// <summary>The <c>q</c> filter: a literal substring composed to NFC and bounded at 200 code points.</summary>
    private static Error? ParseText(ListManualCasesQuery query, out string? text)
    {
        text = AuthoringEndpointText.Blank(query.Q);
        if (text is not { } raw)
        {
            return null;
        }

        if (AuthoringText.ContainsNul(raw))
        {
            // PostgreSQL text refuses NUL after the statement starts; answer it as the usual filter 422 instead.
            return Error.Invalid(
                "q must not contain a NUL (U+0000) character",
                [new ErrorDetail("/q", "invalid_text")]);
        }

        // Stored titles are NFC; compose before counting the code points used by the database and schema.
        text = AuthoringText.Normalize(raw);
        if (!AuthoringText.Fits(text, MaximumQueryLength))
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"q is at most {MaximumQueryLength} characters"),
                [new ErrorDetail("/q", "too_long")]);
        }

        return null;
    }

    /// <summary>
    /// The <c>source</c> and <c>owner</c> filters: <c>source</c> is one of the three stored values, <c>owner</c> a membership
    /// id or <c>me</c>; anything else is 422 <c>not_allowed_value</c> under the member it names, never an unfiltered page.
    /// </summary>
    private static Error? ParseSourceAndOwner(
        ListManualCasesQuery query,
        out string? source,
        out Guid? owner,
        out bool ownerIsMe)
    {
        source = AuthoringEndpointText.Blank(query.Source);
        owner = null;
        ownerIsMe = false;

        if (source is not null && !AuthoringVersionFilters.Sources.Contains(source, StringComparer.Ordinal))
        {
            return NotAllowed("/source", "source is manual, ai or import");
        }

        var ownerRaw = AuthoringEndpointText.Blank(query.Owner);
        if (ownerRaw is null)
        {
            return null;
        }

        if (string.Equals(ownerRaw, "me", StringComparison.Ordinal))
        {
            ownerIsMe = true;

            return null;
        }

        if (Guid.TryParse(ownerRaw, out var parsedOwner) && parsedOwner != Guid.Empty)
        {
            owner = parsedOwner;

            return null;
        }

        return NotAllowed("/owner", "owner is a membership id or me");
    }

    /// <summary>
    /// Only archived cases have to be excluded for a link to count as live, and the list projection may not read
    /// <c>test_case</c> itself (module boundaries): the project's distinct linked ids go to the catalog, which answers
    /// the archived subset. The read precedes the page, so a link written in between still reads as live.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> ArchivedLinksAsync(
        ITenantDb db,
        ICatalogContracts catalog,
        Guid orgId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var linked = await db.QueryAsync<Guid>(
            AuthoringManualCaseReadSql.LinkedCaseIds,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);

        return await catalog.GetArchivedCaseIdsAsync(orgId, projectId, linked, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The page statement for the active filters: the owner and source predicates have their own variants so each can
    /// drive its index, and the base pair stays untouched for an unfiltered page.
    /// </summary>
    private static string PageStatement(Guid? owner, string? source, bool hasCursor) => (owner, source) switch
    {
        (not null, _) => hasCursor
            ? AuthoringManualCaseReadSql.CasesByOwnerNextPage
            : AuthoringManualCaseReadSql.CasesByOwnerFirstPage,
        (null, not null) => hasCursor
            ? AuthoringManualCaseReadSql.CasesBySourceNextPage
            : AuthoringManualCaseReadSql.CasesBySourceFirstPage,
        _ => hasCursor
            ? AuthoringManualCaseReadSql.CasesNextPage
            : AuthoringManualCaseReadSql.CasesFirstPage,
    };

    /// <summary>Answers one keyset page: the project probe, the live-link reads and the page statement, in that order.</summary>
    private static async ValueTask<Result<ManualCaseListResponse>> ReadPageAsync(
        ITenantDb db,
        ICatalogContracts catalog,
        ListManualCasesQuery query,
        Guid orgId,
        string? text,
        string? source,
        Guid? owner,
        (string Code, Guid Id)? cursor,
        CancellationToken cancellationToken)
    {
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ManualCaseListResponse>(AuthoringRules.ProjectNotFound);
        }

        var archived = await ArchivedLinksAsync(db, catalog, orgId, query.ProjectId, cancellationToken).ConfigureAwait(false);

        var parameters = new
        {
            org_id = orgId,
            project_id = query.ProjectId,
            item_id = query.ItemId,
            node_id = query.NodeId,
            state = query.State,
            priority = query.Priority,
            covered = query.Covered,
            archived_case_ids = archived.ToArray(),
            q = text,
            source = source,
            owner = owner,
            cursor_code = cursor?.Code,
            cursor_id = cursor?.Id,
            take = query.Limit + 1,
        };

        var rows = await db.QueryAsync<ManualCaseListRow>(
            PageStatement(owner, source, cursor is not null),
            parameters,
            cancellationToken).ConfigureAwait(false);

        var items = rows.Count > query.Limit ? rows.Take(query.Limit).ToArray() : rows.ToArray();
        var next = rows.Count > query.Limit && items.Length > 0
            ? ManualCaseCursor.Encode(items[^1].Code, items[^1].CaseId)
            : null;

        return Result.Success(new ManualCaseListResponse([.. items.Select(row => row.ToDto())], next));
    }
}

/// <summary>One manual test case with its steps (route 14).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="CaseId">The case from the route.</param>
internal sealed record GetManualCaseQuery(Guid ProjectId, Guid CaseId) : IQuery<Result<ManualCaseDetailDto>>;

/// <summary>
/// Handler of <see cref="GetManualCaseQuery"/>: one statement, no separate project probe — the filter carries the
/// project, so a case of another project or another tenant is one 404 the tenant policy decides.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetManualCaseQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetManualCaseQuery, Result<ManualCaseDetailDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualCaseDetailDto>> Handle(
        GetManualCaseQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetManualCaseQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualCaseDetailDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        var rows = await db.QueryAsync<ManualCaseRow>(
            AuthoringManualCaseReadSql.CaseDetail,
            new { org_id = orgId, project_id = query.ProjectId, case_id = query.CaseId },
            cancellationToken).ConfigureAwait(false);

        return rows.Count == 0
            ? Result.Failure<ManualCaseDetailDto>(Error.NotFound("no manual test case with that id is visible to this tenant"))
            : Result.Success(rows[0].ToDto());
    }
}

/// <summary>
/// The opaque <c>cursor</c> of route 12: the <c>(code, id)</c> pair the keyset seeks past, Base64URL-encoded so a
/// client cannot read it as a code and cannot be tempted to build one.
/// </summary>
internal static class ManualCaseCursor
{
    /// <summary>The separator between the two members; a code cannot contain it (see <c>AuthoringCode.FormatPattern</c>).</summary>
    private const char Separator = '\n';

    /// <summary>Encodes the last row of a page as the next page's cursor.</summary>
    /// <param name="code">That row's code.</param>
    /// <param name="id">That row's id.</param>
    internal static string Encode(string code, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(code + Separator + id.ToString("D")))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    /// <summary>
    /// Decodes a cursor, or answers false for anything this class did not encode. The code half is re-checked against
    /// <c>AuthoringCode.FormatPattern</c> rather than trusted: a tampered cursor would otherwise send arbitrary
    /// text into the keyset comparison of a <c>text</c> column, where a NUL or an unpaired surrogate is a 22021 from the
    /// database (a 500) instead of the 422 this route answers for a cursor it never issued (security S-1/S-2).
    /// </summary>
    /// <param name="cursor">The raw query value.</param>
    /// <param name="value">The decoded pair on success.</param>
    internal static bool TryDecode(string cursor, out (string Code, Guid Id) value)
    {
        value = default;

        var text = cursor.Replace('-', '+').Replace('_', '/');
        var padded = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return false;
        }

        var decoded = Encoding.UTF8.GetString(bytes);
        var separator = decoded.IndexOf(Separator, StringComparison.Ordinal);

        if (separator <= 0)
        {
            return false;
        }

        var code = decoded[..separator];

        if (!AuthoringCode.TryParse(code, out _)
            || !Guid.TryParse(decoded[(separator + 1)..], out var id)
            || id == Guid.Empty)
        {
            return false;
        }

        value = (code, id);

        return true;
    }
}
