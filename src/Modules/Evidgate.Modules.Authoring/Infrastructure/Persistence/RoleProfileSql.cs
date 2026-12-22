namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements and Dapper rows of role profiles: create quota counts, the append-only version chain,
/// the read-only profile and version pages, and the closed role prompt template catalogue.
/// </summary>
internal static class RoleProfileSql
{
    /// <summary>Serialises role profile creates per organization (two-key advisory lock form, namespace 7414).</summary>
    internal const string LockOrgCreates = "select pg_advisory_xact_lock(7414, hashtext(@org_id::text))";

    /// <summary>Serialises saves of one profile (two-key advisory lock form, namespace 7415).</summary>
    internal const string LockProfileSave = "select pg_advisory_xact_lock(7415, hashtext(@lock_key))";

    /// <summary>The project probe shared with the other authoring routes.</summary>
    internal const string ProjectExists = """
        select 1
          from public.project p
         where p.org_id = @org_id
           and p.id = @project_id
           and p.status <> 'deleted'
        """;

    /// <summary>One catalogue row by id and seed version, for clone create.</summary>
    internal const string TemplateLookup = """
        select t.id, t.seed_code, t.seed_version, t.output_kind, t.locale,
               t.profile_defaults::text as profile_defaults
          from public.role_prompt_template t
         where t.id = @id
           and t.seed_version = @seed_version
        """;

    /// <summary>The bounded count of custom profiles one project holds, retired included.</summary>
    internal const string CountProjectProfiles = """
        select count(*)::int
          from (select 1
                  from public.role_profile p
                 where p.org_id = @org_id
                   and p.project_id = @project_id
                 limit @cap) capped
        """;

    /// <summary>The bounded count of custom profiles one organization holds, retired included.</summary>
    internal const string CountOrgProfiles = """
        select count(*)::int
          from (select 1
                  from public.role_profile p
                 where p.org_id = @org_id
                 limit @cap) capped
        """;

    /// <summary>The identity insert of a custom profile.</summary>
    internal const string InsertProfile = """
        insert into public.role_profile (
            id, org_id, project_id, seed_code, seed_version, seed_output_kind, seed_locale)
        values (
            @id, @org_id, @project_id, @seed_code, @seed_version, @seed_output_kind, @seed_locale)
        """;

    /// <summary>
    /// The append of one version. The unique version key is the final race guard behind the profile lock:
    /// a lost race inserts nothing and the command answers the stale precondition.
    /// </summary>
    internal const string InsertVersion = """
        insert into public.role_profile_version (
            id, org_id, project_id, profile_id, version_no, content, retired, content_hash,
            author_membership_id, reason)
        values (
            @id, @org_id, @project_id, @profile_id, @version_no, @content::jsonb, @retired, @content_hash,
            @author_membership_id, @reason)
        on conflict (org_id, project_id, profile_id, version_no) do nothing
        returning id, created_at
        """;

    private const string VersionColumns = """
        p.id, v.version_no, v.content_hash, v.retired, v.content::text as content,
        v.author_membership_id, v.reason, v.created_at,
        p.seed_code, p.seed_version, p.seed_output_kind, p.seed_locale
        """;

    /// <summary>The head version of a profile, with the identity's seed copy metadata.</summary>
    internal const string Head = $"""
        select {VersionColumns}
          from public.role_profile p
          join public.role_profile_version v
            on v.org_id = p.org_id
           and v.project_id = p.project_id
           and v.profile_id = p.id
         where p.org_id = @org_id
           and p.project_id = @project_id
           and p.id = @profile_id
           and exists (select 1
                         from public.project pr
                        where pr.org_id = @org_id
                          and pr.id = @project_id
                          and pr.status <> 'deleted')
         order by v.version_no desc
         limit 1
        """;

    /// <summary>One exact immutable version of a profile.</summary>
    internal const string VersionByNo = $"""
        select {VersionColumns}
          from public.role_profile p
          join public.role_profile_version v
            on v.org_id = p.org_id
           and v.project_id = p.project_id
           and v.profile_id = p.id
         where p.org_id = @org_id
           and p.project_id = @project_id
           and p.id = @profile_id
           and v.version_no = @version_no
           and exists (select 1
                         from public.project pr
                        where pr.org_id = @org_id
                          and pr.id = @project_id
                          and pr.status <> 'deleted')
        """;

    /// <summary>Whether the version cursor row belongs to the addressed profile.</summary>
    internal const string VersionCursorExists = """
        select 1
          from public.role_profile_version v
         where v.org_id = @org_id
           and v.project_id = @project_id
           and v.profile_id = @profile_id
           and v.id = @cursor_id
        """;

    /// <summary>Whether a profile identity is visible in the addressed project.</summary>
    internal const string ProfileExists = """
        select 1
          from public.role_profile p
          join public.project pr
            on pr.org_id = p.org_id
           and pr.id = p.project_id
         where p.org_id = @org_id
           and p.project_id = @project_id
           and p.id = @profile_id
           and pr.status <> 'deleted'
        """;

    private const string ProfileListColumns = """
        p.id, v.version_no, v.content_hash, v.retired, v.content::text as content,
        p.seed_code, p.seed_version, p.seed_output_kind, p.seed_locale,
        p.created_at, v.created_at as updated_at
        """;

    private const string ProfileListFrom = """
        from public.role_profile p
        join lateral (
            select x.version_no, x.content_hash, x.retired, x.content, x.created_at
              from public.role_profile_version x
             where x.org_id = p.org_id
               and x.project_id = p.project_id
               and x.profile_id = p.id
             order by x.version_no desc
             limit 1) v on true
        where p.org_id = @org_id
          and p.project_id = @project_id
          and exists (select 1
                        from public.project pr
                       where pr.org_id = @org_id
                         and pr.id = @project_id
                         and pr.status <> 'deleted')
        """;

    /// <summary>The first page of the project's custom profiles, newest first.</summary>
    internal const string ProfileListFirstPage = $"""
        select {ProfileListColumns}
        {ProfileListFrom}
        order by p.created_at desc, p.id desc
        limit @take
        """;

    /// <summary>A later page of the project's custom profiles, keyset on (created_at, id).</summary>
    internal const string ProfileListNextPage = $"""
        select {ProfileListColumns}
        {ProfileListFrom}
          and (p.created_at, p.id) < (@cursor_created_at::timestamptz, @cursor_id::uuid)
        order by p.created_at desc, p.id desc
        limit @take
        """;

    private const string VersionSummaryColumns = """
        v.id, v.version_no, v.content_hash, v.retired, v.author_membership_id, v.created_at
        """;

    /// <summary>The first page of one profile's version timeline, newest first.</summary>
    internal const string VersionListFirstPage = $"""
        select {VersionSummaryColumns}
          from public.role_profile_version v
         where v.org_id = @org_id
           and v.project_id = @project_id
           and v.profile_id = @profile_id
         order by v.version_no desc
         limit @take
        """;

    /// <summary>
    /// A later page of the version timeline. Ordered by number, not time: a save's timestamp is its
    /// transaction's start, so it need not grow with the number. The cursor row's id names the number.
    /// </summary>
    internal const string VersionListNextPage = $"""
        select {VersionSummaryColumns}
          from public.role_profile_version v
         where v.org_id = @org_id
           and v.project_id = @project_id
           and v.profile_id = @profile_id
           and v.version_no < (select c.version_no
                                 from public.role_profile_version c
                                where c.org_id = @org_id
                                  and c.project_id = @project_id
                                  and c.profile_id = @profile_id
                                  and c.id = @cursor_id)
         order by v.version_no desc
         limit @take
        """;

    private const string TemplateColumns = """
        t.id, t.seed_code, t.seed_version, t.output_kind, t.locale,
        t.profile_defaults::text as profile_defaults, t.content_hash, t.provenance, t.created_at
        """;

    private const string TemplateFilters = """
        where (@locale::text is null or t.locale = @locale)
          and (@output_kind::text is null or t.output_kind = @output_kind)
        """;

    /// <summary>The first page of the platform template catalogue, never selecting the body.</summary>
    internal const string TemplateFirstPage = $"""
        select {TemplateColumns}
          from public.role_prompt_template t
        {TemplateFilters}
         order by t.created_at, t.id
         limit @take
        """;

    /// <summary>A later page of the template catalogue, keyset on (created_at, id).</summary>
    internal const string TemplateNextPage = $"""
        select {TemplateColumns}
          from public.role_prompt_template t
        {TemplateFilters}
          and (t.created_at, t.id) > (@cursor_created_at::timestamptz, @cursor_id::uuid)
         order by t.created_at, t.id
         limit @take
        """;

    /// <summary>One role profile row with its identity metadata.</summary>
    internal sealed class ProfileRow
    {
        /// <summary>The profile id.</summary>
        public Guid Id { get; init; }

        /// <summary>The version number.</summary>
        public int VersionNo { get; init; }

        /// <summary>The canonical digest of the version.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The version's retired flag.</summary>
        public bool Retired { get; init; }

        /// <summary>The stored content document as JSON text.</summary>
        public string Content { get; init; } = string.Empty;

        /// <summary>The membership that authored the version.</summary>
        public Guid AuthorMembershipId { get; init; }

        /// <summary>The save reason, or null.</summary>
        public string? Reason { get; init; }

        /// <summary>When the version was appended.</summary>
        public DateTimeOffset CreatedAt { get; init; }

        /// <summary>The cloned seed's code, or null.</summary>
        public string? SeedCode { get; init; }

        /// <summary>The cloned seed's version, or null.</summary>
        public int? SeedVersion { get; init; }

        /// <summary>The cloned seed's output kind, or null.</summary>
        public string? SeedOutputKind { get; init; }

        /// <summary>The cloned seed's locale, or null.</summary>
        public string? SeedLocale { get; init; }
    }

    /// <summary>The head row as the save command reads it, before deciding 412, 200 or an insert.</summary>
    internal sealed class HeadRow
    {
        /// <summary>The profile id.</summary>
        public Guid Id { get; init; }

        /// <summary>The highest version.</summary>
        public int VersionNo { get; init; }

        /// <summary>The canonical digest of that version.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The highest version's retired flag.</summary>
        public bool Retired { get; init; }

        /// <summary>The seed code recorded on the identity, or null.</summary>
        public string? SeedCode { get; init; }

        /// <summary>The seed version recorded on the identity, or null.</summary>
        public int? SeedVersion { get; init; }

        /// <summary>The seed output kind recorded on the identity, or null.</summary>
        public string? SeedOutputKind { get; init; }

        /// <summary>The seed locale recorded on the identity, or null.</summary>
        public string? SeedLocale { get; init; }
    }

    /// <summary>The keyset tie-breaker columns shared by the paged row types.</summary>
    internal interface IKeysetRow
    {
        /// <summary>The row id.</summary>
        Guid Id { get; }

        /// <summary>When the row was created.</summary>
        DateTimeOffset CreatedAt { get; }
    }

    /// <summary>One project profile list row: the identity plus its head version.</summary>
    internal sealed class ProfileListRow : IKeysetRow
    {
        /// <summary>The profile id.</summary>
        public Guid Id { get; init; }

        /// <summary>The head version number.</summary>
        public int VersionNo { get; init; }

        /// <summary>The head version's digest.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The head version's retired flag.</summary>
        public bool Retired { get; init; }

        /// <summary>The head version's content document as JSON text.</summary>
        public string Content { get; init; } = string.Empty;

        /// <summary>The seed code, or null.</summary>
        public string? SeedCode { get; init; }

        /// <summary>The seed version, or null.</summary>
        public int? SeedVersion { get; init; }

        /// <summary>The seed output kind, or null.</summary>
        public string? SeedOutputKind { get; init; }

        /// <summary>The seed locale, or null.</summary>
        public string? SeedLocale { get; init; }

        /// <summary>When the identity was created.</summary>
        public DateTimeOffset CreatedAt { get; init; }

        /// <summary>When the head version was appended.</summary>
        public DateTimeOffset UpdatedAt { get; init; }
    }

    /// <summary>One version timeline row.</summary>
    internal sealed class VersionRow : IKeysetRow
    {
        /// <summary>The version row's id, the keyset tie-breaker.</summary>
        public Guid Id { get; init; }

        /// <summary>The version number.</summary>
        public int VersionNo { get; init; }

        /// <summary>The canonical digest.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The version's retired flag.</summary>
        public bool Retired { get; init; }

        /// <summary>The author membership.</summary>
        public Guid AuthorMembershipId { get; init; }

        /// <summary>When the version was appended.</summary>
        public DateTimeOffset CreatedAt { get; init; }
    }

    /// <summary>One catalogue row, including its defaults document for clone create.</summary>
    internal sealed class TemplateLookupRow
    {
        /// <summary>The template id.</summary>
        public Guid Id { get; init; }

        /// <summary>The seed code.</summary>
        public string SeedCode { get; init; } = string.Empty;

        /// <summary>The seed version.</summary>
        public int SeedVersion { get; init; }

        /// <summary>The output kind.</summary>
        public string OutputKind { get; init; } = string.Empty;

        /// <summary>The locale.</summary>
        public string Locale { get; init; } = string.Empty;

        /// <summary>The defaults document as JSON text.</summary>
        public string ProfileDefaults { get; init; } = string.Empty;
    }

    /// <summary>One catalogue row for the read route, never including the reviewed body.</summary>
    internal sealed class TemplateRow
    {
        /// <summary>The template id.</summary>
        public Guid Id { get; init; }

        /// <summary>The seed code.</summary>
        public string SeedCode { get; init; } = string.Empty;

        /// <summary>The seed version.</summary>
        public int SeedVersion { get; init; }

        /// <summary>The output kind.</summary>
        public string OutputKind { get; init; } = string.Empty;

        /// <summary>The locale.</summary>
        public string Locale { get; init; } = string.Empty;

        /// <summary>The defaults document as JSON text.</summary>
        public string ProfileDefaults { get; init; } = string.Empty;

        /// <summary>The stored digest of the defaults.</summary>
        public string ContentHash { get; init; } = string.Empty;

        /// <summary>The provenance note.</summary>
        public string Provenance { get; init; } = string.Empty;

        /// <summary>When the row was written.</summary>
        public DateTimeOffset CreatedAt { get; init; }
    }

    /// <summary>The two columns an appended version returns.</summary>
    internal sealed class InsertedVersionRow
    {
        /// <summary>The new version row's id.</summary>
        public Guid Id { get; init; }

        /// <summary>When the row was appended.</summary>
        public DateTimeOffset CreatedAt { get; init; }
    }
}
