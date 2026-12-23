using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>The redacted run note pinned to a generation and its content address; the text is never printed.</summary>
/// <param name="Note">The redacted note, or null when the run carried none.</param>
/// <param name="Hash">The sha256 content address of the note.</param>
internal sealed record PinnedRunNote(string? Note, string Hash)
{
    /// <summary>Keeps the note text out of logs and diagnostics.</summary>
    public override string ToString() => $"PinnedRunNote(Hash={Hash})";
}

/// <summary>
/// Records the AI settings version and role profile a generation ran under, once per run. A repeat with the
/// same pin writes nothing and succeeds; a repeat naming a different pin is an idempotency conflict.
/// </summary>
internal sealed class GenerationUseRecorder(ITenantDb db)
{
    /// <summary>Records the settings pin of a run; null when the same pin is already stored.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="aiRunId">The generation run id.</param>
    /// <param name="pin">The settings snapshot the request pinned.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<Error?> RecordSettingsAsync(
        Guid orgId,
        Guid projectId,
        Guid aiRunId,
        SettingsPin pin,
        CancellationToken cancellationToken)
    {
        if (SettingsRowOf(orgId, projectId, aiRunId, pin) is not { } parameters)
        {
            return UnsupportedPin();
        }

        var inserted = await db.ScalarAsync<Guid?>(
            GenerationUseSql.InsertSettings, parameters, cancellationToken).ConfigureAwait(false);
        if (inserted is not null)
        {
            return null;
        }

        var stored = await db.QuerySingleOrDefaultAsync<GenerationUseSql.SettingsRow>(
            GenerationUseSql.SettingsByRun,
            new { org_id = orgId, ai_run_id = aiRunId },
            cancellationToken).ConfigureAwait(false);
        return stored is not null && SameSettings(stored, pin)
            ? null
            : Error.Conflict(ApiErrorCode.IdempotencyConflict, "the run is already pinned to different AI settings");
    }

    // The columns of a settings pin row; null when the pin does not name a complete version of its source.
    private static object? SettingsRowOf(Guid orgId, Guid projectId, Guid aiRunId, SettingsPin pin)
    {
        if (string.Equals(pin.Source, AiSettingsSources.Saved, StringComparison.Ordinal))
        {
            return pin.Id is not { } settingsId || pin.VersionNo < 1
                ? null
                : new
                {
                    id = Guid.CreateVersion7(),
                    org_id = orgId,
                    project_id = projectId,
                    ai_run_id = aiRunId,
                    source = AiSettingsSources.Saved,
                    settings_id = (Guid?)settingsId,
                    version_no = pin.VersionNo,
                    content_hash = pin.ContentHash,
                    template_code = (string?)null,
                    template_version = (int?)null,
                };
        }

        if (!string.Equals(pin.Source, AiSettingsSources.DefaultTemplate, StringComparison.Ordinal)
            || pin.Code is null
            || pin.TemplateVersion is not { } templateVersion
            || templateVersion < 1)
        {
            return null;
        }

        return new
        {
            id = Guid.CreateVersion7(),
            org_id = orgId,
            project_id = projectId,
            ai_run_id = aiRunId,
            source = AiSettingsSources.DefaultTemplate,
            settings_id = (Guid?)null,
            version_no = 0,
            content_hash = pin.ContentHash,
            template_code = pin.Code,
            template_version = (int?)templateVersion,
        };
    }

    /// <summary>Records the profile pin and the redacted run note of a run; null when the same pin is already stored.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="aiRunId">The generation run id.</param>
    /// <param name="pin">The profile snapshot the request pinned.</param>
    /// <param name="runNote">The redacted run note, or null.</param>
    /// <param name="runNoteHash">The content address of the run note.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<Error?> RecordProfileAsync(
        Guid orgId,
        Guid projectId,
        Guid aiRunId,
        RoleProfilePin pin,
        string? runNote,
        string runNoteHash,
        CancellationToken cancellationToken)
    {
        var custom = string.Equals(pin.Source, RoleProfilePin.CustomSource, StringComparison.Ordinal);
        var seed = string.Equals(pin.Source, RoleProfilePin.SeedSource, StringComparison.Ordinal);
        if ((!custom && !seed) || pin.VersionNo < 1)
        {
            return UnsupportedPin();
        }

        var inserted = await db.ScalarAsync<Guid?>(
            GenerationUseSql.InsertProfile,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = projectId,
                ai_run_id = aiRunId,
                profile_id = pin.Id,
                version_no = pin.VersionNo,
                content_hash = pin.ContentHash,
                source = pin.Source,
                custom_profile_id = custom ? (Guid?)pin.Id : null,
                seed_template_id = seed ? (Guid?)pin.Id : null,
                run_note = runNote,
                run_note_hash = runNoteHash,
            },
            cancellationToken).ConfigureAwait(false);
        if (inserted is not null)
        {
            return null;
        }

        var stored = await db.QuerySingleOrDefaultAsync<GenerationUseSql.ProfileRow>(
            GenerationUseSql.ProfileByRun,
            new { org_id = orgId, ai_run_id = aiRunId },
            cancellationToken).ConfigureAwait(false);
        return stored is not null && SameProfile(stored, pin, runNote, runNoteHash)
            ? null
            : Error.Conflict(ApiErrorCode.IdempotencyConflict, "the run is already pinned to a different role profile");
    }

    /// <summary>The run note pinned to a run; null when the run recorded no profile pin.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="aiRunId">The generation run id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<PinnedRunNote?> RunNoteAsync(
        Guid orgId,
        Guid aiRunId,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<GenerationUseSql.RunNoteRow>(
            GenerationUseSql.RunNote,
            new { org_id = orgId, ai_run_id = aiRunId },
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : new PinnedRunNote(row.Note, row.Hash);
    }

    private static bool SameSettings(GenerationUseSql.SettingsRow stored, SettingsPin pin) =>
        string.Equals(stored.Source, pin.Source, StringComparison.Ordinal)
        && stored.SettingsId == (pin.Source == AiSettingsSources.Saved ? pin.Id : null)
        && stored.VersionNo == (pin.Source == AiSettingsSources.Saved ? pin.VersionNo : 0)
        && string.Equals(stored.ContentHash, pin.ContentHash, StringComparison.Ordinal)
        && string.Equals(stored.TemplateCode, pin.Code, StringComparison.Ordinal)
        && stored.TemplateVersion == pin.TemplateVersion;

    private static bool SameProfile(
        GenerationUseSql.ProfileRow stored,
        RoleProfilePin pin,
        string? runNote,
        string runNoteHash)
    {
        var custom = string.Equals(pin.Source, RoleProfilePin.CustomSource, StringComparison.Ordinal);
        return string.Equals(stored.Source, pin.Source, StringComparison.Ordinal)
            && stored.ProfileId == pin.Id
            && stored.CustomProfileId == (custom ? pin.Id : null)
            && stored.SeedTemplateId == (custom ? null : pin.Id)
            && stored.VersionNo == pin.VersionNo
            && string.Equals(stored.ContentHash, pin.ContentHash, StringComparison.Ordinal)
            && string.Equals(stored.RunNoteHash, runNoteHash, StringComparison.Ordinal)
            && string.Equals(stored.RunNote, runNote, StringComparison.Ordinal);
    }

    private static Error UnsupportedPin() =>
        Error.Invalid("the pinned snapshot is not a shape this run can record");
}
