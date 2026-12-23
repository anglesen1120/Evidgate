namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements and Dapper rows of the two pin tables a generation writes once per run: the AI settings
/// version it read and the role profile it ran under, with the redacted run note. Every statement names the
/// org and the run, and an insert is idempotent on the run.
/// </summary>
internal static class GenerationUseSql
{
    /// <summary>The settings pin. A lost race on the run key inserts nothing and returns no row.</summary>
    internal const string InsertSettings = """
        insert into public.ai_settings_use
            (id, org_id, project_id, ai_run_id, source, settings_id, version_no, content_hash,
             template_code, template_version)
        values
            (@id, @org_id, @project_id, @ai_run_id, @source, @settings_id, @version_no, @content_hash,
             @template_code, @template_version)
        on conflict (org_id, ai_run_id) do nothing
        returning id
        """;

    /// <summary>The settings pin already recorded for the run.</summary>
    internal const string SettingsByRun = """
        select source as Source, settings_id as SettingsId, version_no as VersionNo,
               content_hash as ContentHash, template_code as TemplateCode,
               template_version as TemplateVersion
          from public.ai_settings_use
         where org_id = @org_id
           and ai_run_id = @ai_run_id
        """;

    /// <summary>The profile pin. A lost race on the run key inserts nothing and returns no row.</summary>
    internal const string InsertProfile = """
        insert into public.role_profile_use
            (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
             custom_profile_id, seed_template_id, run_note, run_note_hash)
        values
            (@id, @org_id, @project_id, @ai_run_id, @profile_id, @version_no, @content_hash, @source,
             @custom_profile_id, @seed_template_id, @run_note, @run_note_hash)
        on conflict (org_id, ai_run_id) do nothing
        returning id
        """;

    /// <summary>The profile pin already recorded for the run.</summary>
    internal const string ProfileByRun = """
        select profile_id as ProfileId, custom_profile_id as CustomProfileId,
               seed_template_id as SeedTemplateId, version_no as VersionNo,
               content_hash as ContentHash, source as Source, run_note as RunNote,
               run_note_hash as RunNoteHash
          from public.role_profile_use
         where org_id = @org_id
           and ai_run_id = @ai_run_id
        """;

    /// <summary>The redacted run note pinned to the run, with its content address.</summary>
    internal const string RunNote = """
        select run_note as Note, run_note_hash as Hash
          from public.role_profile_use
         where org_id = @org_id
           and ai_run_id = @ai_run_id
        """;

    /// <summary>One stored settings pin.</summary>
    internal sealed class SettingsRow
    {
        /// <summary>Saved or default template.</summary>
        public string Source { get; init; } = string.Empty;

        /// <summary>The saved settings row's id, or null for a template pin.</summary>
        public Guid? SettingsId { get; init; }

        /// <summary>The saved version, or 0 for a template pin.</summary>
        public int VersionNo { get; init; }

        /// <summary>The document digest.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The template code of a template pin, or null.</summary>
        public string? TemplateCode { get; init; }

        /// <summary>The template version of a template pin, or null.</summary>
        public int? TemplateVersion { get; init; }
    }

    /// <summary>One stored profile pin.</summary>
    internal sealed class ProfileRow
    {
        /// <summary>The visible profile id: the custom profile or the seed template.</summary>
        public Guid ProfileId { get; init; }

        /// <summary>The custom profile id, or null for a seed pin.</summary>
        public Guid? CustomProfileId { get; init; }

        /// <summary>The seed template id, or null for a custom pin.</summary>
        public Guid? SeedTemplateId { get; init; }

        /// <summary>The pinned version.</summary>
        public int VersionNo { get; init; }

        /// <summary>The profile document digest.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>Custom or seed.</summary>
        public string Source { get; init; } = string.Empty;

        /// <summary>The redacted run note, or null.</summary>
        public string? RunNote { get; init; }

        /// <summary>The content address of the run note.</summary>
        public string RunNoteHash { get; init; } = string.Empty;
    }

    /// <summary>One stored run note.</summary>
    internal sealed class RunNoteRow
    {
        /// <summary>The redacted run note, or null.</summary>
        public string? Note { get; init; }

        /// <summary>The content address of the run note.</summary>
        public string Hash { get; init; } = string.Empty;
    }
}
