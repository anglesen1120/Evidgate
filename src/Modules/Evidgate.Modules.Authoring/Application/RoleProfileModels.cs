using System.Text.Json;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The seed-copy provenance recorded on a profile identity.</summary>
/// <param name="Code">The seed code.</param>
/// <param name="Version">The seed version.</param>
/// <param name="OutputKind">The seed output kind.</param>
/// <param name="Locale">The seed locale.</param>
internal sealed record RoleProfileSeedRef(string Code, int Version, string OutputKind, string Locale);

/// <summary>The seed metadata a create or save writes to the audit entry, when the profile has a seed copy.</summary>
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
internal sealed record RoleProfileView(
    Guid Id,
    int VersionNo,
    string ContentHash,
    string Source,
    RoleProfileDocument Content,
    bool Retired,
    RoleProfileSeedRef? Seed,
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
    RoleProfileSeedRef? Seed,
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
internal sealed record RolePromptTemplateView(
    Guid Id,
    string SeedCode,
    int SeedVersion,
    string OutputKind,
    string Locale,
    RoleProfileDocument ProfileDefaults,
    string ContentHash,
    string Provenance);

/// <summary>A keyset page of the platform template catalogue.</summary>
internal sealed record RolePromptTemplateListResponse(IReadOnlyList<RolePromptTemplateView> Items, string? NextCursor);

/// <summary>The row-to-wire mapping shared by the read handlers and the create/save answers.</summary>
internal static class RoleProfileModels
{
    /// <summary>The only source a custom profile version carries.</summary>
    internal const string SourceCustom = "custom";

    /// <summary>Maps one profile version row.</summary>
    /// <param name="row">The stored row.</param>
    internal static RoleProfileView Profile(RoleProfileSql.ProfileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new RoleProfileView(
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
    internal static RolePromptTemplateView Template(RoleProfileSql.TemplateRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new RolePromptTemplateView(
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
    internal static RoleProfileSeedRef? Seed(string? code, int? version, string? outputKind, string? locale) =>
        code is null || version is null || outputKind is null || locale is null
            ? null
            : new RoleProfileSeedRef(code, version.Value, outputKind, locale);

    private static RoleProfileDocument ParseContent(string content)
    {
        using var document = JsonDocument.Parse(content);

        return RoleProfileDocument.FromStored(document.RootElement);
    }
}
