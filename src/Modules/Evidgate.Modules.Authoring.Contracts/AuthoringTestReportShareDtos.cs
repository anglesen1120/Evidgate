using System.Text.Json;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The body of <c>POST …/authoring/reports/{r}/shares</c>: how long the link lives, in days.</summary>
/// <param name="ExpiresInDays">1..90 days from issue on the database clock; absent means 30.</param>
public sealed record CreateTestReportShareRequest(int? ExpiresInDays = null);

/// <summary>The 201 answer of an issue: the one-time token and the link's lifetime.</summary>
/// <param name="ShareId">The <c>test_report_share.id</c>.</param>
/// <param name="Token">The share token, returned by this answer only and never stored.</param>
/// <param name="CreatedAt">When the link was issued.</param>
/// <param name="ExpiresAt">When the link stops resolving.</param>
public sealed record TestReportShareCreatedDto(
    Guid ShareId,
    string Token,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>One row of a report's share links: metadata and derived status, never the token or its hash.</summary>
/// <param name="ShareId">The <c>test_report_share.id</c>.</param>
/// <param name="Status"><c>active</c>, <c>expired</c> or <c>revoked</c>; revoked wins over expired.</param>
/// <param name="CreatedAt">When the link was issued.</param>
/// <param name="ExpiresAt">When the link stops resolving.</param>
/// <param name="RevokedAt">When the link was revoked, or null.</param>
public sealed record TestReportShareDto(
    Guid ShareId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt);

/// <summary>A keyset page of one report's share links, newest first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or null on the last one.</param>
public sealed record TestReportShareListResponse(IReadOnlyList<TestReportShareDto> Items, string? NextCursor);

/// <summary>
/// What a share token reads: the frozen snapshot without ids of the tenant, project, report or job, and without the
/// selected ids.
/// </summary>
/// <param name="ScopeKind">The scope kind the report was requested with.</param>
/// <param name="Language"><c>vi</c> or <c>en</c>.</param>
/// <param name="CreatedAt">When the snapshot was published.</param>
/// <param name="ExpiresAt">When the link stops resolving.</param>
/// <param name="SchemaVersion">The snapshot schema the payload is written in.</param>
/// <param name="Sections">The section ids in the order they are shown.</param>
/// <param name="Payload">The frozen snapshot with <c>scope.selected_ids</c> removed.</param>
public sealed record SharedTestReportDto(
    string ScopeKind,
    string Language,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    int SchemaVersion,
    IReadOnlyList<string> Sections,
    JsonElement Payload);
