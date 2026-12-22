using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The seed-copy provenance recorded on a profile identity, also written to the audit entry of a create or save.</summary>
/// <param name="Code">The seed code.</param>
/// <param name="Version">The seed version.</param>
/// <param name="OutputKind">The seed output kind.</param>
/// <param name="Locale">The seed locale.</param>
internal sealed record RoleProfileSeed(string Code, int Version, string OutputKind, string Locale);

/// <summary>The create and save receipt: the profile id, version and canonical digest.</summary>
/// <param name="Id">The profile id.</param>
/// <param name="VersionNo">The version the receipt names.</param>
/// <param name="ContentHash">The canonical digest of that version.</param>
internal sealed record RoleProfileReceipt(Guid Id, int VersionNo, string ContentHash);

/// <summary>One profile version with its stored content and provenance.</summary>
internal sealed record RoleProfile(
    Guid Id,
    int VersionNo,
    string ContentHash,
    string Source,
    RoleProfileDocument Content,
    bool Retired,
    RoleProfileSeed? Seed,
    Guid AuthorMembershipId,
    string? Reason,
    DateTimeOffset CreatedAt);

/// <summary>One project profile summary, read from the identity and its head version.</summary>
internal sealed record RoleProfileSummary(
    Guid Id,
    int VersionNo,
    string ContentHash,
    bool Retired,
    string Name,
    string Description,
    string Language,
    IReadOnlyList<string> AllowedOutputKinds,
    RoleProfileSeed? Seed,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A keyset page of project profile summaries.</summary>
internal sealed record RoleProfileListResponse(IReadOnlyList<RoleProfileSummary> Items, string? NextCursor);

/// <summary>One version timeline summary: metadata only, no document.</summary>
internal sealed record RoleProfileVersionSummary(
    int VersionNo,
    string ContentHash,
    bool Retired,
    Guid AuthorMembershipId,
    DateTimeOffset CreatedAt);

/// <summary>A keyset page of version summaries.</summary>
internal sealed record RoleProfileVersionListResponse(IReadOnlyList<RoleProfileVersionSummary> Items, string? NextCursor);

/// <summary>One platform role prompt template, never its reviewed body.</summary>
internal sealed record RolePromptTemplate(
    Guid Id,
    string SeedCode,
    int SeedVersion,
    string OutputKind,
    string Locale,
    RoleProfileDocument ProfileDefaults,
    string ContentHash,
    string Provenance);

/// <summary>A keyset page of the platform template catalogue.</summary>
internal sealed record RolePromptTemplateListResponse(IReadOnlyList<RolePromptTemplate> Items, string? NextCursor);

/// <summary>The row-to-wire mapping shared by the read handlers and the create/save answers.</summary>
internal static class RoleProfileModels
{
    /// <summary>The only source a custom profile version carries.</summary>
    internal const string SourceCustom = "custom";

    /// <summary>Maps one profile version row.</summary>
    /// <param name="row">The stored row.</param>
    internal static RoleProfile Profile(RoleProfileSql.ProfileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new RoleProfile(
            row.Id,
            row.VersionNo,
            row.ContentHash,
            SourceCustom,
            ParseContent(row.Content),
            row.Retired,
            Seed(row.SeedCode, row.SeedVersion, row.SeedOutputKind, row.SeedLocale),
            row.AuthorMembershipId,
            row.Reason,
            row.CreatedAt);
    }

    /// <summary>Maps one profile list row to its summary.</summary>
    /// <param name="row">The stored row.</param>
    internal static RoleProfileSummary Summary(RoleProfileSql.ProfileListRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var content = ParseContent(row.Content);

        return new RoleProfileSummary(
            row.Id,
            row.VersionNo,
            row.ContentHash,
            row.Retired,
            content.Name,
            content.Description,
            content.Language,
            content.AllowedOutputKinds,
            Seed(row.SeedCode, row.SeedVersion, row.SeedOutputKind, row.SeedLocale),
            row.CreatedAt,
            row.UpdatedAt);
    }

    /// <summary>Maps one version timeline row.</summary>
    /// <param name="row">The stored row.</param>
    internal static RoleProfileVersionSummary Version(RoleProfileSql.VersionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new RoleProfileVersionSummary(
            row.VersionNo,
            row.ContentHash,
            row.Retired,
            row.AuthorMembershipId,
            row.CreatedAt);
    }

    /// <summary>Maps one platform template row.</summary>
    /// <param name="row">The stored row.</param>
    internal static RolePromptTemplate Template(RoleProfileSql.TemplateRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new RolePromptTemplate(
            row.Id,
            row.SeedCode,
            row.SeedVersion,
            row.OutputKind,
            row.Locale,
            ParseContent(row.ProfileDefaults),
            row.ContentHash,
            row.Provenance);
    }

    /// <summary>The seed ref from the identity columns, or null when the profile was not cloned.</summary>
    /// <param name="code">The seed code.</param>
    /// <param name="version">The seed version.</param>
    /// <param name="outputKind">The seed output kind.</param>
    /// <param name="locale">The seed locale.</param>
    internal static RoleProfileSeed? Seed(string? code, int? version, string? outputKind, string? locale) =>
        code is null || version is null || outputKind is null || locale is null
            ? null
            : new RoleProfileSeed(code, version.Value, outputKind, locale);

    private static RoleProfileDocument ParseContent(string content)
    {
        using var document = JsonDocument.Parse(content);

        return RoleProfileDocument.FromStored(document.RootElement);
    }
}

/// <summary>The shared take-plus-one page step: map the rows that fit and encode the next cursor from the last.</summary>
internal static class RoleProfilePage
{
    /// <summary>The bounded read size: one extra row over the page size tells whether a next page exists.</summary>
    /// <param name="limit">The page size.</param>
    internal static int Take(int limit) => limit + 1;

    /// <summary>Maps one descending keyset page, taking one extra row to decide whether a next page exists.</summary>
    /// <param name="rows">The rows read with one extra over the page size.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="map">The wire mapping of one row.</param>
    internal static (List<TOut> Items, string? NextCursor) Descending<TRow, TOut>(
        IReadOnlyList<TRow> rows,
        int limit,
        Func<TRow, TOut> map)
        where TRow : RoleProfileSql.IKeysetRow
    {
        var hasMore = rows.Count > limit;
        var size = hasMore ? limit : rows.Count;
        var items = new List<TOut>(size);

        for (var index = 0; index < size; index++)
        {
            items.Add(map(rows[index]));
        }

        var nextCursor = hasMore
            ? KeysetCursor.EncodeDescending(rows[size - 1].CreatedAt, rows[size - 1].Id)
            : null;

        return (items, nextCursor);
    }
}
