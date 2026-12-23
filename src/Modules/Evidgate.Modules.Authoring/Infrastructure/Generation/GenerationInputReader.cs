using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>The resolved role profile of a request: its pinned snapshot and the document the call carries.</summary>
/// <param name="Pin">The snapshot stored on the generation row.</param>
/// <param name="Document">The profile document.</param>
internal sealed record ResolvedProfile(RoleProfilePin Pin, RoleProfileDocument Document);

/// <summary>
/// Reads the settings and role profile documents a generation pins, at request time and again when the run reloads
/// its pins. Every read checks the content digest, so a pin never resolves to different content.
/// </summary>
internal sealed class GenerationInputReader(ITenantDb db)
{
    /// <summary>The project's effective settings, or null when the project is not live for the tenant.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<AiSettingsView?> EffectiveSettingsAsync(Guid orgId, Guid projectId, CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<AiSettingsSql.EffectiveRow>(
            AiSettingsSql.Effective,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : AiSettingsModels.Effective(row);
    }

    /// <summary>Resolves the requested role profile: a custom profile version or a seed template.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="profileId">The custom profile id, or the seed template id.</param>
    /// <param name="versionNo">The requested version, or null for the current one.</param>
    /// <param name="outputKind">The output kind the profile must allow.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(ResolvedProfile? Profile, Error? Refusal)> ResolveProfileAsync(
        Guid orgId,
        Guid projectId,
        Guid profileId,
        int? versionNo,
        string outputKind,
        CancellationToken cancellationToken)
    {
        if (versionNo is <= 0)
        {
            return (null, ProfileNotFound());
        }

        var row = versionNo is { } version
            ? await db.QuerySingleOrDefaultAsync<RoleProfileSql.ProfileRow>(
                RoleProfileSql.VersionByNo,
                new { org_id = orgId, project_id = projectId, profile_id = profileId, version_no = version },
                cancellationToken).ConfigureAwait(false)
            : await db.QuerySingleOrDefaultAsync<RoleProfileSql.ProfileRow>(
                RoleProfileSql.Head,
                new { org_id = orgId, project_id = projectId, profile_id = profileId },
                cancellationToken).ConfigureAwait(false);

        if (row is not null)
        {
            // Retiring a profile appends a retired head, so an older version must not slip past it.
            return versionNo is not null && await RetiredAsync(orgId, projectId, profileId, cancellationToken).ConfigureAwait(false)
                ? (null, Retired())
                : FromCustomRow(row, outputKind);
        }

        return await ResolveSeedAsync(orgId, profileId, versionNo, outputKind, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reloads the pinned settings document; null when the pin no longer resolves to its digest.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="pin">The stored snapshot.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<AiSettingsDocument?> PinnedSettingsAsync(
        Guid orgId,
        Guid projectId,
        SettingsPin pin,
        CancellationToken cancellationToken)
    {
        if (pin.Source == AiSettingsSources.Saved)
        {
            var row = await db.QuerySingleOrDefaultAsync<AiSettingsSql.VersionRow>(
                AiSettingsSql.VersionDetail,
                new { org_id = orgId, project_id = projectId, version_no = pin.VersionNo },
                cancellationToken).ConfigureAwait(false);
            if (row is null || !string.Equals(row.ContentHash, pin.ContentHash, StringComparison.Ordinal))
            {
                return null;
            }

            if (pin.Id is { } expectedId && row.SettingsId != expectedId)
            {
                return null;
            }

            return AiSettingsModels.Version(row).Settings;
        }

        if (pin.Source == AiSettingsSources.DefaultTemplate && pin.Code is not null && pin.TemplateVersion is { } templateVersion)
        {
            var content = await db.ScalarAsync<string?>(
                AuthoringGenerationSql.SettingsTemplate,
                new { code = pin.Code, version = templateVersion, content_hash = pin.ContentHash },
                cancellationToken).ConfigureAwait(false);
            return content is null ? null : StoredSettings(content);
        }

        return null;
    }

    /// <summary>Reloads the pinned role profile document; null when the pin no longer resolves to its digest.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="pin">The stored snapshot.</param>
    /// <param name="outputKind">The output kind the run asks for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<RoleProfileDocument?> PinnedProfileAsync(
        Guid orgId,
        Guid projectId,
        RoleProfilePin pin,
        string outputKind,
        CancellationToken cancellationToken)
    {
        if (pin.Source == RoleProfilePin.CustomSource)
        {
            var row = await db.QuerySingleOrDefaultAsync<RoleProfileSql.ProfileRow>(
                RoleProfileSql.VersionByNo,
                new { org_id = orgId, project_id = projectId, profile_id = pin.Id, version_no = pin.VersionNo },
                cancellationToken).ConfigureAwait(false);
            if (row is null
                || !string.Equals(row.ContentHash, pin.ContentHash, StringComparison.Ordinal)
                || await RetiredAsync(orgId, projectId, pin.Id, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var document = ParseDocument(row.Content);
            return document is not null && Allows(document, outputKind) ? document : null;
        }

        if (pin.Source == RoleProfilePin.SeedSource)
        {
            var template = await db.QuerySingleOrDefaultAsync<RoleProfileSql.TemplateLookupRow>(
                RoleProfileSql.TemplateLookup,
                new { id = pin.Id, seed_version = pin.VersionNo },
                cancellationToken).ConfigureAwait(false);
            if (template is null || !string.Equals(template.OutputKind, outputKind, StringComparison.Ordinal))
            {
                return null;
            }

            var document = ParseDocument(template.ProfileDefaults);
            return document is not null && string.Equals(document.ContentHash(false), pin.ContentHash, StringComparison.Ordinal)
                ? document
                : null;
        }

        return null;
    }

    /// <summary>Whether the profile takes no more runs: its head version is retired, or it is gone.</summary>
    internal async Task<bool> RetiredAsync(Guid orgId, Guid projectId, Guid profileId, CancellationToken cancellationToken)
    {
        var head = await db.QuerySingleOrDefaultAsync<RoleProfileSql.ProfileRow>(
            RoleProfileSql.Head,
            new { org_id = orgId, project_id = projectId, profile_id = profileId },
            cancellationToken).ConfigureAwait(false);
        return head is null || head.Retired;
    }

    private async Task<(ResolvedProfile? Profile, Error? Refusal)> ResolveSeedAsync(
        Guid orgId,
        Guid profileId,
        int? versionNo,
        string outputKind,
        CancellationToken cancellationToken)
    {
        RoleProfileSql.TemplateLookupRow? template;
        if (versionNo is { } version)
        {
            template = await db.QuerySingleOrDefaultAsync<RoleProfileSql.TemplateLookupRow>(
                RoleProfileSql.TemplateLookup,
                new { id = profileId, seed_version = version },
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            template = await db.QuerySingleOrDefaultAsync<RoleProfileSql.TemplateLookupRow>(
                AuthoringGenerationSql.TemplateHeadLookup,
                new { id = profileId },
                cancellationToken).ConfigureAwait(false);
        }

        if (template is null)
        {
            return (null, ProfileNotFound());
        }

        RoleProfileDocument? defaults;
        using (var defaultsDocument = JsonDocument.Parse(template.ProfileDefaults))
        {
            defaults = RoleProfileDocument.Parse(defaultsDocument.RootElement, "/role_profile_ref").Document;
        }

        if (defaults is null)
        {
            throw new InvalidOperationException(
                $"role prompt template seed {template.SeedCode} version {template.SeedVersion} has invalid profile defaults");
        }

        if (!string.Equals(template.OutputKind, outputKind, StringComparison.Ordinal) || !Allows(defaults, outputKind))
        {
            return (null, OutputKindNotAllowed());
        }

        var pin = new RoleProfilePin(
            template.Id,
            template.SeedVersion,
            defaults.ContentHash(false),
            RoleProfilePin.SeedSource,
            template.SeedCode);
        return (new ResolvedProfile(pin, defaults), null);
    }

    private static (ResolvedProfile? Profile, Error? Refusal) FromCustomRow(RoleProfileSql.ProfileRow row, string outputKind)
    {
        if (row.Retired)
        {
            return (null, Retired());
        }

        var document = ParseDocument(row.Content);
        if (document is null || !Allows(document, outputKind))
        {
            return (null, OutputKindNotAllowed());
        }

        var pin = new RoleProfilePin(row.Id, row.VersionNo, row.ContentHash, RoleProfilePin.CustomSource, null);
        return (new ResolvedProfile(pin, document), null);
    }

    private static bool Allows(RoleProfileDocument document, string outputKind) =>
        document.AllowedOutputKinds.Contains(outputKind, StringComparer.Ordinal);

    private static RoleProfileDocument? ParseDocument(string content)
    {
        using var document = JsonDocument.Parse(content);
        var parsed = RoleProfileDocument.Parse(document.RootElement, "/role_profile_ref");
        return parsed.Document;
    }

    private static AiSettingsDocument StoredSettings(string content)
    {
        using var document = JsonDocument.Parse(content);
        return AiSettingsDocument.FromStored(document.RootElement);
    }

    private static Error ProfileNotFound() =>
        GenerationErrors.Invalid("/role_profile_ref", "profile_not_found", "no role profile with that id is visible in this project");

    private static Error Retired() =>
        GenerationErrors.Invalid("/role_profile_ref", "profile_retired", "the role profile version is retired");

    private static Error OutputKindNotAllowed() =>
        GenerationErrors.Invalid("/role_profile_ref", "output_kind_not_allowed", "the role profile does not allow this output kind");
}
