namespace Evidgate.Modules.Tenancy.Contracts;

/// <summary>
/// Body of <c>POST /v1/orgs</c> (02.1.1 §5). The caller becomes the org's first
/// member with <c>tenant_admin</c> and <c>release_approver</c> (T98).
/// </summary>
/// <param name="Name">Display name, 1–128 characters.</param>
/// <param name="Slug">Globally unique slug, D-A1 grammar; taken → 409 <c>slug_taken</c>.</param>
public sealed record CreateOrganizationRequest(string Name, string Slug);

/// <summary>
/// Body of <c>PATCH /v1/orgs/{o}</c> (02.1.1 §5). An omitted (null) field is left
/// unchanged; <c>If-Match</c> carries the row's <c>version</c> (stale → 412). Status
/// transitions are not part of this route (02.1.1 §6).
/// </summary>
/// <param name="Name">New display name, or null to keep it.</param>
/// <param name="Slug">New slug, or null to keep it.</param>
/// <param name="RetentionDefaultDays">New default retention in days (≥ 1), or null to keep it.</param>
/// <param name="AllowedEmailDomains">New Google Workspace domain allowlist (≤ 64 entries), or null to keep it.</param>
/// <param name="AllowedEntraTenantIds">New Entra tenant allowlist (≤ 16 D-format ids; empty clears it), or null to keep it.</param>
/// <param name="MagicLinkEnabled">Switch for e-mailed sign-in links, or null to keep it.</param>
public sealed record UpdateOrganizationRequest(
    string? Name,
    string? Slug,
    int? RetentionDefaultDays,
    IReadOnlyList<string>? AllowedEmailDomains,
    IReadOnlyList<string>? AllowedEntraTenantIds = null,
    bool? MagicLinkEnabled = null);

/// <summary>Body of <c>POST /v1/orgs/{o}/projects</c> (02.1.1 §5).</summary>
/// <param name="Name">Display name, 1–128 characters.</param>
/// <param name="Slug">Slug unique within the org, D-A1 grammar; taken → 409 <c>slug_taken</c>.</param>
public sealed record CreateProjectRequest(string Name, string Slug);

/// <summary>
/// Body of <c>PATCH /v1/projects/{p}</c> (02.1.1 §5). An omitted (null) field is
/// left unchanged; <c>If-Match</c> carries the row's <c>version</c>.
/// </summary>
/// <param name="Name">New display name, or null to keep it.</param>
/// <param name="Slug">New slug, or null to keep it.</param>
/// <param name="RetentionDays">New retention override in days (≥ 1), or null to keep it.</param>
/// <param name="CasePrefix">
/// New case-code prefix, or null to keep it (13.1.1 AC4/OI-13-101): <c>^[A-Z][A-Z0-9]{1,7}$</c>, unique per org, and a
/// change never rewrites an existing manual test case <c>code</c>.
/// </param>
public sealed record UpdateProjectRequest(string? Name, string? Slug, int? RetentionDays, string? CasePrefix);

/// <summary>Cursor page of <c>GET /v1/orgs/{o}/projects</c> (00 §9.1 keyset paging).</summary>
/// <param name="Items">The page, ordered by <c>(created_at, id)</c>.</param>
/// <param name="NextCursor">Opaque cursor of the next page, or null on the last page.</param>
public sealed record ProjectListResponse(IReadOnlyList<ProjectDto> Items, string? NextCursor);

/// <summary>One organization in <c>GET /v1/orgs</c>: enough to pick an org before any tenant is selected.</summary>
/// <param name="Id">The org id.</param>
/// <param name="Slug">The org's slug.</param>
/// <param name="Name">The org's display name.</param>
/// <param name="Status">The org's status (<c>active</c> or <c>suspended</c>).</param>
public sealed record OrganizationSummaryDto(Guid Id, string Slug, string Name, string Status);

/// <summary>
/// Body of <c>GET /v1/orgs</c>. The set is bounded by the resolver (at most 200 orgs per
/// user, ordered by id), so it carries no cursor.
/// </summary>
/// <param name="Items">The caller's orgs.</param>
public sealed record OrganizationListResponse(IReadOnlyList<OrganizationSummaryDto> Items);
